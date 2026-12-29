using System.Text.RegularExpressions;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Import;

public sealed class PresetHistoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ntlike-historique-" + Guid.NewGuid().ToString("N"));

    private string PresetFile => Path.Combine(_root, "Poste de bureau.ntlike.json");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private PresetHistory History(int count = PresetHistory.DefaultMaximumCount, TimeSpan? age = null, ISecretProtector? protector = null) =>
        new(Path.Combine(_root, "h"), protector is null ? null : [protector], count, age);

    private void Save(PresetHistory history, Action<Preset> change)
    {
        var preset = File.Exists(PresetFile) ? PresetSerializer.LoadFile(PresetFile).Preset : new Preset();
        change(preset);
        preset.ModifiedAt = DateTimeOffset.Now;
        history.Keep(PresetFile);
        PresetSerializer.SaveFile(PresetFile, preset);
    }

    [Fact]
    public void EachSave_KeepsThePreviousVersion()
    {
        var history = History();
        Save(history, p => p.Name = "un");
        Assert.Empty(history.List(PresetFile));
        Save(history, p => p.Name = "deux");
        Save(history, p => p.Name = "trois");
        Save(history, _ => { }); // Seule la date change.
        Save(history, _ => { });

        var versions = history.List(PresetFile);
        Assert.Equal(["trois", "deux", "un"], versions.Select(v => PresetHistory.Load(v).Name));
        Assert.Equal([1, 2, 3], versions.Select(v => v.Number));
        Assert.True(versions[0].Date > versions[1].Date);

        // Un autre fichier du même nom a son propre historique.
        Assert.Empty(history.List(Path.Combine(_root, "autre", "Poste de bureau.ntlike.json")));
        history.Clear(PresetFile);
        Assert.Empty(history.List(PresetFile));
    }

    [Fact]
    public void Versions_AreLimitedInNumberAndAge()
    {
        var history = History(count: 3);
        for (var i = 0; i < 8; i++)
        {
            Save(history, p => p.Name = "v" + i);
        }

        Assert.Equal(["v6", "v5", "v4"], history.List(PresetFile).Select(v => PresetHistory.Load(v).Name));

        File.SetLastWriteTimeUtc(PresetFile, DateTime.UtcNow);
        var short_ = new PresetHistory(Path.Combine(_root, "h2"), maximumAge: TimeSpan.FromDays(10));
        File.SetLastWriteTimeUtc(PresetFile, DateTime.UtcNow.AddDays(-40));
        short_.Keep(PresetFile);
        Assert.Single(short_.List(PresetFile)); // La dernière reste, même vieille.
        Save(short_, p => p.Name = "neuf");
        Save(short_, p => p.Name = "plus neuf");
        Assert.Equal(["neuf"], short_.List(PresetFile).Select(v => PresetHistory.Load(v).Name));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlainPasswords_AreNeverWritten(bool canProtect)
    {
        var history = History(protector: canProtect ? new Reverse() : null);
        Save(history, p => p.Domain.Password = SecretValue.FromPlain("Tr3sSecret"));
        Save(history, p => p.Name = "suite");
        Save(history, p => p.Name = "suite et fin");
        var versions = history.List(PresetFile);
        Assert.Equal(2, versions.Count);
        Assert.All(Directory.EnumerateFiles(Path.Combine(_root, "h"), "*", SearchOption.AllDirectories), f => Assert.DoesNotContain("Tr3sSecret", File.ReadAllText(f), StringComparison.Ordinal));
        Assert.Equal(canProtect ? SecretStorage.Protected : SecretStorage.Prompt, PresetHistory.Load(versions[0]).Domain.Password!.Storage);
    }

    /// <summary>Un mot de passe changé fait une version ; le même, chiffré de nouveau, n'en fait pas.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChangedPassword_MakesAVersion(bool canRead)
    {
        var protector = new Salted { CanRead = canRead };
        var history = History(protector: protector);
        Save(history, p => p.Domain.Password = SecretValue.FromPlain("un"));
        Save(history, p => p.Domain.Password = SecretValue.FromPlain("deux"));
        Save(history, p => p.Domain.Password = SecretValue.FromProtected(protector.Id, protector.Protect("deux")));
        Assert.Equal(2, history.List(PresetFile).Count);
        Save(history, _ => { });

        // Illisible, le mot de passe est peut-être un autre : la version est gardée. Le même texte chiffré est le même.
        Assert.Equal(canRead ? 2 : 3, history.List(PresetFile).Count);
        Save(history, _ => { });
        Assert.Equal(canRead ? 2 : 3, history.List(PresetFile).Count);
    }

    [Fact]
    public void Version_NamesTheBuildsThatUsedIt()
    {
        var history = History();
        Save(history, p => p.Name = "un");
        var preset = PresetSerializer.LoadFile(PresetFile).Preset;
        var first = BuildIdentity.For("un", DateTimeOffset.Now, @"C:\NTLike");
        var second = BuildIdentity.For("un", DateTimeOffset.Now.AddHours(1), @"C:\NTLike");
        history.Record(PresetFile, preset, first);
        history.Record(PresetFile, preset, second);
        var version = Assert.Single(history.List(PresetFile));
        Assert.Equal([first.Id, second.Id], version.Builds);
    }

    [Fact]
    public void Autosave_OfAnotherRunningNtlike_IsNotOffered()
    {
        var folder = Path.Combine(_root, "en cours");
        var mine = new PresetAutosave(folder);
        mine.Save(new Preset { Name = "en cours", Domain = { Password = SecretValue.FromPlain("Tr3sSecret") } }, PresetFile);
        Assert.Empty(mine.FindLost());
        Assert.Empty(new PresetAutosave(folder).FindLost());

        var file = Assert.Single(Directory.GetFiles(folder));
        Assert.DoesNotContain("Tr3sSecret", File.ReadAllText(file), StringComparison.Ordinal);

        // Le même numéro de processus, donné depuis à un autre programme.
        File.WriteAllText(file, Regex.Replace(File.ReadAllText(file), "\"processStart\": [0-9]+", "\"processStart\": 1"));
        File.WriteAllText(Path.Combine(folder, "coupe.json"), "{ \"processId\": 1, \"pre");
        var lost = Assert.Single(new PresetAutosave(folder).FindLost());
        Assert.Equal(("en cours", PresetFile), (lost.Preset.Name, lost.PresetPath));
        PresetAutosave.Forget(lost);
        Assert.Empty(new PresetAutosave(folder).FindLost());

        mine.Save(new Preset(), null);
        mine.Clear();
        Assert.Equal(["coupe.json"], Directory.GetFiles(folder).Select(Path.GetFileName));
    }

    /// <summary>Comme celui de Windows : le même texte chiffré deux fois donne deux résultats.</summary>
    private sealed class Salted : ISecretProtector
    {
        private int _count;

        public bool CanRead { get; init; }

        public string Id => "essai";

        public bool IsAvailable => true;

        public string Protect(string plainText) => $"{++_count}:{plainText}";

        public string Unprotect(string payload) => CanRead ? payload.Split(':', 2)[1] : throw new System.Security.Cryptography.CryptographicException("Autre compte.");
    }

    private sealed class Reverse : ISecretProtector
    {
        public string Id => "essai";

        public bool IsAvailable => true;

        public string Protect(string plainText) => new(plainText.Reverse().ToArray());

        public string Unprotect(string payload) => new(payload.Reverse().ToArray());
    }
}
