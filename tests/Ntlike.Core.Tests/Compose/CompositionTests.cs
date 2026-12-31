using Ntlike.Core.Compose;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Downloads;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Compose;

/// <summary>Fichiers des compositions d'un espace de travail.</summary>
public sealed class CompositionStoreTests : IDisposable
{
    private readonly DownloadSandbox _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void A_file_that_cannot_be_read_is_listed_with_its_reason()
    {
        var store = new CompositionStore(_folder.At("travail"));
        store.Save(new Composition { Name = "Bonne" });
        File.WriteAllText(Path.Combine(store.Folder, "Abîmée.composition.json"), "{ \"name\": \"Abîmée\", \"trial\": \"oui\" }");
        File.WriteAllText(Path.Combine(store.Folder, "Vide.composition.json"), "null");

        Assert.Equal(["Bonne"], store.List().Select(k => k.Composition.Name));
        Assert.Equal(["Abîmée", "Vide"], store.ListUnreadable().Select(u => u.Name));
        Assert.Contains("trial", store.FindUnreadable("Abîmée")!.Reason, StringComparison.Ordinal);
        Assert.Null(store.FindUnreadable("Bonne"));
        Assert.Null(store.FindUnreadable("Absente"));
    }
}

public sealed class CompositionTests : IDisposable
{
    private readonly DownloadSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    public static TheoryData<Composition, string> Names => new()
    {
        { new Composition { Version = "26H2", Editions = ["Professional"], Languages = ["fr-FR"] }, "Windows 11 Pro 26H2 fr-FR" },
        { new Composition { Family = WindowsFamily.Windows10, Languages = ["de-DE", "fr-FR"], Architecture = ImageArchitecture.X86 }, "Windows 10 de-DE fr-FR x86" },
        { new Composition { Version = "24H2", Editions = ["Core", "Professional"], Updates = CompositionUpdates.Build, Build = "26100.4349" }, "Windows 11 24H2 fr-FR 26100.4349" },
        { new Composition { System = PresetSystem.Linux, Distribution = "ubuntu", Version = "26.04", Variant = "live-server" }, "Ubuntu 26.04 live-server" },
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void Name_is_proposed(Composition composition, string expected) => Assert.Equal(expected, composition.SuggestName());

    public static TheoryData<Composition, string> Mistakes => new()
    {
        { new Composition(), ComposeIssueCodes.InvalidName },
        { new Composition { Name = "a", Editions = ["Pro/../x"] }, ComposeIssueCodes.InvalidEdition },
        { new Composition { Name = "a", Languages = ["xx-QQ"] }, ComposeIssueCodes.InvalidLanguage },
        { new Composition { Name = "a", Updates = CompositionUpdates.Build, Build = "demain" }, ComposeIssueCodes.InvalidBuild },
        { new Composition { Name = "a", Architecture = ImageArchitecture.Unknown }, ComposeIssueCodes.InvalidSystem },
        { new Composition { Name = "a", System = PresetSystem.Linux }, ComposeIssueCodes.InvalidSystem },
        { new Composition { Name = "a", System = PresetSystem.Linux, Distribution = "debian", Updates = CompositionUpdates.Build }, ComposeIssueCodes.InvalidBuild },
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void Mistakes_are_named(Composition composition, string code)
    {
        var issue = Assert.Single(composition.Validate());
        Assert.Equal((IssueSeverity.Error, code), (issue.Severity, issue.Code));
        Assert.NotNull(issue.Path);
    }

    [Fact]
    public void Fingerprint_changes_with_the_image_only()
    {
        var composition = new Composition { Name = "a", Version = "26H2" };
        var before = composition.Fingerprint("{}");
        Assert.Equal(before, (composition with { Name = "b", Trial = CompositionTrial.Required, Output = @"D:\x.iso" }).Fingerprint("{}"));
        Assert.NotEqual(before, composition.Fingerprint("{ }"));
        Assert.NotEqual(before, (composition with { Languages = ["de-DE"] }).Fingerprint("{}"));
    }

    [Fact]
    public void Compositions_are_kept_with_the_state_of_their_image()
    {
        var store = new CompositionStore(_sandbox.Folder);
        Assert.Empty(store.List());
        var composition = new Composition { Name = "Poste : été", Editions = ["Professional"], Languages = ["fr-FR"], Trial = CompositionTrial.WhenPossible };
        store.Save(composition);
        store.Save(composition.Name, new CompositionState { Version = "26300.1", Updates = [new("id", UpdateKind.Cumulative, "KB1")] });
        store.Save(composition with { Version = "26H2" });

        var kept = Assert.Single(store.List());
        Assert.Equal(("Poste : été", "26H2", CompositionTrial.WhenPossible, "26300.1"), (kept.Composition.Name, kept.Composition.Version, kept.Composition.Trial, kept.State.Version));
        Assert.Equal("KB1", Assert.Single(kept.State.Updates).Name);
        Assert.Equal(kept.Composition.Name, store.Find("Poste : été")!.Composition.Name);

        // Un fichier copié à la main est une autre composition, qui porte son nom.
        File.Copy(Path.Combine(store.Folder, composition.FileName + ".composition.json"), Path.Combine(store.Folder, "Copie.composition.json"));
        Assert.Equal(["Copie", "Poste : été"], store.List().Select(k => k.Composition.Name));
        Assert.Null(store.Find("Copie")!.State.Version);
        File.Move(Path.Combine(store.Folder, "Copie.composition.json"), Path.Combine(store.Folder, "Copie (2).composition.json"));
        Assert.Single(store.List());

        // Un fichier abîmé ne cache pas les autres.
        File.WriteAllText(Path.Combine(store.Folder, "abime.composition.json"), "{ \"name\": ");
        Assert.Single(store.List());

        using (store.TryLock(composition.Name))
        {
            Assert.Null(store.TryLock(composition.Name));
        }

        store.Delete(composition.Name);
        Assert.Empty(store.List());
        Assert.Null(store.Find(composition.Name));
    }

    [Theory]
    [InlineData(null, @"C:\W\Output\Essai-_-2.iso")]
    [InlineData(@"D:\Images\", @"D:\Images\Essai-_-2.iso")]
    [InlineData(@"D:\Images\poste", @"D:\Images\poste.iso")]
    [InlineData(@"{output}\a.iso", @"C:\W\Output\a.iso")]
    [InlineData("a.iso", @"C:\W\Output\a.iso")]
    public void Output_is_named_after_the_composition(string? output, string expected) =>
        Assert.Equal(expected.Replace("Essai-_-2", Core.Media.IsoOutputPath.SanitizeFileName("Essai : 2")), CompositionPlanner.OutputOf(new Composition { Name = "Essai : 2", Output = output }, @"C:\W", ".iso"));

    [Fact]
    public void Preset_of_the_person_is_adapted_and_never_changed()
    {
        var own = new Preset { Name = "Poste" };
        own.Languages.Add.Add("es-ES");
        var before = PresetSerializer.Save(own);
        WimImageInfo[] media = [new() { Index = 1, Languages = ["en-US"] }];
        var composition = new Composition { Name = "a", Editions = ["Professional"], Languages = ["ca-ES", "de-DE", "es-ES"], Updates = CompositionUpdates.Build, Build = " 26100.4349 " };

        var adapted = CompositionPlanner.Adapt(composition, own, media);
        Assert.Equal(before, PresetSerializer.Save(own));
        Assert.Equal(["es-ES", "ca-ES", "de-DE"], adapted.Languages.Add);
        Assert.Equal((true, "ca-ES", true, true), (adapted.Languages.Download, adapted.Languages.Default, adapted.Languages.Setup, adapted.Languages.Recovery));
        Assert.Equal((true, "26100.4349"), (adapted.Updates.Online.Enabled, adapted.Updates.Online.Build));
        Assert.True(adapted.Output is { CreateIso: true, RemoveOtherEditions: true });
        Assert.True(adapted.BootImage is { Enabled: true, ProcessWinPE: true, ProcessSetup: true, ServiceWinRE: true });

        // Un support qui a déjà les langues demandées n'en reçoit aucune.
        media = [new() { Index = 1, Languages = ["ca-ES", "de-DE", "es-ES"] }];
        adapted = CompositionPlanner.Adapt(composition with { Updates = CompositionUpdates.AsPublished }, null, media);
        Assert.Empty(adapted.Languages.Add);
        Assert.False(adapted.Updates.Online.Enabled);
        Assert.Null(adapted.Languages.Default);
    }

    /// <summary>
    /// Une construction revient à la composition que son journal nomme, sinon à celle qui l'attend. Une construction ordinaire reste
    /// ordinaire à côté d'une composition qui en attend une autre, ou qui n'attend rien.
    /// </summary>
    [Theory]
    [InlineData(null, "20260101-010101", "Parc")]
    [InlineData(null, "20260101-020202", null)]
    [InlineData("Serveurs", "20260101-020202", "Serveurs")]
    [InlineData("Serveurs", "20260101-010101", "Serveurs")]
    public void A_stopped_build_belongs_to_the_composition_that_waits_for_it(string? written, string id, string? owner)
    {
        IReadOnlyList<KeptComposition> kept =
        [
            new(new Composition { Name = "Atelier" }, new CompositionState()),
            new(new Composition { Name = "Parc" }, new CompositionState { Pending = new PendingComposition("20260101-010101", "e", "b", []) }),
        ];

        Assert.Equal(owner, CompositionStore.OwnerOf(new BuildJournal { Workspace = @"D:\NTLike", Id = id, Composition = written }, kept));
        Assert.Null(CompositionStore.OwnerOf(new BuildJournal { Workspace = @"D:\NTLike", Id = id }, []));
    }
}
