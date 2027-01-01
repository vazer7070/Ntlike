using Ntlike.Core.Compose;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Security;
using Ntlike.Core.Trials;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Compose;

/// <summary>L'étape entière : support téléchargé et préparé, mises à jour, ISO, puis « Mettre à jour » sur ce que Microsoft publie ensuite.</summary>
public sealed class ComposerTests : IAsyncLifetime
{
    private readonly ComposeWorld _world = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _world.DisposeAsync();

    [Fact]
    public async Task One_request_downloads_updates_and_writes_the_iso()
    {
        var steps = new List<CompositionProgress>();
        var outcome = await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { Progress = new Recorder(steps) });

        AssertBuilt(outcome);
        Assert.Equal(CompositionOutcomeState.Built, outcome.State);
        var edition = Assert.Single(WindowsImageReader.ReadEditions(_world.Kept));
        Assert.Equal(("Professional", 8037), (edition.EditionId!, edition.ServicePackBuild!.Value));

        // Le fichier d'un support 25H2 dit 26100 ; la version gardée est celle que Microsoft a publiée.
        Assert.Equal(26100, edition.Build);
        Assert.Contains(FakeWindowsTools.Cumulative(ComposeWorld.Second), await _world.PackagesAsync(_world.Kept));
        Assert.Equal(ComposeWorld.Second, outcome.Kept.Version);
        Assert.Equal(_world.Kept, Core.Execution.LocalPathFileSystem.PathForThisComputer(outcome.Kept.Path!));
        Assert.Null(outcome.Kept.Pending);
        Assert.Equal((UpdateKind.Cumulative, "KB5100001"), Assert.Single(outcome.Kept.Updates) is var u ? (u.Kind, u.Name.Split(' ')[0]) : default);

        // Rien ne reste à côté de l'image, et un seul avancement est donné, sans retour en arrière.
        Assert.Equal(["Windows 11 Pro 25H2 fr-FR.iso", "Windows 11 Pro 25H2 fr-FR.rapport.html", "Windows 11 Pro 25H2 fr-FR.rapport.json"], Directory.GetFileSystemEntries(Path.GetDirectoryName(_world.Kept)!).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(steps.Select(s => s.Percent).Order(), steps.Select(s => s.Percent));
        Assert.Equal(100, steps[^1].Percent);
        Assert.Contains(steps, s => s.Title.StartsWith("Téléchargement : Windows 11 25H2", StringComparison.Ordinal));
        Assert.Contains(steps, s => s.Title == "Préparation du support");
    }

    [Fact]
    public async Task Nothing_is_rebuilt_until_microsoft_publishes_something()
    {
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample()));
        var (bytes, commands, hits) = (File.ReadAllBytes(_world.Kept), _world.Tools.Commands.Count, _world.Server.Hits("http:/" + _world.MediaAddress));

        var outcome = await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { IfNewer = true });
        Assert.Equal((CompositionOutcomeState.NothingToDo, null), (outcome.State, outcome.Error));
        Assert.Equal((commands, hits), (_world.Tools.Commands.Count, _world.Server.Hits("http:/" + _world.MediaAddress)));
        Assert.Equal(bytes, File.ReadAllBytes(_world.Kept));

        // Un support refait par Microsoft avec ce que l'image a déjà n'est pas une nouveauté ; ses mises à jour non plus.
        _world.PublishMedia(ComposeWorld.Second);
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { IfNewer = true })).State);

        _world.PublishCumulative(2, ComposeWorld.Third, 5100002, "12/8/2026");
        outcome = await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { IfNewer = true });
        AssertBuilt(outcome);
        Assert.Equal(["Mise à jour publiée : KB5100002 (mise à jour cumulative)."], outcome.Look!.Reasons);
        Assert.Equal(8117, Assert.Single(WindowsImageReader.ReadEditions(_world.Kept)).ServicePackBuild);
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { IfNewer = true })).State);
    }

    /// <summary>Un support plus récent que l'image et que toutes les mises à jour du catalogue est une nouveauté, une seule fois.</summary>
    [Fact]
    public async Task A_media_ahead_of_the_catalog_is_taken_once()
    {
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample()));
        _world.PublishMedia(ComposeWorld.Third);

        var outcome = await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { IfNewer = true });

        AssertBuilt(outcome);
        Assert.StartsWith("Nouvelle image de départ : ", Assert.Single(outcome.Look!.Reasons), StringComparison.Ordinal);
        Assert.Equal(8117, Assert.Single(WindowsImageReader.ReadEditions(_world.Kept)).ServicePackBuild);
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { IfNewer = true })).State);
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("deleted")]
    [InlineData("definition")]
    [InlineData("older")]
    public async Task The_kept_image_itself_is_compared_never_a_date(string change)
    {
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample()));
        var composition = ComposeWorld.Sample();
        switch (change)
        {
            case "changed":
                // Quelqu'un a remis l'image d'avant, sans mise à jour, à la même place.
                new TestIso("X").File("sources/install.wim", FakeWindowsTools.Install(ComposeWorld.First, "fr-FR", "Professional").ToArray()).Save(_world.Kept);
                break;
            case "older":
                File.SetLastWriteTimeUtc(_world.Kept, new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc));
                break;
            case "deleted":
                File.Delete(_world.Kept);
                break;
            default:
                composition = composition with { Editions = ["Professional", "Core"] };
                break;
        }

        var look = await _world.CreateComposer().LookAsync(composition);
        Assert.False(look.HasErrors, string.Join('\n', look.Issues));
        Assert.Equal(change != "older", look.IsNeeded);
        Assert.Contains(change switch { "changed" => "KB5100001", "deleted" => "Image absente", "definition" => "La composition ou son preset a changé.", _ => string.Empty }, string.Join('\n', look.Reasons), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("media")]
    [InlineData("updates")]
    public async Task An_unread_catalogue_is_never_taken_for_nothing_new(string part)
    {
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample()));
        if (part == "media")
        {
            _world.Server.Files.Remove("/win11.xml");
        }
        else
        {
            _world.Site.IsDown = true;
        }

        var outcome = await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { IfNewer = true });
        Assert.Equal(CompositionOutcomeState.Unreachable, outcome.State);
        Assert.NotNull(outcome.Error);
        Assert.True(File.Exists(_world.Kept));
        Assert.Equal(outcome.Error, outcome.Kept.Error);
        Assert.Equal(ComposeWorld.Second, outcome.Kept.Version);
    }

    [Theory]
    [InlineData("/Add-Package")]
    [InlineData("install-export.wim")]
    [InlineData("création de l'ISO")]
    public async Task The_previous_image_stays_whichever_step_fails(string command)
    {
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample()));
        var before = File.ReadAllBytes(_world.Kept);
        var report = File.ReadAllText(Path.ChangeExtension(_world.Kept, ".rapport.html"));
        _world.PublishCumulative(2, ComposeWorld.Third, 5100002, "12/8/2026");
        _world.Tools.Fails = c => c.Contains(command, StringComparison.Ordinal) && !c.Contains("WinRE", StringComparison.Ordinal) ? 5 : null;

        var outcome = await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { IfNewer = true });
        Assert.Equal(CompositionOutcomeState.Failed, outcome.State);
        Assert.Equal(before, File.ReadAllBytes(_world.Kept));
        Assert.Equal(report, File.ReadAllText(Path.ChangeExtension(_world.Kept, ".rapport.html")));
        Assert.Equal((ComposeWorld.Second, outcome.Error), (outcome.Kept.Version, outcome.Kept.Error));
        Assert.True((await _world.CreateComposer().LookAsync(ComposeWorld.Sample())).Resumes);

        // Demandée de nouveau, la construction continue où elle s'est arrêtée.
        _world.Tools.Fails = null;
        _world.Tools.Commands.Clear();
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { IfNewer = true }));
        Assert.Equal(8117, Assert.Single(WindowsImageReader.ReadEditions(_world.Kept)).ServicePackBuild);
        Assert.DoesNotContain(_world.Tools.Commands, c => c.Contains("copie du dossier de support", StringComparison.Ordinal));
        Assert.Null(_world.CreateComposer().Store.Find(ComposeWorld.Sample().Name)!.State.Error);
    }

    [Fact]
    public async Task A_cancelled_download_and_a_cancelled_build_continue()
    {
        using var stop = new CancellationTokenSource();
        var build = _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { Progress = new Recorder([], p => { if (p.Title.StartsWith("Téléchargement", StringComparison.Ordinal)) { stop.Cancel(); } }) }, stop.Token);
        Assert.Equal(CompositionOutcomeState.Cancelled, (await build).State);
        Assert.False(File.Exists(_world.Kept));

        using var second = new CancellationTokenSource();
        _world.Tools.Before = c => { if (c.StartsWith("/Export-Image", StringComparison.Ordinal) && c.Contains("install-export", StringComparison.Ordinal)) { second.Cancel(); } };
        Assert.Equal(CompositionOutcomeState.Cancelled, (await _world.BuildAsync(ComposeWorld.Sample(), null, second.Token)).State);

        _world.Tools.Before = null;
        _world.Tools.Commands.Clear();
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample()));
        Assert.DoesNotContain(_world.Tools.Commands, c => c.Contains("/Add-Package", StringComparison.Ordinal) && c.Contains(@"Mount\Install", StringComparison.Ordinal));
        Assert.Equal(1, _world.Server.Requests.Count(r => r.Path == _world.MediaAddress && r.Method == "GET" && r.Header("Range") is null));
    }

    /// <summary>Une composition renommée après un arrêt se construit sans rien demander, à sa nouvelle place.</summary>
    [Fact]
    public async Task A_stopped_build_never_blocks_its_renamed_composition()
    {
        _world.Tools.Fails = c => c.Contains("création de l'ISO", StringComparison.Ordinal) ? 5 : null;
        Assert.Equal(CompositionOutcomeState.Failed, (await _world.BuildAsync(ComposeWorld.Sample())).State);
        _world.Tools.Fails = null;
        var store = _world.CreateComposer().Store;
        var renamed = ComposeWorld.Sample(c => c with { Name = "Poste comptabilité" });
        store.Save(renamed.Name, store.Find(ComposeWorld.Sample().Name)!.State);
        store.Delete(ComposeWorld.Sample().Name);

        AssertBuilt(await _world.BuildAsync(renamed));
        Assert.Single(WindowsImageReader.ReadEditions(_world.Output("Poste comptabilité.iso")));
        Assert.False(File.Exists(_world.Kept));
        Assert.Null(store.Find(renamed.Name)!.State.Pending);
    }

    [Fact]
    public async Task A_new_publication_replaces_a_stopped_build()
    {
        _world.Tools.Fails = c => c.Contains("création de l'ISO", StringComparison.Ordinal) ? 5 : null;
        Assert.Equal(CompositionOutcomeState.Failed, (await _world.BuildAsync(ComposeWorld.Sample())).State);
        _world.Tools.Fails = null;
        _world.PublishCumulative(2, ComposeWorld.Third, 5100002, "12/8/2026");

        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample()));
        Assert.Equal(8117, Assert.Single(WindowsImageReader.ReadEditions(_world.Kept)).ServicePackBuild);
        Assert.Empty(await _world.Tools.GetMountedImagesAsync());
    }

    [Fact]
    public async Task An_update_missing_from_the_image_stops_before_the_replacement()
    {
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample()));
        var before = File.ReadAllBytes(_world.Kept);
        _world.Site.Updates.Add(new Downloads.Updates.SiteUpdate(Downloads.Updates.CatalogSite.Id(5), $"2026-12 Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB5100005) ({ComposeWorld.Third})", "12/8/2026")
        {
            Files = [("windows11.0-kb5100005-x64_x.msu", "Package_for_ServicingStack_8117~31bf3856ad364e35~amd64~~26200.8117.1.1"u8.ToArray())],
        });

        var outcome = await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { IfNewer = true });
        Assert.Equal(CompositionOutcomeState.Failed, outcome.State);
        Assert.Contains("KB5100005", outcome.Error, StringComparison.Ordinal);
        Assert.Contains("L'image précédente reste en place.", outcome.Error, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_world.Kept));
    }

    [Theory]
    [InlineData(CompositionResult.Folder)]
    [InlineData(CompositionResult.Wim)]
    public async Task Folder_and_wim_replace_the_previous_ones(CompositionResult result)
    {
        var composition = ComposeWorld.Sample(c => c with { Result = result });
        AssertBuilt(await _world.BuildAsync(composition));
        _world.PublishCumulative(2, ComposeWorld.Third, 5100002, "12/8/2026");
        var outcome = await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true });
        AssertBuilt(outcome);

        var path = Path.ChangeExtension(_world.Kept, result == CompositionResult.Wim ? ".wim" : null).TrimEnd('.');
        Assert.Equal(result == CompositionResult.Folder, Directory.Exists(path));
        Assert.Equal(8117, Assert.Single(WindowsImageReader.ReadEditions(path)).ServicePackBuild);
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true })).State);
        Assert.DoesNotContain(Directory.GetFileSystemEntries(Path.GetDirectoryName(path)!), p => p.EndsWith(".nouveau", StringComparison.Ordinal) || p.EndsWith(".ancien", StringComparison.Ordinal));
    }

    /// <summary>Un échec que le plan tolère (étape facultative) reste un avertissement : il ne refuse pas l'image nuit après nuit.</summary>
    [Fact]
    public async Task A_failure_the_plan_tolerates_is_a_kept_warning_and_the_image_is_published()
    {
        var preset = new Preset { Name = "Poste" };
        preset.Output.Renames.Add(new EditionRename { Index = 2, Name = "Poste de bureau" });
        var file = _world.At("poste.json");
        PresetSerializer.SaveFile(file, preset);
        var composition = ComposeWorld.Sample(c => c with { Preset = file });
        _world.Tools.Fails = c => c.Contains("renommage des éditions", StringComparison.Ordinal) ? 5 : null;

        var outcome = await _world.BuildAsync(composition);
        AssertBuilt(outcome);
        Assert.Equal(8037, Assert.Single(WindowsImageReader.ReadEditions(_world.Kept)).ServicePackBuild);
        Assert.Equal(["Étape en échec : Renommage des éditions (nom affiché par le programme d'installation)."], outcome.Kept.Warnings);
        Assert.Null(outcome.Kept.Error);
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true })).State);
        Assert.Single(_world.CreateComposer().Store.Find(composition.Name)!.State.Warnings);
    }

    /// <summary>Seules les mises à jour que la composition a choisies comptent : un paquet du preset « non applicable » ne refuse pas l'image.</summary>
    [Fact]
    public async Task A_package_of_the_preset_that_does_not_apply_never_refuses_the_image()
    {
        var refused = new ReportEntry(ReportSections.Updates, ReportStatus.Refused, "KB5005260 (mise à jour Safe OS)") { Detail = "Non applicable à cette image (0x800F081E)" };
        _world.Tools.Says = c => c.Contains("remplacement de l'image par l'export", StringComparison.Ordinal) ? [refused.ToLine()] : [];
        var outcome = await _world.BuildAsync(ComposeWorld.Sample());
        AssertBuilt(outcome);
        Assert.Contains(outcome.Result!.Steps.SelectMany(s => s.Report), e => (e.Status, e.Name) == (ReportStatus.Refused, refused.Name));
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { IfNewer = true })).State);
    }

    /// <summary>Le contrôle relit la nouvelle image : une autre édition, ou un build d'avant l'image de départ, ne remplace rien.</summary>
    [Theory]
    [InlineData("Core", "26200.8000", "Éditions de la nouvelle image : Core, au lieu de Professional.")]
    [InlineData("Professional", "26200.7000", "Build de la nouvelle image : 26200.7000, en deçà de l'image de départ (26200.8000).")]
    public async Task The_check_reads_the_new_image_itself(string edition, string build, string problem)
    {
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample()));
        var before = File.ReadAllBytes(_world.Kept);
        _world.PublishCumulative(2, ComposeWorld.Third, 5100002, "12/8/2026");

        // Une commande du preset, un autre programme : quelque chose remplace l'image juste avant l'ISO.
        _world.Tools.Before = c =>
        {
            if (c.Contains("création de l'ISO", StringComparison.Ordinal))
            {
                FakeWindowsTools.Install(build, "de-DE", edition).Save(Path.Combine(_world.Workspace, "Media", "sources", "install.wim"));
            }
        };

        var outcome = await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { IfNewer = true });
        Assert.Equal(CompositionOutcomeState.Failed, outcome.State);
        Assert.Contains(problem + " L'image précédente reste en place.", outcome.Error, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_world.Kept));
        Assert.Contains(outcome.Result!.Warnings, w => w.Contains("Langue demandée absente de la nouvelle image : fr-FR.", StringComparison.Ordinal));
    }

    /// <summary>L'ISO et le disque virtuel du preset attendent aussi le contrôle, puis prennent la place que dit le preset.</summary>
    [Theory]
    [InlineData(CompositionResult.Folder)]
    [InlineData(CompositionResult.Wim)]
    public async Task The_other_files_of_the_preset_wait_for_the_check_and_keep_their_place(CompositionResult result)
    {
        var preset = new Preset { Name = "Poste" };
        (preset.Output.CreateIso, preset.Output.IsoPath) = (true, @"{output}\iso\poste.iso");
        var file = _world.At("poste.json");
        PresetSerializer.SaveFile(file, preset);
        var composition = ComposeWorld.Sample(c => c with { Result = result, Preset = file });
        AssertBuilt(await _world.BuildAsync(composition));
        var iso = _world.Output(Path.Combine("iso", "poste.iso"));
        Assert.Equal(8037, Assert.Single(WindowsImageReader.ReadEditions(iso)).ServicePackBuild);
        var before = File.ReadAllBytes(iso);
        _world.Site.Updates.Add(new Downloads.Updates.SiteUpdate(Downloads.Updates.CatalogSite.Id(5), $"2026-12 Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB5100005) ({ComposeWorld.Third})", "12/8/2026")
        {
            Files = [("windows11.0-kb5100005-x64_x.msu", "Package_for_ServicingStack_8117~31bf3856ad364e35~amd64~~26200.8117.1.1"u8.ToArray())],
        });

        var outcome = await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true });
        Assert.Equal(CompositionOutcomeState.Failed, outcome.State);
        Assert.Contains("L'image précédente reste en place.", outcome.Error, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(iso));

        (preset.Output.VirtualDisk.Enabled, preset.Output.VirtualDisk.Path) = (true, @"{output}\disques\poste.vhdx");
        PresetSerializer.SaveFile(file, preset);
        var draft = await _world.BuildAsync(composition, new ComposeOptions { WhatIf = true });
        Assert.NotNull(draft.Plan?.Contents);
        var folder = new WorkspaceLayout(_world.Workspace).OutputDirectory;
        Assert.Equal(
            [WinPath.Combine(folder, "iso", "poste.iso"), WinPath.Combine(folder, "disques", "poste.vhdx")],
            draft.Plan!.Contents!.Outputs.Where(o => o.Label is "ISO" or "Disque virtuel").Select(o => o.Path));
    }

    /// <summary>Un dossier produit remplace tout ce que contient sa place : les fichiers de quelqu'un n'y passent jamais.</summary>
    [Fact]
    public async Task A_folder_with_other_files_is_never_replaced()
    {
        var folder = _world.Output("Partage");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "photos.zip");
        File.WriteAllText(file, "à garder");
        var composition = ComposeWorld.Sample(c => c with { Result = CompositionResult.Folder, Output = @"{output}\Partage" });

        Assert.Contains((await _world.CreateComposer().LookAsync(composition)).Issues, i => i is { Severity: IssueSeverity.Error, Code: ComposeIssueCodes.InvalidOutput });
        var outcome = await _world.BuildAsync(composition);
        Assert.Equal((CompositionOutcomeState.Refused, "à garder"), (outcome.State, File.ReadAllText(file)));
        Assert.StartsWith("Ce dossier contient d'autres fichiers", outcome.Error, StringComparison.Ordinal);
        Assert.Equal(0, _world.Server.Hits("http:/" + _world.MediaAddress));

        // Le même, comme dossier où ranger l'image.
        composition = composition with { Output = composition.Output + @"\" };
        outcome = await _world.BuildAsync(composition);
        AssertBuilt(outcome);
        Assert.Equal("à garder", File.ReadAllText(file));

        // Un fichier déposé depuis dans l'image gardée.
        file = Path.Combine(folder, composition.Name, "notes.txt");
        File.WriteAllText(file, "à garder aussi");
        outcome = await _world.BuildAsync(composition);
        Assert.Equal((CompositionOutcomeState.Refused, "à garder aussi"), (outcome.State, File.ReadAllText(file)));
        File.Delete(file);
    }

    [Fact]
    public async Task What_is_asked_is_told_before_anything_is_downloaded()
    {
        var composition = ComposeWorld.Sample();
        var look = await _world.CreateComposer().LookAsync(composition);
        Assert.Equal(["Image pas encore construite."], look.Reasons);
        Assert.Equal([CompositionItemKind.Image, CompositionItemKind.Update], look.Items.Select(i => i.Kind));
        Assert.Equal(look.Items.Sum(i => i.Size), look.DownloadBytes);
        Assert.True(look is { IsMeasured: false, Duration.TotalMinutes: > 30, DiskBytes: > 10L << 30 });
        Assert.Equal(0, _world.Server.Hits("http:/" + _world.MediaAddress));
        Assert.Empty(_world.Tools.Commands);

        CompositionLook? told = null;
        var refused = await _world.BuildAsync(composition, new ComposeOptions { Confirm = (l, _) => { told = l; return Task.FromResult(false); } });
        Assert.Equal((CompositionOutcomeState.Cancelled, look.DownloadBytes), (refused.State, told!.DownloadBytes));

        var draft = await _world.BuildAsync(composition, new ComposeOptions { WhatIf = true });
        Assert.True(draft.State == CompositionOutcomeState.Planned, string.Join('\n', draft.Issues));
        Assert.Equal(["compose:check", "compose:place"], draft.Plan!.Steps.Select(s => s.Id).Where(i => i.StartsWith("compose:", StringComparison.Ordinal)));
        Assert.Equal(0, _world.Server.Hits("http:/" + _world.MediaAddress));
        Assert.Empty(_world.Tools.Commands);

        // Une construction faite donne une durée mesurée à la suivante.
        AssertBuilt(await _world.BuildAsync(composition));
        Assert.True((await _world.CreateComposer().LookAsync(composition)).IsMeasured);
    }

    [Theory]
    [InlineData("edition", ComposeIssueCodes.NotPublished)]
    [InlineData("published", ComposeIssueCodes.NotPublished)]
    [InlineData("source", ComposeIssueCodes.InvalidSource)]
    [InlineData("preset", ComposeIssueCodes.InvalidPreset)]
    [InlineData("language", ComposeIssueCodes.InvalidLanguage)]
    [InlineData("KB1234567", ComposeIssueCodes.NotPublished)]
    [InlineData("26200.9999", ComposeIssueCodes.NotPublished)]
    public async Task An_impossible_request_is_refused_with_its_reason(string part, string code)
    {
        var outcome = await _world.BuildAsync(ComposeWorld.Sample(c => part switch
        {
            "edition" => c with { Editions = ["Enterprise"] },
            "published" => c with { Languages = ["ca-ES"] },
            "source" => c with { Source = _world.At("absente.iso") },
            "preset" => c with { Preset = _world.At("absent.json") },
            "language" => c with { Languages = ["xx-QQ"] },
            _ => c with { Updates = CompositionUpdates.Build, Build = part },
        }));
        Assert.Equal((CompositionOutcomeState.Refused, code), (outcome.State, Assert.Single(outcome.Issues).Code));
        Assert.True(outcome.Error!.Length <= 120, outcome.Error);
    }

    [Fact]
    public async Task A_language_microsoft_does_not_publish_is_added_to_the_english_media()
    {
        _world.PublishMedia(ComposeWorld.First, "en-us");
        var composition = ComposeWorld.Sample(c => c with { Languages = ["ca-ES"] });
        var look = await _world.CreateComposer(s => s with { RemoteSize = (_, _) => Task.FromResult<long?>(6_000_000_000) }).LookAsync(composition);
        Assert.Contains(look.Issues, i => i.Code == ComposeIssueCodes.LanguageAdded);
        Assert.Equal(6_000_000_000, Assert.Single(look.Items, i => i.Kind == CompositionItemKind.Language).Size);
        Assert.True(look.DownloadBytes > 6_000_000_000);

        // Une langue ajoutée à un support français compte de même.
        _world.PublishMedia(ComposeWorld.First);
        look = await _world.CreateComposer().LookAsync(ComposeWorld.Sample(c => c with { Languages = ["fr-FR", "de-DE"] }), refresh: true);
        Assert.DoesNotContain(look.Issues, i => i.Code == ComposeIssueCodes.LanguageAdded);
        Assert.Single(look.Items, i => i.Kind == CompositionItemKind.Language);
    }

    [Fact]
    public async Task Two_requests_for_the_same_composition_do_not_run_together()
    {
        var composer = _world.CreateComposer();
        composer.Store.Save(ComposeWorld.Sample());
        using (composer.Store.TryLock(ComposeWorld.Sample().Name))
        {
            Assert.Equal(CompositionOutcomeState.Busy, (await _world.BuildAsync(ComposeWorld.Sample())).State);
        }

        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample()));
    }

    [Fact]
    public async Task The_image_is_tried_before_it_replaces_the_previous_one()
    {
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample()));
        var before = File.ReadAllBytes(_world.Kept);
        _world.PublishCumulative(2, ComposeWorld.Third, 5100002, "12/8/2026");
        var composition = Tried(CompositionTrial.Required);

        // L'installation s'arrête sur une erreur : l'image d'avant reste.
        _world.Trials.States = [TrialSamples.Over with { Guest = TrialSamples.Over.Guest! with { PostSetupDone = false } }];
        byte[]? during = null;
        _world.Trials.OnCreate = m => during = File.ReadAllBytes(_world.Kept);
        var outcome = await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true });
        Assert.Equal((CompositionOutcomeState.Failed, "compose:trial"), (outcome.State, outcome.Result?.FailedStepId));
        Assert.Contains("L'essai n'est pas bon", outcome.Error, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_world.Kept));
        Assert.Equal(before, during);

        // L'essai seul est refait, et une autre image que celle-ci y serait vue : la construction était finie.
        _world.Trials.States = [TrialSamples.Over];
        _world.Trials.OnCreate = _ => _world.Trials.BuildId = _world.CreateComposer().Store.Find(composition.Name)!.State.Pending!.BuildId;
        _world.Tools.Commands.Clear();
        outcome = await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true });
        AssertBuilt(outcome);
        Assert.Empty(_world.Tools.Commands);
        Assert.Equal(TrialCheckState.Right, outcome.Kept.Trial);

        // Le rapport porte le nom de la composition, pas celui d'un preset que d'autres partagent.
        Assert.Equal([Path.GetFileName(_world.Kept), composition.Name + ".rapport.html", composition.Name + ".rapport.json"], Directory.GetFileSystemEntries(Path.GetDirectoryName(_world.Kept)!).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(8117, Assert.Single(WindowsImageReader.ReadEditions(_world.Kept)).ServicePackBuild);
    }

    /// <summary>
    /// Les vérifications faites avant la première étape ne sont pas la fin de la construction. L'essai obligatoire en demande toujours ; sans
    /// lui, elles n'apparaissent que sur un disque trop plein.
    /// </summary>
    [Fact]
    public async Task The_checks_made_before_the_first_step_are_not_the_end_of_the_build()
    {
        var composition = Tried(CompositionTrial.Required);
        _world.Trials.OnCreate = _ => _world.Trials.BuildId = _world.CreateComposer().Store.Find(composition.Name)!.State.Pending!.BuildId;
        var steps = new List<CompositionProgress>();
        AssertBuilt(await _world.BuildAsync(composition, new ComposeOptions { Progress = new Recorder(steps) }));

        var share = steps.SkipWhile(s => s.Title != "Vérifications").ToList();
        Assert.True(share.Count > 0 && share[0].Percent < 10 && share[0].Detail is null, $"{share.FirstOrDefault()}");
        Assert.True(share.Select(s => Math.Floor(s.Percent)).Distinct().Count() > 10, string.Join(" ; ", share));
    }

    /// <summary>« À regarder » n'est pas un échec : même avec un essai obligatoire, l'image est publiée et le verdict gardé.</summary>
    [Fact]
    public async Task A_trial_to_look_at_does_not_block_the_publication()
    {
        var composition = Tried(CompositionTrial.Required);
        _world.Trials.Free = 1L << 30;
        _world.Trials.OnCreate = _ => _world.Trials.BuildId = _world.CreateComposer().Store.Find(composition.Name)!.State.Pending!.BuildId;

        var outcome = await _world.BuildAsync(composition);
        AssertBuilt(outcome);
        Assert.Equal(TrialCheckState.Review, outcome.Kept.Trial);
        Assert.Contains(outcome.Result!.Warnings, w => w.StartsWith("Essai à regarder : Espace libre", StringComparison.Ordinal));
        Assert.Equal(8037, Assert.Single(WindowsImageReader.ReadEditions(_world.Kept)).ServicePackBuild);
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true })).State);
    }

    /// <summary>Le résultat WIM est un seul fichier : l'image découpée d'un preset n'y laisserait que son premier morceau.</summary>
    [Theory]
    [InlineData(CompositionResult.Wim, false)]
    [InlineData(CompositionResult.Folder, true)]
    public async Task A_wim_result_is_never_split(CompositionResult result, bool split)
    {
        var preset = new Preset { Name = "Clé FAT32" };
        preset.Output.SplitImage = true;
        var file = _world.At("fat32.json");
        PresetSerializer.SaveFile(file, preset);

        var draft = await _world.BuildAsync(ComposeWorld.Sample(c => c with { Result = result, Preset = file }), new ComposeOptions { WhatIf = true });
        Assert.True(draft.State == CompositionOutcomeState.Planned, string.Join('\n', draft.Issues));
        Assert.Equal(split, draft.Plan!.Steps.Exists(s => s.Id.Contains("install.split", StringComparison.Ordinal)));
        Assert.Equal(result == CompositionResult.Wim ? ".wim" : string.Empty, Path.GetExtension(draft.Plan.Contents!.Outputs[0].Path));
    }

    [Fact]
    public async Task A_password_to_type_is_asked_before_the_download()
    {
        var preset = TrialSamples.Preset();
        preset.Unattend.LocalAccounts[0].Password = new SecretValue { Storage = SecretStorage.Prompt, Data = "Compte admin" };
        var file = _world.At("saisie.json");
        PresetSerializer.SaveFile(file, preset);
        var received = new List<int>();
        var asked = new AskedSecret(() => received.Add(_world.Server.Hits("http:/" + _world.MediaAddress)));

        var composition = ComposeWorld.Sample(c => c with { Preset = file });
        var composer = _world.CreateComposer();
        composer.Store.Save(composition);
        AssertBuilt(await composer.BuildAsync(composition, asked));
        Assert.NotEmpty(received);
        Assert.Equal(0, received[0]);
        Assert.Equal(1, _world.Server.Hits("http:/" + _world.MediaAddress));
    }

    private sealed class AskedSecret(Action asked) : ISecretResolver
    {
        public string? Resolve(SecretValue? secret, string purpose)
        {
            if (secret is not { Storage: SecretStorage.Prompt })
            {
                return secret?.Data;
            }

            asked();
            return "Motdepasse-31";
        }
    }

    [Fact]
    public async Task Without_a_virtual_machine_the_request_says_so_before_it_downloads()
    {
        _world.Trials.Status = new TrialHostStatus { State = TrialHostState.NotSupported };
        var outcome = await _world.BuildAsync(Tried(CompositionTrial.Required));
        Assert.Equal((CompositionOutcomeState.Refused, ComposeIssueCodes.CannotTry), (outcome.State, outcome.Issues[^1].Code));
        Assert.Equal(_world.Trials.Status.Problem, outcome.Detail);
        Assert.Equal(0, _world.Server.Hits("http:/" + _world.MediaAddress));

        // La personne peut publier sans essai ; « si possible » le dit et continue.
        outcome = await _world.BuildAsync(Tried(CompositionTrial.WhenPossible));
        AssertBuilt(outcome);
        Assert.Null(outcome.Kept.Trial);
        Assert.Contains(outcome.Look!.Issues, i => i.Code == ComposeIssueCodes.PublishedUntried);
        Assert.Contains(outcome.Result!.Steps.SelectMany(s => s.Report), e => e is { Name: "Essai avant publication", Status: ReportStatus.NotRun });
        AssertBuilt(await _world.BuildAsync(Tried(CompositionTrial.Required), new ComposeOptions { WithoutTrial = true }));
        Assert.Empty(_world.Trials.Calls);
    }

    [Fact]
    public async Task Publication_comes_after_the_check_and_the_trial_and_before_the_replacement()
    {
        var preset = TrialSamples.Preset();
        (preset.Deployment.Fog.Enabled, preset.Deployment.Fog.ServerUrl, preset.Deployment.Fog.Publish.Enabled) = (true, "http://fog.example.test/fog", true);
        (preset.Deployment.Fog.AllowInsecureHttp, preset.Deployment.Fog.InstallClient) = (true, false);
        preset.Deployment.Fog.ApiToken = SecretValue.FromPlain("jeton-9876");
        preset.Deployment.Fog.UserToken = SecretValue.FromPlain("jeton-5432");
        var file = _world.At("poste.json");
        PresetSerializer.SaveFile(file, preset);

        var outcome = await _world.BuildAsync(Tried(CompositionTrial.Required) with { Preset = file }, new ComposeOptions { WhatIf = true });
        Assert.True(outcome.State == CompositionOutcomeState.Planned, string.Join('\n', outcome.Issues));
        var steps = outcome.Plan!.Steps.Select(s => s.Id.Split(':') is [_, var name, ..] ? name : s.Id).ToList();
        var order = new[] { "check", "trial", "fog-publish", "place" }.Select(n => steps.IndexOf(n)).ToList();
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
        Assert.DoesNotContain("jeton-9876", outcome.Masker.Apply(Core.Execution.PlanTextRenderer.Render(outcome.Plan)), StringComparison.Ordinal);
    }

    /// <summary>WDS en panne une nuit : l'image d'avant reste partout, et la nuit suivante refait la publication seule.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failed_publication_is_done_again_before_the_image_is_called_up_to_date(bool updated)
    {
        var composition = Published();
        AssertBuilt(await _world.BuildAsync(composition));
        Assert.Equal(["Import-NtlikeBootImage.ps1", "Import-NtlikeInstallImage.ps1"], Imports());
        var before = File.ReadAllBytes(_world.Kept);
        if (updated)
        {
            _world.PublishCumulative(2, ComposeWorld.Third, 5100002, "12/8/2026");
        }

        _world.Tools.Commands.Clear();
        _world.Tools.Fails = c => c.Contains("Import-NtlikeInstallImage", StringComparison.Ordinal) ? 1 : null;
        var outcome = await _world.BuildAsync(composition, new ComposeOptions { IfNewer = updated });
        Assert.Equal((CompositionOutcomeState.Failed, "compose:place"), (outcome.State, outcome.Result!.Steps.Last(s => s.Outcome == Core.Execution.StepOutcome.Failed).StepId));
        Assert.Contains("Publication en échec : WDS", outcome.Error, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_world.Kept));
        Assert.Equal((outcome.Error, ComposeWorld.Second), (outcome.Kept.Error, outcome.Kept.Version));

        // Les autres destinations ont reçu l'image ; seule celle qui manque est refaite.
        Assert.Equal(["Import-NtlikeBootImage.ps1", "Import-NtlikeInstallImage.ps1"], Imports());
        var look = await _world.CreateComposer().LookAsync(composition);
        Assert.True(look is { IsNeeded: true, Resumes: true }, string.Join('\n', look.Reasons));
        Assert.Contains("Publication à refaire.", look.Reasons);
        _world.Tools.Commands.Clear();
        _world.Tools.Fails = null;
        outcome = await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true });
        AssertBuilt(outcome);
        Assert.Single(_world.Tools.Commands);
        Assert.Equal(["Import-NtlikeInstallImage.ps1"], Imports());
        Assert.Equal(updated ? 8117 : 8037, Assert.Single(WindowsImageReader.ReadEditions(_world.Kept)).ServicePackBuild);
        Assert.Equal((null, null), (outcome.Kept.Pending, outcome.Kept.Error));
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true })).State);
    }

    /// <summary>L'espace de travail a servi à une autre image depuis : ses fichiers ne sont pas publiés sous le nom de celle-ci.</summary>
    [Fact]
    public async Task A_publication_never_sends_the_image_of_another_composition()
    {
        var composition = Published();
        _world.Tools.Fails = c => c.Contains("Import-NtlikeInstallImage", StringComparison.Ordinal) ? 1 : null;
        Assert.Equal(CompositionOutcomeState.Failed, (await _world.BuildAsync(composition)).State);
        _world.Tools.Fails = null;
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample(c => c with { Name = "Autre", Editions = ["Core"] })));

        string? sent = null;
        _world.Tools.Before = c =>
        {
            if (c.Contains("Import-NtlikeInstallImage", StringComparison.Ordinal))
            {
                sent = Assert.Single(WindowsImageReader.ReadEditions(Path.Combine(_world.Workspace, "Media"))).EditionId;
            }
        };
        AssertBuilt(await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true }));
        Assert.Equal("Professional", sent);
        Assert.Equal("Professional", Assert.Single(WindowsImageReader.ReadEditions(_world.Kept)).EditionId);
    }

    /// <summary>Preset qui importe l'image dans un serveur WDS.</summary>
    private Composition Published(Action<Preset>? change = null)
    {
        var preset = TrialSamples.Preset();
        (preset.Deployment.Wds.Enabled, preset.Deployment.Wds.Server, preset.Deployment.Wds.UseRemoting, preset.Deployment.Wds.RunImport, preset.Deployment.Wds.ImportBootImage) = (true, "srv-wds", true, true, true);
        change?.Invoke(preset);
        var file = _world.At("wds.json");
        PresetSerializer.SaveFile(file, preset);
        return ComposeWorld.Sample(c => c with { Preset = file });
    }

    /// <summary>Scripts WDS lancés.</summary>
    private IReadOnlyList<string> Imports() => 
    [
        .. new[] { "Import-NtlikeBootImage.ps1", "Import-NtlikeInstallImage.ps1" }.Where(s => _world.Tools.Commands.Exists(c => c.Contains(s, StringComparison.Ordinal))),
    ];

    /// <summary>
    /// Une reconstruction que rien ne demandait, coupée ou en échec, ne reste pas en travers : « à jour » abandonne ce qui est à cette composition,
    /// et les autres construisent la même nuit.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_up_to_date_image_leaves_no_stopped_build_of_its_own(bool cut)
    {
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample()));
        var before = File.ReadAllBytes(_world.Kept);
        _world.Tools.Fails = c => c.Contains("création de l'ISO", StringComparison.Ordinal) ? 5 : null;
        Assert.Equal(CompositionOutcomeState.Failed, (await _world.BuildAsync(ComposeWorld.Sample())).State);
        _world.Tools.Fails = null;
        var journals = new Core.Execution.BuildJournals(Core.Execution.LocalPathFileSystem.ForThisComputer());
        if (cut)
        {
            var journal = journals.List(_world.Workspace)[0];
            (journal.State, journal.ProcessId, journal.ProcessStarted) = (Core.Execution.BuildState.Running, int.MaxValue, DateTimeOffset.UnixEpoch);
            journals.Save(journal);
        }

        Assert.True(Directory.Exists(_world.Kept + ".nouveau"));
        var outcome = await _world.BuildAsync(ComposeWorld.Sample(), new ComposeOptions { IfNewer = true });
        Assert.Equal(CompositionOutcomeState.NothingToDo, outcome.State);
        Assert.Equal((null, null), (outcome.Kept.Pending, outcome.Kept.Error));
        Assert.Equal(Core.Execution.BuildState.Abandoned, journals.List(_world.Workspace)[0].State);
        Assert.False(Directory.Exists(_world.Kept + ".nouveau"));
        Assert.Empty(await _world.Tools.GetMountedImagesAsync());
        Assert.Equal(before, File.ReadAllBytes(_world.Kept));
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample(c => c with { Name = "Autre", Editions = ["Core"] }), new ComposeOptions { IfNewer = true }));
    }

    [Fact]
    public async Task Another_build_of_the_workspace_is_never_lost_silently()
    {
        var other = ComposeWorld.Sample(c => c with { Name = "Autre", Editions = ["Core"] });
        _world.Tools.Fails = c => c.Contains("création de l'ISO", StringComparison.Ordinal) ? 5 : null;
        var failed = await _world.BuildAsync(other);
        Assert.Equal(CompositionOutcomeState.Failed, failed.State);
        _world.Tools.Fails = null;

        // Coupée par une panne, l'autre construction est à reprendre ou à abandonner par la personne.
        var journals = new Core.Execution.BuildJournals(Core.Execution.LocalPathFileSystem.ForThisComputer());
        var journal = Assert.Single(journals.List(_world.Workspace));
        Assert.Equal(other.Name, journal.Composition);
        var (state, process) = (journal.State, journal.ProcessId);
        (journal.State, journal.ProcessId, journal.ProcessStarted) = (Core.Execution.BuildState.Running, int.MaxValue, DateTimeOffset.UnixEpoch);
        journals.Save(journal);
        var outcome = await _world.BuildAsync(ComposeWorld.Sample());
        Assert.Equal((CompositionOutcomeState.Refused, "NTL-EXEC-009"), (outcome.State, outcome.Issues[^1].Code));
        (journal.State, journal.ProcessId) = (state, process);
        journals.Save(journal);

        // Arrêtée proprement, elle est refaite ensuite depuis ce qui reste vrai de l'espace de travail.
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample()));
        AssertBuilt(await _world.BuildAsync(other));
        Assert.Equal("Core", Assert.Single(WindowsImageReader.ReadEditions(_world.Output("Autre.iso"))).EditionId);
        Assert.Equal("Professional", Assert.Single(WindowsImageReader.ReadEditions(_world.Kept)).EditionId);
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("iso")]
    public async Task An_image_of_the_disk_is_updated_the_same_way(string kind)
    {
        var folder = FakeWindowsTools.Media(_world.At("support"), ComposeWorld.First, "Core", "Professional");
        var source = folder;
        if (kind == "iso")
        {
            source = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Aggregate(new TestIso("CCCOMA") { IsJoliet = true }, (iso, f) => iso.File(Path.GetRelativePath(folder, f).Replace('\\', '/'), File.ReadAllBytes(f))).Save(_world.At("windows.iso"));
        }

        var composition = ComposeWorld.Sample(c => c with { Name = "Du disque", Source = source, Version = null, Editions = ["2"] });
        AssertBuilt(await _world.BuildAsync(composition));
        var edition = Assert.Single(WindowsImageReader.ReadEditions(_world.Output("Du disque.iso")));
        Assert.Equal(("Professional", 8037), (edition.EditionId, edition.ServicePackBuild!.Value));
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true })).State);

        // Le fichier de ce support ne dit que 26100 : l'image n'est pas prise pour une 24H2, dont rien ne paraît plus.
        _world.PublishCumulative(2, ComposeWorld.Third, 5100002, "12/8/2026");
        Assert.Equal(["Mise à jour publiée : KB5100002 (mise à jour cumulative)."], (await _world.CreateComposer().LookAsync(composition, refresh: true)).Reasons);
    }

    /// <summary>L'emplacement changé, « à jour » laisserait le nouveau dossier vide jusqu'à la prochaine publication de Microsoft.</summary>
    [Fact]
    public async Task A_new_place_is_filled_without_waiting_for_an_update()
    {
        AssertBuilt(await _world.BuildAsync(ComposeWorld.Sample()));
        var moved = ComposeWorld.Sample(c => c with { Output = _world.At("partage") + Path.DirectorySeparatorChar });
        var look = await _world.CreateComposer().LookAsync(moved);
        Assert.StartsWith("Nouvel emplacement : ", Assert.Single(look.Reasons), StringComparison.Ordinal);

        AssertBuilt(await _world.BuildAsync(moved, new ComposeOptions { IfNewer = true }));
        Assert.True(File.Exists(Path.Combine(_world.At("partage"), Path.GetFileName(_world.Kept))));
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(moved, new ComposeOptions { IfNewer = true })).State);
    }

    /// <summary>L'image gardée est à sa place même si le plan lui a donné une autre extension : sinon elle serait refaite chaque nuit.</summary>
    [Theory]
    [InlineData(CompositionResult.Wim, PresetSystem.Windows, null, "Parc.esd", true)]
    [InlineData(CompositionResult.Wim, PresetSystem.Windows, null, "Parc.swm", true)]
    [InlineData(CompositionResult.Wim, PresetSystem.Windows, null, "Parc2.wim", false)]
    [InlineData(CompositionResult.Folder, PresetSystem.Windows, null, "Parc", true)]
    [InlineData(CompositionResult.Iso, PresetSystem.Windows, null, "Parc.wim", false)]
    [InlineData(CompositionResult.Iso, PresetSystem.Linux, null, "Parc.qcow2", true)]
    [InlineData(CompositionResult.Iso, PresetSystem.Linux, null, "Parc-contenu", true)]
    [InlineData(CompositionResult.Iso, PresetSystem.Linux, "Parc.iso", "Parc.tar.gz", true)]
    [InlineData(CompositionResult.Iso, PresetSystem.Linux, "ailleurs/", "Parc.iso", false)]
    public void The_kept_image_is_at_its_place_whatever_its_extension(CompositionResult result, PresetSystem system, string? output, string kept, bool expected)
    {
        var composition = new Composition { Name = "Parc", Result = result, System = system, Output = output };
        Assert.Equal(expected, CompositionPlanner.IsAt(composition, @"C:\NTLike", @"C:\NTLike\Output\" + kept));
    }

    /// <summary>Deux compositions au même emplacement : aucune ne se dit à jour avec l'image de l'autre, et chacune le signale.</summary>
    [Fact]
    public async Task Two_compositions_at_the_same_place_are_never_up_to_date_with_the_image_of_the_other()
    {
        var a = ComposeWorld.Sample(c => c with { Name = "A", Output = "{output}/parc.iso" });
        var b = ComposeWorld.Sample(c => c with { Name = "B", Editions = ["Core"], Output = "{output}/parc.iso" });
        AssertBuilt(await _world.BuildAsync(a));

        // Le même fichier, seulement recopié : ses éditions sont celles demandées, rien n'est refait.
        File.SetLastWriteTimeUtc(_world.Output("parc.iso"), File.GetLastWriteTimeUtc(_world.Output("parc.iso")).AddHours(-1));
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(a, new ComposeOptions { IfNewer = true })).State);
        Assert.DoesNotContain((await _world.CreateComposer().LookAsync(a)).Issues, i => i.Code == ComposeIssueCodes.SharedOutput);

        AssertBuilt(await _world.BuildAsync(b));
        Assert.Equal("Core", Assert.Single(WindowsImageReader.ReadEditions(_world.Output("parc.iso"))).EditionId);

        // Taille et date à la seconde disent si un fichier est celui de NTLike : ces deux images, de même taille, sont faites dans la même seconde.
        File.SetLastWriteTimeUtc(_world.Output("parc.iso"), File.GetLastWriteTimeUtc(_world.Output("parc.iso")).AddHours(1));
        var look = await _world.CreateComposer().LookAsync(a);
        Assert.Equal(["L'image gardée a été modifiée."], look.Reasons);
        var shared = Assert.Single(look.Issues, i => i.Code == ComposeIssueCodes.SharedOutput);
        Assert.Equal((IssueSeverity.Warning, true, true), (shared.Severity, shared.Message.Contains("« B »", StringComparison.Ordinal), shared.Message.Length <= 120));
        AssertBuilt(await _world.BuildAsync(a, new ComposeOptions { IfNewer = true }));
        Assert.Equal("Professional", Assert.Single(WindowsImageReader.ReadEditions(_world.Output("parc.iso"))).EditionId);
    }

    /// <summary>Le fichier .wim gardé sur le disque n'est jamais écrit : il garde ses éditions, et la nuit suivante ne refait rien.</summary>
    [Fact]
    public async Task A_wim_of_the_disk_is_never_written()
    {
        var source = FakeWindowsTools.Install(ComposeWorld.First, "fr-FR", "Core", "Professional").Save(_world.At("gardee/install.wim"));
        var before = File.ReadAllBytes(source);
        var composition = ComposeWorld.Sample(c => c with { Name = "Du fichier", Source = source, Version = null, Editions = ["Professional"], Result = CompositionResult.Wim });

        AssertBuilt(await _world.BuildAsync(composition));
        Assert.Equal(before, File.ReadAllBytes(source));
        var edition = Assert.Single(WindowsImageReader.ReadEditions(_world.Output("Du fichier.wim")));
        Assert.Equal(("Professional", 8037), (edition.EditionId, edition.ServicePackBuild!.Value));
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true })).State);

        // Du nom de l'image de départ, le résultat n'est plus refusé : la copie de travail n'est plus dans Output.
        var named = await _world.BuildAsync(composition with { Name = "install" }, new ComposeOptions { WhatIf = true });
        Assert.True(named.State == CompositionOutcomeState.Planned, string.Join('\n', named.Issues));
        Assert.DoesNotContain(named.Issues, i => i.Code == ComposeIssueCodes.InvalidOutput && i.Severity == IssueSeverity.Error);
    }

    /// <summary>
    /// La copie de travail d'un fichier .wim pèse autant que l'image : elle sert à la reprise, puis disparaît, sauf si un script d'import WDS à
    /// lancer plus tard la nomme.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_working_copy_leaves_the_disk_once_the_image_is_in_place(bool scripted)
    {
        var source = FakeWindowsTools.Install(ComposeWorld.First, "fr-FR", "Core", "Professional").Save(_world.At("gardee/install.wim"));
        var composition = ComposeWorld.Sample(c => c with { Name = "Du fichier", Source = source, Version = null, Editions = ["Professional"], Result = CompositionResult.Wim });
        if (scripted)
        {
            composition = composition with { Preset = Published(p => (p.Deployment.Wds.RunImport, p.Deployment.Wds.ImportBootImage) = (false, false)).Preset };
        }

        var copy = Path.Combine(_world.Workspace, "Temp", "composition", "install.wim");

        // Arrêtée après la mise à jour cumulative, la construction garde sa copie.
        _world.Tools.Fails = c => c.Contains("/Export-Image", StringComparison.Ordinal) ? 5 : null;
        Assert.Equal(CompositionOutcomeState.Failed, (await _world.BuildAsync(composition)).State);
        Assert.True(File.Exists(copy));

        _world.Tools.Fails = null;
        AssertBuilt(await _world.BuildAsync(composition));
        Assert.Equal((scripted, scripted), (File.Exists(copy), Directory.Exists(Path.GetDirectoryName(copy))));
        Assert.Equal(scripted, File.Exists(_world.Output("WDS/Import-NtlikeInstallImage.ps1")) && File.ReadAllText(_world.Output("WDS/Import-NtlikeInstallImage.ps1")).Contains(@"\Temp\composition\install.wim'", StringComparison.Ordinal));
        Assert.Equal(8037, Assert.Single(WindowsImageReader.ReadEditions(_world.Output("Du fichier.wim"))).ServicePackBuild);
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true })).State);
    }

    /// <summary>Sans langue demandée, une image du disque garde les siennes : le français n'est celle par défaut que d'un téléchargement.</summary>
    [Fact]
    public async Task An_image_of_the_disk_keeps_its_language_unless_one_is_asked()
    {
        var folder = _world.At("english");
        FakeWindowsTools.Install(ComposeWorld.First, "en-US", "Professional").Save(Path.Combine(folder, "sources", "install.wim"));
        FakeWindowsTools.Boot(ComposeWorld.First, "en-US").Save(Path.Combine(folder, "sources", "boot.wim"));
        File.WriteAllText(Path.Combine(folder, "setup.exe"), "setup");
        var composition = new Composition { Source = folder };
        composition = composition with { Name = composition.SuggestName(Composer.SourceLanguage(composition)) };
        Assert.Equal((null, "Windows 11 en-US", "fr-FR"), (composition.Language, composition.Name, new Composition().Language));

        var look = await _world.CreateComposer().LookAsync(composition);
        Assert.DoesNotContain(look.Items, i => i.Kind == CompositionItemKind.Language);
        var draft = await _world.BuildAsync(composition, new ComposeOptions { WhatIf = true });
        Assert.True(draft.State == CompositionOutcomeState.Planned, string.Join('\n', draft.Issues));
        Assert.DoesNotContain(draft.Plan!.Steps, s => s.Id.Contains("language", StringComparison.OrdinalIgnoreCase));

        look = await _world.CreateComposer().LookAsync(composition with { Languages = ["fr-FR"] });
        Assert.Single(look.Items, i => i.Kind == CompositionItemKind.Language);
        draft = await _world.BuildAsync(composition with { Languages = ["fr-FR"] }, new ComposeOptions { WhatIf = true });
        Assert.Contains(draft.Plan!.Steps, s => s.Id.Contains("language", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task As_published_and_a_chosen_build_are_kept()
    {
        _world.PublishCumulative(2, ComposeWorld.Third, 5100002, "12/8/2026");
        var composition = ComposeWorld.Sample(c => c with { Updates = CompositionUpdates.Build, Build = ComposeWorld.Second });
        AssertBuilt(await _world.BuildAsync(composition));
        Assert.Equal(8037, Assert.Single(WindowsImageReader.ReadEditions(_world.Output(composition.Name + ".iso"))).ServicePackBuild);
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true })).State);

        composition = ComposeWorld.Sample(c => c with { Updates = CompositionUpdates.AsPublished });
        AssertBuilt(await _world.BuildAsync(composition));
        Assert.Equal(8000, Assert.Single(WindowsImageReader.ReadEditions(_world.Output(composition.Name + ".iso"))).ServicePackBuild);
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true })).State);
        _world.PublishMedia(ComposeWorld.Second);
        Assert.Equal(["Nouvelle image de départ"], (await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true })).Look!.Reasons.Select(r => r.Split(" : ")[0]));
    }

    /// <summary>Le build que le preset fige n'est pas écarté sans un mot : il vaut si la composition n'en choisit pas, sinon elle le dit.</summary>
    [Fact]
    public async Task The_build_frozen_in_the_preset_is_kept_or_named()
    {
        _world.PublishCumulative(2, ComposeWorld.Third, 5100002, "12/8/2026");
        var preset = new Preset { Name = "Parc figé" };
        preset.Updates.Online.Build = ComposeWorld.Second;
        var file = _world.At("fige.json");
        PresetSerializer.SaveFile(file, preset);

        var composition = ComposeWorld.Sample(c => c with { Name = "Parc", Preset = file });
        var outcome = await _world.BuildAsync(composition);
        AssertBuilt(outcome);
        Assert.Equal(8037, Assert.Single(WindowsImageReader.ReadEditions(_world.Output("Parc.iso"))).ServicePackBuild);
        var kept = Assert.Single(outcome.Look!.Issues, i => i.Code == ComposeIssueCodes.PresetBuild);
        Assert.Equal((IssueSeverity.Info, true), (kept.Severity, kept.Message.Contains(ComposeWorld.Second, StringComparison.Ordinal)));
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true })).State);

        // Les deux choisissent : la composition garde le sien, et une ligne nomme les deux builds.
        var chosen = composition with { Name = "Parc suivi", Updates = CompositionUpdates.Build, Build = ComposeWorld.Third };
        outcome = await _world.BuildAsync(chosen);
        AssertBuilt(outcome);
        Assert.Equal(8117, Assert.Single(WindowsImageReader.ReadEditions(_world.Output("Parc suivi.iso"))).ServicePackBuild);
        var named = Assert.Single(outcome.Look!.Issues, i => i.Code == ComposeIssueCodes.PresetBuild);
        Assert.Equal(IssueSeverity.Warning, named.Severity);
        Assert.True(named.Message.Contains(ComposeWorld.Second, StringComparison.Ordinal) && named.Message.Contains(ComposeWorld.Third, StringComparison.Ordinal) && named.Message.Length <= 120, named.Message);

        // Le même build des deux côtés, ou un preset sans build : rien à dire.
        var same = await _world.CreateComposer().LookAsync(composition with { Updates = CompositionUpdates.Build, Build = ComposeWorld.Second });
        Assert.DoesNotContain(same.Issues, i => i.Code == ComposeIssueCodes.PresetBuild);
    }

    /// <summary>Un parc tenu à un build : un support refait plus loin par Microsoft n'est pas une nouveauté, et n'est pas pris pour commencer.</summary>
    [Theory]
    [InlineData(ComposeWorld.Second)]
    [InlineData("KB5100001")]
    public async Task A_chosen_build_is_never_passed_because_the_media_was_published_again(string build)
    {
        var composition = ComposeWorld.Sample(c => c with { Name = "Parc", Updates = CompositionUpdates.Build, Build = build });
        AssertBuilt(await _world.BuildAsync(composition));
        Assert.Equal(8037, Assert.Single(WindowsImageReader.ReadEditions(_world.Output("Parc.iso"))).ServicePackBuild);
        var before = File.ReadAllBytes(_world.Output("Parc.iso"));

        _world.PublishMedia(ComposeWorld.Third);
        var outcome = await _world.BuildAsync(composition, new ComposeOptions { IfNewer = true });
        Assert.True(outcome.State == CompositionOutcomeState.NothingToDo, string.Join('\n', outcome.Look?.Reasons ?? []));
        Assert.Equal(before, File.ReadAllBytes(_world.Output("Parc.iso")));

        // Une première construction part du support le plus récent qui ne dépasse pas le build choisi, tant que le catalogue le propose.
        _world.PublishMedia(ComposeWorld.First, alone: false);
        var first = ComposeWorld.Sample(c => c with { Name = "Parc neuf", Updates = CompositionUpdates.Build, Build = ComposeWorld.Second });
        outcome = await _world.BuildAsync(first);
        AssertBuilt(outcome);
        Assert.Equal(8037, Assert.Single(WindowsImageReader.ReadEditions(_world.Output("Parc neuf.iso"))).ServicePackBuild);
        Assert.DoesNotContain(outcome.Issues, i => i.Code == UpdateIssueCodes.OnlineBuildPassed);
    }

    private Composition Tried(CompositionTrial trial)
    {
        var file = _world.At("essai.json");
        PresetSerializer.SaveFile(file, TrialSamples.Preset());
        return ComposeWorld.Sample(c => c with { Trial = trial, Preset = file });
    }

    private void AssertBuilt(CompositionOutcome outcome) =>
        Assert.True(outcome.State == CompositionOutcomeState.Built, $"{outcome.Error}\n{outcome.Detail}\n{string.Join('\n', _world.Tools.Commands.TakeLast(6))}");

    private sealed class Recorder(List<CompositionProgress> steps, Action<CompositionProgress>? report = null) : IProgress<CompositionProgress>
    {
        public void Report(CompositionProgress value)
        {
            report?.Invoke(value);
            lock (steps)
            {
                steps.Add(value);
            }
        }
    }
}
