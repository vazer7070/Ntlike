using System.Text.Json;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Import;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Import;
using Microsoft.Extensions.DependencyInjection;

namespace Ntlike.Cli.Tests.Commands;

public sealed class PresetExchangeCommandTests : IDisposable
{
    private const string Rules = "[Settings]\nPriority=Default\n[Default]\nOrgName=Woodgrove Bank\nTimeZoneName=Romance Standard Time\nAdminPassword=Mot-tres-prive\nSkipSummary=YES\n";

    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Import_WithoutOutput_OnlyShows()
    {
        var result = _host.Run("preset", "import", _directory.Write("regles.txt", Rules));
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Règles MDT", result.Output, StringComparison.Ordinal);
        Assert.Contains("Organisation : ", result.Output, StringComparison.Ordinal);
        Assert.Contains("Rien n'est écrit", result.Output, StringComparison.Ordinal);
        Assert.Contains("[Default] SkipSummary", result.Errors, StringComparison.Ordinal);
        Assert.DoesNotContain("Mot-tres-prive", result.All, StringComparison.Ordinal);
        Assert.Single(Directory.GetFileSystemEntries(_directory.Path));
    }

    [Fact]
    public void Import_WritesANewPreset_WithProtectedPasswords()
    {
        var rules = _directory.Write("regles.txt", Rules);
        var list = _directory.File("reste.txt");
        var result = _host.Run("preset", "import", rules, "-o", _directory.File("poste"), "--not-imported", list);
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var preset = PresetSerializer.LoadFile(_directory.File("poste.ntlike.json")).Preset;
        Assert.Equal(("poste", "Woodgrove Bank"), (preset.Name, preset.Unattend.RegisteredOrganization));
        Assert.Equal(SecretStorage.Protected, preset.Unattend.AdministratorPassword!.Storage);
        Assert.Contains("SkipSummary", File.ReadAllText(list), StringComparison.Ordinal);

        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("preset", "import", rules, "-o", _directory.File("poste")).ExitCode);
        _host.Run("preset", "import", rules, "-o", _directory.File("poste"), "--force", "--plain-secrets");
        Assert.Equal("Mot-tres-prive", PresetSerializer.LoadFile(_directory.File("poste.ntlike.json")).Preset.Unattend.AdministratorPassword!.Data);
    }

    [Fact]
    public void Import_Into_CompletesThePreset_AndShowsConflicts()
    {
        var target = _directory.Save(new Preset { Name = "Atelier", Unattend = { RegisteredOrganization = "École" } });
        var result = _host.Run("preset", "import", _directory.Write("r.ini", Rules), "--into", target, "--json");
        Assert.Equal(string.Empty, result.Errors);
        using var json = JsonDocument.Parse(result.Output);
        Assert.Equal("deploymentToolkit", json.RootElement.GetProperty("sources")[0].GetProperty("kind").GetString());
        Assert.Equal("unattend.registeredOrganization", json.RootElement.GetProperty("conflicts")[0].GetProperty("path").GetString());
        var kept = PresetSerializer.LoadFile(target).Preset;
        Assert.Equal(("Atelier", "École", "Romance Standard Time"), (kept.Name, kept.Unattend.RegisteredOrganization, kept.Unattend.TimeZone));

        _host.Run("preset", "import", _directory.File("r.ini"), "--into", target, "--prefer-import");
        Assert.Equal("Woodgrove Bank", PresetSerializer.LoadFile(target).Preset.Unattend.RegisteredOrganization);

        _host.Run("preset", "import", _directory.File("r.ini"), "--into", target, "--parts", "registry", "--replace");
        Assert.Equal("Woodgrove Bank", PresetSerializer.LoadFile(target).Preset.Unattend.RegisteredOrganization);
    }

    /// <summary>Un réglage écrit dans la source compte, même s'il vaut celui d'un preset neuf.</summary>
    [Fact]
    public void Import_TakesValuesEqualToTheDefaults()
    {
        var target = _directory.Save(new Preset { Name = "Atelier", Unattend = { Enabled = true, TimeZone = "UTC", UILanguage = "en-US", UserLocale = "en-US" }, Domain = { Mode = DomainJoinMode.Workgroup, Workgroup = "ATELIER" } });
        var rules = _directory.Write("r.ini", "[Settings]\nPriority=Default\n[Default]\nTimeZoneName=Romance Standard Time\nUILanguage=fr-FR\nJoinWorkgroup=WORKGROUP\n");
        using var json = JsonDocument.Parse(_host.Run("preset", "import", rules, "--into", target, "--json").Output);
        Assert.Equal(["unattend.uiLanguage", "unattend.timeZone", "domain.workgroup"], json.RootElement.GetProperty("conflicts").EnumerateArray().Select(c => c.GetProperty("path").GetString()));
        Assert.Equal(["domain", "unattend"], json.RootElement.GetProperty("sources")[0].GetProperty("parts").EnumerateArray().Select(p => p.GetString()).Order());
        Assert.Equal("UTC", PresetSerializer.LoadFile(target).Preset.Unattend.TimeZone);

        _host.Run("preset", "import", rules, "--into", target, "--prefer-import");
        var taken = PresetSerializer.LoadFile(target).Preset;
        Assert.Equal(("Romance Standard Time", "fr-FR", "en-US", "WORKGROUP"), (taken.Unattend.TimeZone, taken.Unattend.UILanguage, taken.Unattend.UserLocale, taken.Domain.Workgroup));
    }

    /// <summary>Un preset neuf prend le système de ce qu'il reçoit ; un preset rempli garde le sien, et c'est dit.</summary>
    [Fact]
    public void ImportAndMerge_KeepTheSystemOfThePreset()
    {
        var linux = _directory.Save(new Preset { Name = "Serveur", System = PresetSystem.Linux, Linux = { Packages = { Install = ["nginx"] } } }, "linux.ntlike.json");
        var windows = _directory.Save(new Preset { Name = "Poste", Components = { RemoveAppx = ["Un"] } }, "windows.ntlike.json");
        var alone = _host.Run("preset", "import", linux, "-o", _directory.File("neuf"));
        Assert.DoesNotContain("NTL-IMP-", alone.All, StringComparison.Ordinal);
        Assert.Equal(PresetSystem.Linux, PresetSerializer.LoadFile(_directory.File("neuf.ntlike.json")).Preset.System);

        foreach (var result in new[] { _host.Run("preset", "import", linux, "--into", windows, "-o", _directory.File("un")), _host.Run("preset", "merge", windows, linux, "-o", _directory.File("deux")) })
        {
            Assert.Equal(ExitCodes.Success, result.ExitCode);
            Assert.Contains("NTL-IMP-008", result.Errors, StringComparison.Ordinal);
        }

        var both = PresetSerializer.LoadFile(_directory.File("un.ntlike.json")).Preset;
        Assert.Equal((PresetSystem.Windows, "nginx"), (both.System, Assert.Single(both.Linux.Packages.Install)));
        using var json = JsonDocument.Parse(_host.Run("preset", "merge", windows, linux, "--json").Output);
        Assert.Equal("NTL-IMP-008", json.RootElement.GetProperty("issues")[0].GetProperty("code").GetString());
    }

    /// <summary>Les fichiers d'un preset repris dans un autre dossier restent les siens ; à côté de lui, rien n'est récrit.</summary>
    [Fact]
    public void ImportAndMerge_KeepTheFilesOfEachPreset()
    {
        Directory.CreateDirectory(_directory.File("a"));
        Directory.CreateDirectory(_directory.File("b"));
        var first = _directory.Save(new Preset { Name = "A", Drivers = { Sources = [new() { Path = "PilotesA" }] } }, Path.Combine("a", "a.ntlike.json"));
        var second = _directory.Save(new Preset { Name = "B", Drivers = { Sources = [new() { Path = @"{preset}\PilotesB" }] } }, Path.Combine("b", "b.ntlike.json"));
        var (a, b) = (_directory.File("a"), _directory.File("b"));

        Run("import", second, "--into", first);
        Assert.Equal(["PilotesA", b + @"\PilotesB"], Sources(first));
        Run("merge", second, first, "-o", _directory.File("c"));
        Assert.Equal([b + @"\PilotesB", Path.Combine(a, "PilotesA")], Sources(_directory.File("c.ntlike.json")));
        Run("import", second, "-o", Path.Combine(b, "copie"));
        Assert.Equal([@"{preset}\PilotesB"], Sources(Path.Combine(b, "copie.ntlike.json")));
        Run("import", second, "--into", first, "-o", Path.Combine(b, "tout"));
        Assert.Contains(Path.Combine(a, "PilotesA"), Sources(Path.Combine(b, "tout.ntlike.json")));

        void Run(params string[] arguments) => Assert.Equal(ExitCodes.Success, _host.Run(["preset", .. arguments]).ExitCode);
        static IEnumerable<string> Sources(string file) => PresetSerializer.LoadFile(file).Preset.Drivers.Sources.Select(s => s.Path);
    }

    [Fact]
    public void Import_RefusesWhatItCannotRead()
    {
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("preset", "import").ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("preset", "import", _directory.File("absent.xml")).ExitCode);
        Assert.Equal(ExitCodes.ValidationFailed, _host.Run("preset", "import", _directory.Write("a.txt", "bonjour")).ExitCode);
        Assert.Equal(ExitCodes.WindowsRequired, _host.Run("preset", "import", "--this-computer").ExitCode);
        var parts = _host.Run("preset", "import", _directory.Write("r.ini", Rules), "--parts", "inconnue");
        Assert.Equal(ExitCodes.InvalidArguments, parts.ExitCode);
        Assert.Contains("deployment.fog", parts.Errors, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_ReadsThisComputer()
    {
        using var host = CliTestHost.Windows();
        host.Services.AddSingleton<ComputerRegistryRead>((key, _) => Task.FromResult(key.EndsWith("TimeZoneInformation", StringComparison.Ordinal)
            ? new OfflineRegistryKey(key, [], [new OfflineRegistryValue("TimeZoneKeyName", RegistryValueType.String, "Tokyo Standard Time")])
            : null));
        host.Runner.Handler = request => request.FileName.Contains("netsh", StringComparison.OrdinalIgnoreCase) ? FakeProcessRunner.Ok() : null;
        var result = host.Run("preset", "import", "--this-computer", "-o", _directory.File("pc"));
        Assert.True(result.ExitCode == ExitCodes.Success, result.Errors);
        Assert.Equal("Tokyo Standard Time", PresetSerializer.LoadFile(_directory.File("pc.ntlike.json")).Preset.Unattend.TimeZone);
    }

    [Fact]
    public void MergeAndDiff_ShowTheSameChanges()
    {
        var first = _directory.Save(new Preset { Name = "A", Components = { RemoveAppx = ["Un"] }, Unattend = { TimeZone = "UTC" } }, "a.ntlike.json");
        var second = _directory.Save(new Preset { Name = "B", Components = { RemoveAppx = ["Deux"] }, Unattend = { TimeZone = "Tokyo Standard Time" } }, "b.ntlike.json");
        var output = _directory.File("c.ntlike.json");

        var merged = _host.Run("preset", "merge", first, second, "-o", output);
        Assert.Equal(ExitCodes.Success, merged.ExitCode);
        Assert.Contains("  + Application retirée : Deux", merged.Output, StringComparison.Ordinal);
        Assert.Contains("Conflits (1)", merged.Errors, StringComparison.Ordinal);
        Assert.Contains("Fuseau horaire : UTC / Tokyo Standard Time — gardé : UTC", merged.Errors, StringComparison.Ordinal);
        var preset = PresetSerializer.LoadFile(output).Preset;
        Assert.Equal(["Un", "Deux"], preset.Components.RemoveAppx);
        Assert.Equal(("A", "UTC"), (preset.Name, preset.Unattend.TimeZone));

        _host.Run("preset", "merge", first, second, "-o", output, "--force", "--prefer-second");
        Assert.Equal("Tokyo Standard Time", PresetSerializer.LoadFile(output).Preset.Unattend.TimeZone);

        using var json = JsonDocument.Parse(_host.Run("preset", "diff", first, second, "--parts", "components", "--json").Output);
        Assert.All(json.RootElement.EnumerateArray(), d => Assert.Equal("components", d.GetProperty("part").GetString()));
        Assert.Contains("Aucune différence.", _host.Run("preset", "diff", first, first).Output, StringComparison.Ordinal);
    }

    /// <summary>Un preset où tout est rempli : les trois commandes n'écrivent que des noms de page ; les chemins restent dans le JSON.</summary>
    [Theory]
    [InlineData(PresetSystem.Windows)]
    [InlineData(PresetSystem.Linux)]
    public void EveryCommand_ShowsTheNamesOfThePages(PresetSystem system)
    {
        var (full, other) = (PresetFiller.Full(0, _ => "texte un"), PresetFiller.Full(1, _ => "texte deux"));
        full.System = other.System = system;
        var (first, second, empty) = (_directory.Save(full, "a.ntlike.json"), _directory.Save(other, "b.ntlike.json"), _directory.Save(new Preset { System = system }, "vide.ntlike.json"));
        string[][] commands = [["diff", empty, first], ["diff", first, second], ["merge", first, second], ["import", second, "--into", first, "--what-if"], ["import", second, "--into", first, "--what-if", "--replace"]];
        foreach (var command in commands)
        {
            var shown = _host.Run(["preset", .. command]);
            Assert.True(shown.ExitCode == ExitCodes.Success, shown.Errors);
            var lines = shown.All.ReplaceLineEndings("\n").Split('\n').Where(l => l.StartsWith("  ", StringComparison.Ordinal)).ToList();
            Assert.True(lines.Count > 300, $"{command[0]} : {lines.Count}");
            Assert.All(lines, l =>
            {
                Assert.DoesNotMatch(@"\[\d+\]|(^|[\s-])[a-z]+\.[a-z]+[A-Z]| = ", l);
            });

            using var json = JsonDocument.Parse(_host.Run(["preset", .. command, "--json"]).Output);
            var changes = json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement : json.RootElement.GetProperty("changes");
            Assert.All(changes.EnumerateArray(), c => Assert.Subset(new HashSet<string>(["part", "kind", "path", "item", "before", "after"]), c.EnumerateObject().Select(p => p.Name).ToHashSet()));
            Assert.All(changes.EnumerateArray(), c => Assert.NotNull(PresetContract.ResolveType(c.GetProperty("path").GetString()!)));
        }
    }

    /// <summary>Un groupe, un réglage précis ou un réglage d'un objet montré en entier : la différence est la même.</summary>
    [Theory]
    [InlineData("deployment")]
    [InlineData("deployment.fog")]
    [InlineData("deployment.fog.imageName")]
    [InlineData("media")]
    [InlineData("media.editionConfig.editionId")]
    public void Diff_FindsWhatIsInsideTheRequestedPart(string part)
    {
        var first = _directory.Save(new Preset { Name = "A" }, "a.ntlike.json");
        var second = _directory.Save(new Preset { Name = "A", Deployment = { Fog = { ImageName = "Edu77" } }, Media = { EditionConfig = new EditionConfigOptions { EditionId = "Edu77" } }, Unattend = { TimeZone = "UTC" } }, "b.ntlike.json");
        var result = _host.Run("preset", "diff", first, second, "--parts", part);
        Assert.DoesNotContain("Fuseau horaire", result.Output, StringComparison.Ordinal);
        Assert.Contains("Edu77", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void History_KeepsWhatEveryCommandReplaces()
    {
        var path = _directory.File("poste.ntlike.json");
        _host.Run("preset", "new", "-o", path, "--name", "Un");
        Assert.Contains("Aucune version", _host.Run("preset", "history", path).Output, StringComparison.Ordinal);
        _host.Run("preset", "new", "-o", path, "--name", "Deux", "--force");
        _host.Run("preset", "new", "-o", path, "--name", "Trois", "--force");

        using var json = JsonDocument.Parse(_host.Run("preset", "history", path, "--json").Output);
        Assert.Equal([1, 2], json.RootElement.EnumerateArray().Select(v => v.GetProperty("number").GetInt32()));
        Assert.Contains("Un", _host.Run("preset", "history", path, "--diff", "2").Output, StringComparison.Ordinal);

        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("preset", "history", path, "--restore", "9").ExitCode);
        Assert.Equal(ExitCodes.Success, _host.Run("preset", "history", path, "--restore", "2").ExitCode);
        Assert.Equal("Un", PresetSerializer.LoadFile(path).Preset.Name);
        Assert.Equal("Trois", PresetHistory.Load(new PresetHistory(_host.LinuxSettings.File("historique")).List(path)[0]).Name);

        Assert.Contains("oubliées : 3", _host.Run("preset", "history", path, "--clear").Output, StringComparison.Ordinal);
        Assert.Contains("Aucune version", _host.Run("preset", "history", path).Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_RemovesPrivateData()
    {
        var path = _directory.Save(new Preset { Name = "Poste Woodgrove", Unattend = { RegisteredOrganization = "Woodgrove Bank", AdministratorPassword = SecretValue.FromPlain("Mot-tres-prive") } });
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("preset", "export", path).ExitCode);
        var result = _host.Run("preset", "export", path, "--anonymous", "-o", _directory.File("copie"));
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Organisation : ", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Mot-tres-prive", result.All, StringComparison.Ordinal);
        var copy = File.ReadAllText(_directory.File("copie.ntlike.json"));
        Assert.DoesNotContain("Woodgrove", copy, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Mot-tres-prive", copy, StringComparison.Ordinal);
    }

    /// <summary>Un réglage mal écrit n'est lu par aucune commande : chacune le dit, sans gêner la sortie JSON ni refuser.</summary>
    [Fact]
    public void UnknownSetting_IsReportedByEveryCommand()
    {
        var good = _directory.Save(new Preset { Name = "Bon", Unattend = { TimeZone = "UTC" } }, "bon.ntlike.json");
        var bad = _directory.Write("mauvais.ntlike.json", File.ReadAllText(good).Replace("\"timeZone\"", "\"timeZoen\"", StringComparison.Ordinal));
        string[][] commands =
        [
            ["diff", good, bad], ["diff", bad, good, "--json"], ["merge", good, bad], ["export", bad, "--anonymous"], ["export", bad, "--anonymous", "--json"],
            ["import", good, "--into", bad, "--what-if"], ["import", good, "--into", bad, "--what-if", "--json"], ["history", bad, "--diff", "1"],
        ];
        _host.Run("preset", "merge", good, good, "-o", bad, "--force");
        File.WriteAllText(bad, File.ReadAllText(good).Replace("\"timeZone\"", "\"timeZoen\"", StringComparison.Ordinal));
        foreach (var command in commands)
        {
            var result = _host.Run(["preset", .. command]);
            Assert.True(result.ExitCode == ExitCodes.Success, $"{string.Join(' ', command)} : {result.All}");
            Assert.Contains("mauvais.ntlike.json", result.Errors, StringComparison.Ordinal);
            Assert.Contains("NTL-PRESET-010", result.Errors, StringComparison.Ordinal);
            Assert.Contains("timeZoen", result.Errors, StringComparison.Ordinal);
            Assert.DoesNotContain("bon.ntlike.json", result.Errors, StringComparison.Ordinal);
            if (command[^1] == "--json")
            {
                using var output = JsonDocument.Parse(result.Output);
            }
        }

        var merged = _host.Run("preset", "merge", good, bad, "--json");
        Assert.Equal(string.Empty, merged.Errors);
        using var json = JsonDocument.Parse(merged.Output);
        var issue = Assert.Single(json.RootElement.GetProperty("issues").EnumerateArray());
        Assert.Equal(("NTL-PRESET-010", "unattend.timeZoen"), (issue.GetProperty("code").GetString(), issue.GetProperty("path").GetString()));
    }
}
