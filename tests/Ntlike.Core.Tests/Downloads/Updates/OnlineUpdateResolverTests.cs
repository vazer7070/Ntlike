using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Downloads.Updates;

public sealed class OnlineUpdateResolverTests : IDisposable
{
    private const string Lcu = "windows11.0-kb5072033-x64_1111111111111111111111111111111111111111.msu";
    private const string Checkpoint = "windows11.0-kb5043080-x64_2222222222222222222222222222222222222222.msu";
    private const string Net = "windows11.0-kb5072000-x64-ndp481_3333333333333333333333333333333333333333.msu";

    private readonly DownloadSandbox _sandbox = new();
    private readonly CatalogSite _site = new();
    private readonly ManualTime _time = new();

    public OnlineUpdateResolverTests()
    {
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(1), "2025-12 Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB5072033) (26200.7462)", "12/9/2025")
        {
            Files = [(Lcu, DownloadSandbox.RandomBytes(5000, 1)), (Checkpoint, DownloadSandbox.RandomBytes(3000, 2)), ("lisez-moi.txt", [1])],
        });
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(2), "2025-12 Cumulative Update for .NET Framework 3.5 and 4.8.1 for Windows 11, version 25H2 for x64 (KB5072000)", "12/9/2025")
        {
            Files = [(Net, DownloadSandbox.RandomBytes(2000, 3)), (Net.Replace("x64", "arm64", StringComparison.Ordinal), DownloadSandbox.RandomBytes(2000, 4))], Sha256 = false,
        });
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(3), "2025-12 Setup Dynamic Update for Windows 11 Version 25H2 for x64-based Systems (KB5072003)", "12/9/2025")
        {
            Products = "Windows 11 and later Dynamic Update", Files = [("windows11.0-kb5072003-x64_x.cab", DownloadSandbox.RandomBytes(100, 5))],
        });
    }

    private string Folder => Path.Combine(_sandbox.Folder, "Updates", "Windows11-25H2-x64");

    private IEnumerable<string> Downloads => _site.Requests.Where(r => r.Contains("msdownload", StringComparison.Ordinal)).Select(r => r[(r.LastIndexOf('/') + 1)..]);

    public void Dispose()
    {
        _site.Dispose();
        _sandbox.Dispose();
    }

    [Fact]
    public void Pending_updates_can_be_listed_at_the_drive_root()
    {
        var inputs = new OnlinePlanInputs(new InMemoryPlanInputs(), [@"D:\" + Lcu, @"D:\Autre\" + Net, @"E:\" + Net]);

        Assert.Equal([@"D:\" + Lcu], inputs.EnumerateFiles("d:/", "*.msu", recurse: false));
    }

    [Fact]
    public async Task Disabled_DoesNothing()
    {
        var preset = CreatePreset();
        preset.Updates.Online.Enabled = false;
        var result = await ResolveAsync(preset, OnlineUpdateMode.Download);
        Assert.Same(preset, result.Preset);
        Assert.Empty(result.Issues);
        Assert.Empty(_site.Requests);
    }

    [Fact]
    public async Task Download_CompletesACopy()
    {
        var preset = CreatePreset();
        preset.Updates.Packages.Add(new UpdatePackage { Path = @"D:\MAJ\autre.cab" });
        var result = await ResolveAsync(preset, OnlineUpdateMode.Download);

        Assert.Single(preset.Updates.Packages);
        Assert.NotSame(preset, result.Preset);
        var packages = result.Preset.Updates.Packages;
        Assert.Equal(
            [@"D:\MAJ\autre.cab", Path.Combine(Folder, "KB5072033", Lcu), Path.Combine(Folder, "KB5072033", Checkpoint), Path.Combine(Folder, "KB5072000", Net), Path.Combine(Folder, "KB5072003", "windows11.0-kb5072003-x64_x.cab")],
            packages.Select(p => p.Path));
        Assert.Equal([UpdateKind.Auto, UpdateKind.Cumulative, UpdateKind.Checkpoint, UpdateKind.DotNet, UpdateKind.SetupDynamicUpdate], packages.Select(p => p.Kind));
        Assert.All(packages.Skip(1), p => Assert.True(File.Exists(p.Path)));
        Assert.Equal(DownloadSandbox.RandomBytes(5000, 1), File.ReadAllBytes(packages[1].Path));
        Assert.All(result.Updates, u => Assert.True(u.IsPresent));

        // Safe OS n'est pas cherché : WinRE n'est pas traité.
        Assert.Equal(UpdateIssueCodes.OnlineKindSkipped, Assert.Single(result.Issues).Code);
        Assert.DoesNotContain(_site.Requests, r => r.Contains("Safe OS", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SecondBuild_DownloadsNothing()
    {
        await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        var before = _site.Requests.Count;
        var result = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        Assert.Equal(3, result.Updates.Count);
        Assert.Equal(before, _site.Requests.Count);
    }

    [Fact]
    public async Task DamagedFile_IsDownloadedAgain()
    {
        var first = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        var path = first.Updates[0].Paths[0];
        File.WriteAllBytes(path, DownloadSandbox.RandomBytes(5000, 99));
        File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        Assert.Equal(DownloadSandbox.RandomBytes(5000, 1), File.ReadAllBytes(path));
        Assert.Equal(2, Downloads.Count(d => d == Lcu));
        Assert.Equal(1, Downloads.Count(d => d == Checkpoint));
    }

    [Fact]
    public async Task Replaced_content_with_unchanged_size_and_timestamp_is_downloaded_again()
    {
        var first = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        var path = first.Updates.Single(u => u.Kb == 5072033).Paths[0];
        ChangeContentsOnly(path);

        await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);

        Assert.Equal(DownloadSandbox.RandomBytes(5000, 1), File.ReadAllBytes(path));
        Assert.Equal(2, Downloads.Count(name => name == Lcu));
        Assert.Equal(1, Downloads.Count(name => name == Checkpoint));
    }

    [Theory]
    [InlineData(OnlineUpdateMode.Offline)]
    [InlineData(OnlineUpdateMode.Search)]
    public async Task Preview_never_marks_a_cumulative_with_a_damaged_checkpoint_as_present(OnlineUpdateMode mode)
    {
        var first = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        var checkpoint = first.Updates.Single(u => u.Kb == 5072033).Paths[1];
        ChangeContentsOnly(checkpoint);
        File.SetLastWriteTimeUtc(checkpoint, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var requests = _site.Requests.Count;
        var downloads = Downloads.Count();

        var result = await ResolveAsync(CreatePreset(), mode);

        Assert.DoesNotContain(result.Updates, u => u.Kb == 5072033 && u.IsPresent);
        Assert.Contains(result.Updates, u => u.Kb == 5072000 && u.IsPresent);
        Assert.Equal(downloads, Downloads.Count());
        if (mode == OnlineUpdateMode.Offline)
        {
            Assert.Equal(requests, _site.Requests.Count);
        }
    }

    [Theory]
    [InlineData(OnlineUpdateMode.Offline)]
    [InlineData(OnlineUpdateMode.Search)]
    public async Task Preview_DoesNotReadFilesThatWereChecked(OnlineUpdateMode mode)
    {
        var first = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        ChangeContentsOnly(first.Updates.Single(u => u.Kb == 5072033).Paths[0]);
        var progress = new List<string>();

        // Un contenu changé à taille et date égales ne se voit qu'à la construction : l'aperçu ne lit rien.
        var preview = await CreateResolver().ResolveAsync(CreatePreset(), CreateRequest(), mode, new Recorder(p => progress.Add(p.Text)));
        Assert.All(preview.Updates, u => Assert.True(u.IsPresent));
        Assert.DoesNotContain(progress, t => t.StartsWith("Contrôle", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Preview_ReadsACopiedFolderOnce_AndSaysSo()
    {
        var first = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        foreach (var path in first.Updates.SelectMany(u => u.Paths))
        {
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }

        var progress = new List<string>();
        var resolver = CreateResolver();
        for (var i = 0; i < 2; i++)
        {
            var preview = await resolver.ResolveAsync(CreatePreset(), CreateRequest(), OnlineUpdateMode.Offline, new Recorder(p => progress.Add(p.Text)));
            Assert.All(preview.Updates, u => Assert.True(u.IsPresent));
        }

        Assert.Equal(4, progress.Count(t => t.StartsWith("Contrôle de KB", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Resume_ReadsTheFilesAgain_AndNeverGoesOnWithADamagedOne()
    {
        var first = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        var requests = _site.Requests.Count;
        var resumed = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Resume);
        Assert.Equal(first.Updates.SelectMany(u => u.Paths), resumed.Updates.SelectMany(u => u.Paths));
        Assert.DoesNotContain(resumed.Issues, i => i.Severity >= IssueSeverity.Warning);

        ChangeContentsOnly(first.Updates.Single(u => u.Kb == 5072033).Paths[0]);
        resumed = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Resume);
        var error = Assert.Single(resumed.Issues, i => i.Severity == IssueSeverity.Error);
        Assert.Equal(UpdateIssueCodes.OnlineUnavailable, error.Code);
        Assert.Contains("KB5072033", error.Message);
        Assert.DoesNotContain(resumed.Updates, u => u.Kb == 5072033);
        Assert.Equal(requests, _site.Requests.Count);

        File.Delete(first.Updates.Single(u => u.Kb == 5072033).Paths[1]);
        Assert.Contains((await ResolveAsync(CreatePreset(), OnlineUpdateMode.Resume)).Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public async Task Resume_KeepsTheLastFilesThatTheInterruptedBuildUsed()
    {
        await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        OfferNextMonth();
        _site.FilesAreDown = true;
        var build = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        Assert.Contains(build.Updates, u => u.Kb == 5072033);

        var resumed = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Resume);
        Assert.Equal(build.Updates.SelectMany(u => u.Paths), resumed.Updates.SelectMany(u => u.Paths));
        Assert.DoesNotContain(resumed.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Damaged_files_are_never_used_as_a_fallback_when_the_catalog_is_down(bool keepAnswers)
    {
        var first = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        ChangeContentsOnly(first.Updates.Single(u => u.Kb == 5072000).Paths[0]);
        if (!keepAnswers)
        {
            Directory.Delete(_sandbox.At("cache"), recursive: true);
            File.Delete(Path.Combine(Folder, UpdateStore.AnswersName));
        }

        _site.IsDown = true;
        _time.Advance(TimeSpan.FromDays(30));
        var result = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);

        Assert.DoesNotContain(result.Updates, u => u.Kb == 5072000);
        Assert.DoesNotContain(result.Preset.Updates.Packages, p => p.Path.EndsWith(Net, StringComparison.Ordinal));
        Assert.Contains(result.Issues, i => i.Code == UpdateIssueCodes.OnlineUnavailable && i.Severity == IssueSeverity.Error);
        Assert.Contains(result.Updates, u => u.Kb == 5072033 && u.IsPresent);
    }

    private static void ChangeContentsOnly(string path)
    {
        var written = File.GetLastWriteTimeUtc(path);
        var bytes = File.ReadAllBytes(path);
        bytes[0] ^= 1;
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, written);
    }

    private void OfferNextMonth()
    {
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(9), "2026-01 Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB5080000) (26200.8000)", "1/13/2026")
        {
            Files = [("windows11.0-kb5080000-x64_4.msu", DownloadSandbox.RandomBytes(6000, 6)), (Checkpoint, DownloadSandbox.RandomBytes(3000, 2))],
        });
        _time.Advance(TimeSpan.FromDays(30));
    }

    [Fact]
    public async Task NextMonth_DoesNotCopyADamagedCheckpoint()
    {
        var first = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        ChangeContentsOnly(first.Updates.Single(u => u.Kb == 5072033).Paths[1]);
        OfferNextMonth();

        var result = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);

        Assert.Equal(DownloadSandbox.RandomBytes(3000, 2), File.ReadAllBytes(result.Updates.Single(u => u.Kb == 5080000).Paths[1]));
        Assert.Equal(2, Downloads.Count(d => d == Checkpoint));
    }

    [Fact]
    public async Task NoNetwork_UsesTheNewestIntactVersionWhenTheLatestIsDamaged()
    {
        await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        OfferNextMonth();
        var latest = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        ChangeContentsOnly(latest.Updates.Single(u => u.Kb == 5080000).Paths[0]);
        Directory.Delete(_sandbox.At("cache"), recursive: true);
        File.Delete(Path.Combine(Folder, UpdateStore.AnswersName));
        _site.IsDown = true;

        var result = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);

        Assert.Equal(5072033, Assert.Single(result.Updates, u => u.Kind == UpdateKind.Cumulative).Kb);
        Assert.Contains(result.Issues, i => i.Code == UpdateIssueCodes.OnlineLastFilesUsed && i.Severity == IssueSeverity.Warning);
        Assert.DoesNotContain(result.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public async Task NextMonth_ReusesTheCheckpoint()
    {
        await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        OfferNextMonth();
        var result = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        Assert.Equal(5080000, result.Updates[0].Kb);
        Assert.All(result.Updates[0].Paths, p => Assert.Equal("KB5080000", Path.GetFileName(Path.GetDirectoryName(p))));
        Assert.Equal(1, Downloads.Count(d => d == Checkpoint));
        Assert.Equal(DownloadSandbox.RandomBytes(3000, 2), File.ReadAllBytes(result.Updates[0].Paths[1]));
    }

    [Fact]
    public async Task Search_NamesWithoutDownloading_AndThePlanAcceptsTheFiles()
    {
        var request = CreateRequest();
        request.WorkspaceRoot = @"C:\NTLike";
        var result = await CreateResolver().ResolveAsync(CreatePreset(), request, OnlineUpdateMode.Search);
        Assert.Empty(Downloads);
        Assert.Equal(@"C:\NTLike\Updates\Windows11-25H2-x64\KB5072033\" + Lcu, result.Updates[0].Paths[0]);
        Assert.All(result.Updates, u => Assert.False(u.IsPresent));
        var issue = Assert.Single(result.Issues, i => i.Code == UpdateIssueCodes.OnlineToDownload);
        Assert.Equal(IssueSeverity.Info, issue.Severity);
        Assert.StartsWith("À télécharger au lancement : KB5072033", issue.Message, StringComparison.Ordinal);
        Assert.InRange(issue.Message.Length, 1, 120);

        var plan = new PlanBuilder(new DefaultToolLocator(), result.WrapInputs(new InMemoryPlanInputs().AddText(request.SourcePath, "ISO"))).Build(result.Preset, request, SecretResolver.Basic);
        Assert.Empty(plan.Issues.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.ToString()));
        var text = PlanTextRenderer.Render(plan, includeCommands: true);
        Assert.Contains("KB5072033", text);

        // Cumulative et point de contrôle, seuls dans leur dossier : pris sur place, sans copie.
        Assert.DoesNotContain(plan.Issues, i => i.Code == UpdateIssueCodes.CheckpointStaging);
    }

    [Fact]
    public async Task Offline_NeverUsesTheNetwork()
    {
        var before = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Offline);
        Assert.Empty(_site.Requests);
        Assert.Empty(before.Updates);
        Assert.Equal(IssueSeverity.Info, Assert.Single(before.Issues, i => i.Code == UpdateIssueCodes.OnlineToDownload).Severity);
        Assert.Contains("À chercher au lancement : mise à jour cumulative", before.Issues.Single(i => i.Code == UpdateIssueCodes.OnlineToDownload).Message);

        await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        var count = _site.Requests.Count;
        _time.Advance(TimeSpan.FromDays(90));
        var after = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Offline);
        Assert.Equal(count, _site.Requests.Count);
        Assert.All(after.Updates, u => Assert.True(u.IsPresent));
        Assert.Equal(3, after.Updates.Count);
    }

    [Fact]
    public async Task NoNetwork_UsesTheLastAnswerAndItsFiles_WithAWarning()
    {
        await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        _site.IsDown = true;
        _time.Advance(TimeSpan.FromDays(30));
        var result = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        Assert.Equal([5072033, 5072000, 5072003], result.Updates.Select(u => u.Kb));
        var issue = Assert.Single(result.Issues, i => i.Severity >= IssueSeverity.Warning);
        Assert.Equal((IssueSeverity.Warning, UpdateIssueCodes.OnlineLastFilesUsed), (issue.Severity, issue.Code));
        Assert.Equal("Catalogue Microsoft non relu : réponse du 01/12/2026 utilisée.", issue.Message);
        Assert.Contains("injoignable", issue.Detail);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoNetwork_ImageDateDoesNotHideDotNet_AndAbsentCatalogEntryStaysAbsent(bool keepsCache)
    {
        // L'image est récente mais ne fournit aucune preuve pour .NET. Setup est absent du catalogue.
        _site.Updates.RemoveAt(2);
        var request = CreateRequest();
        request.KnownImages[0].Created = new DateTime(2025, 12, 20);
        var online = await CreateResolver().ResolveAsync(CreatePreset(), request, OnlineUpdateMode.Download);
        Assert.Equal([5072033, 5072000], online.Updates.Select(u => u.Kb));

        _site.IsDown = true;
        _time.Advance(TimeSpan.FromHours(7));
        if (!keepsCache)
        {
            // Dossier préparé, copié sur un poste sans réseau.
            Directory.Delete(_sandbox.At("cache"), recursive: true);
        }

        var result = await CreateResolver().ResolveAsync(CreatePreset(), request, OnlineUpdateMode.Download);
        Assert.Equal(online.Updates.SelectMany(u => u.Paths), result.Updates.SelectMany(u => u.Paths));
        Assert.DoesNotContain(result.Issues, i => i.Code == UpdateIssueCodes.OnlineAlreadyThere);
        Assert.Contains(result.Issues, i => i.Code == UpdateIssueCodes.OnlineUnverified && i.Message.Contains("KB5072000", StringComparison.Ordinal));
        Assert.Contains(result.Issues, i => i.Code == UpdateIssueCodes.OnlineNotFound);
        var warning = Assert.Single(result.Issues, i => i.Severity >= IssueSeverity.Warning);
        Assert.Equal((IssueSeverity.Warning, UpdateIssueCodes.OnlineLastFilesUsed), (warning.Severity, warning.Code));

        // L'aperçu dit la même chose, sans avertissement.
        var preview = await CreateResolver().ResolveAsync(CreatePreset(), request, OnlineUpdateMode.Offline);
        Assert.Equal(result.Issues.Where(i => i != warning).Select(i => i.Message), preview.Issues.Select(i => i.Message));
    }

    /// <summary>Dossier préparé en ligne pour une image à jour, puis copié sans le cache sur un poste sans réseau.</summary>
    [Theory]
    [InlineData(6691)]
    [InlineData(6456)]
    public async Task NoNetwork_ServicingStackAlreadyInTheImage_IsNotMissing(int revision)
    {
        _site.Updates.Clear();
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(1), "2025-12 Cumulative Update for Windows 10 Version 22H2 for x64-based Systems (KB5071546) (19045.6691)", "12/9/2025")
        {
            Files = [("windows10.0-kb5071546-x64.msu", DownloadSandbox.RandomBytes(500, 1))],
        });
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(2), "2025-10 Cumulative Update for Windows 10 Version 22H2 for x64-based Systems (KB5066791) (19045.6456)", "10/14/2025"));
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(3), "2023-10 Servicing Stack Update for Windows 10 Version 22H2 for x64-based Systems (KB5031539)", "10/10/2023")
        {
            Files = [("ssu-19041.3562-x64.msu", DownloadSandbox.RandomBytes(500, 2))],
        });
        var request = CreateRequest(revision);
        request.KnownImages[0].Build = 19045;
        var online = await CreateResolver().ResolveAsync(CreatePreset(UpdateKind.Cumulative, UpdateKind.ServicingStack), request, OnlineUpdateMode.Download);
        Assert.Contains(online.Issues, i => i.Code == UpdateIssueCodes.OnlineAlreadyThere && i.Message.Contains("KB5031539", StringComparison.Ordinal));

        _site.IsDown = true;
        Directory.Delete(_sandbox.At("cache"), recursive: true);
        var result = await CreateResolver().ResolveAsync(CreatePreset(UpdateKind.Cumulative, UpdateKind.ServicingStack), request, OnlineUpdateMode.Download);
        Assert.DoesNotContain(result.Issues, i => i.Severity == IssueSeverity.Error);
        Assert.Contains(result.Issues, i => i.Code == UpdateIssueCodes.OnlineAlreadyThere && i.Message.Contains("KB5031539", StringComparison.Ordinal));
        Assert.Equal(online.Updates.Select(u => u.Kb), result.Updates.Select(u => u.Kb));

        // Une image plus ancienne que toute cumulative connue a encore besoin de la pile.
        request.KnownImages[0].ServicePackBuild = 2006;
        var old = await CreateResolver().ResolveAsync(CreatePreset(UpdateKind.Cumulative, UpdateKind.ServicingStack), request, OnlineUpdateMode.Download);
        Assert.Contains(old.Issues, i => i.Code == UpdateIssueCodes.OnlineUnavailable && i.Message.Contains("pile de maintenance", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NoNetwork_NoAnswer_UsesTheLastFiles_WithAWarning()
    {
        await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        Directory.Delete(_sandbox.At("cache"), recursive: true);
        File.Delete(Path.Combine(Folder, UpdateStore.AnswersName));
        _site.IsDown = true;
        var result = await ResolveAsync(CreatePreset(), OnlineUpdateMode.Download);
        Assert.Equal([5072033, 5072000, 5072003], result.Updates.Select(u => u.Kb));
        var issue = Assert.Single(result.Issues, i => i.Severity == IssueSeverity.Warning);
        Assert.Equal(UpdateIssueCodes.OnlineLastFilesUsed, issue.Code);
        Assert.Contains("KB5072033 du 09/12/2025", issue.Message);
        Assert.Contains("injoignable", issue.Detail);
        Assert.DoesNotContain(result.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public async Task NoNetwork_NoFile_IsOneError_ThatSaysHowToGoOn()
    {
        _site.IsDown = true;
        var preset = CreatePreset();
        var result = await ResolveAsync(preset, OnlineUpdateMode.Download);
        Assert.Same(preset, result.Preset);
        var issue = Assert.Single(result.Issues, i => i.Severity == IssueSeverity.Error);
        Assert.Equal(UpdateIssueCodes.OnlineUnavailable, issue.Code);
        Assert.Equal("updates.online.enabled", issue.Path);
        Assert.InRange(issue.Message.Length, 1, 120);
        Assert.Contains("Pour construire sans elles", issue.Detail);
    }

    [Fact]
    public async Task WrongHash_IsRefused()
    {
        _site.WrongContent = [9, 9, 9];
        var result = await ResolveAsync(CreatePreset(UpdateKind.Cumulative), OnlineUpdateMode.Download);
        Assert.Empty(result.Updates);
        Assert.Equal(UpdateIssueCodes.OnlineUnavailable, Assert.Single(result.Issues).Code);
        Assert.False(File.Exists(Path.Combine(Folder, "KB5072033", Lcu)));
    }

    [Fact]
    public async Task Cancellation_IsNotAnError()
    {
        using var cancellation = new CancellationTokenSource();
        _site.OnRequest = r =>
        {
            if (r.Contains(Lcu, StringComparison.Ordinal))
            {
                cancellation.Cancel();
            }
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ResolveAsync(CreatePreset(), OnlineUpdateMode.Download, cancellation.Token));
        Assert.False(File.Exists(Path.Combine(Folder, UpdateStore.ManifestName)));
    }

    [Fact]
    public async Task AlreadyThere_IsSaid()
    {
        var preset = CreatePreset(UpdateKind.Cumulative, UpdateKind.DotNet);
        preset.Updates.Packages.Add(new UpdatePackage { Path = @"D:\MAJ\Windows11.0-KB5072000-x64.msu" });
        var result = await ResolveAsync(preset, OnlineUpdateMode.Download, revision: 7462);
        Assert.Same(preset, result.Preset);
        Assert.Equal(
            ["Déjà dans l'image : KB5072033 (mise à jour cumulative).", "Déjà dans les paquets du preset : KB5072000 (mise à jour .NET Framework)."],
            result.Issues.Select(i => i.Message));
        Assert.All(result.Issues, i => Assert.Equal((IssueSeverity.Info, UpdateIssueCodes.OnlineAlreadyThere), (i.Severity, i.Code)));
        Assert.Empty(Downloads);
    }

    [Fact]
    public async Task NothingInTheCatalog_GivesTheAddress()
    {
        _site.Updates.Clear();
        var result = await ResolveAsync(CreatePreset(UpdateKind.Cumulative, UpdateKind.DotNet), OnlineUpdateMode.Download);
        Assert.Equal([IssueSeverity.Warning, IssueSeverity.Info], result.Issues.Select(i => i.Severity));
        Assert.All(result.Issues, i => Assert.Contains("https://www.catalog.update.microsoft.com/Search.aspx?q=", i.Detail));
    }

    [Fact]
    public async Task UnknownVersion_IsAWarning()
    {
        var request = CreateRequest();
        request.KnownImages.Clear();
        Assert.Equal(UpdateIssueCodes.OnlineUnknownVersion, Assert.Single((await CreateResolver().ResolveAsync(CreatePreset(), request, OnlineUpdateMode.Download)).Issues).Code);
        request.KnownImages.Add(new WimImageInfo { Index = 1, Name = "Insider", Build = 29000, Architecture = ImageArchitecture.Amd64 });
        var issue = Assert.Single((await CreateResolver().ResolveAsync(CreatePreset(), request, OnlineUpdateMode.Download)).Issues);
        Assert.Contains("29000", issue.Message);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Empty(_site.Requests);
    }

    [Fact]
    public async Task SeveralVersions_AreSearchedOneByOne_AndOnlySelectedEditionsCount()
    {
        const string ServerLcu = "windows11.0-kb5072099-x64_9999999999999999999999999999999999999999.msu";
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(9), "2025-12 Cumulative Update for Microsoft server operating system version 24H2 for x64-based Systems (KB5072099) (26100.7462)", "12/9/2025")
        {
            Files = [(ServerLcu, DownloadSandbox.RandomBytes(4000, 9))],
        });
        var request = CreateRequest();
        request.KnownImages.Add(new WimImageInfo { Index = 2, Name = "Serveur", Build = 26100, InstallationType = "Server", Architecture = ImageArchitecture.Amd64 });
        var one = await CreateResolver().ResolveAsync(CreatePreset(UpdateKind.Cumulative), request, OnlineUpdateMode.Search);
        Assert.DoesNotContain(one.Issues, i => i.Code == UpdateIssueCodes.OnlineSeveralVersions);
        Assert.All(one.Preset.Updates.Packages, p => Assert.Empty(p.Editions));

        request.Indexes.Add(2);
        var preset = CreatePreset(UpdateKind.Cumulative);
        preset.BootImage.Enabled = true;
        var two = await CreateResolver().ResolveAsync(preset, request, OnlineUpdateMode.Download);
        var issue = Assert.Single(two.Issues, i => i.Code == UpdateIssueCodes.OnlineSeveralVersions);
        Assert.Equal(IssueSeverity.Info, issue.Severity);
        Assert.Contains("Windows Server 2025 x64 (index 2)", issue.Detail);
        Assert.Contains("Windows 11 25H2 x64 (index 1)", issue.Detail);
        Assert.Contains("boot.wim et programme d'installation : Windows 11 25H2", issue.Detail);
        Assert.Equal([5072033, 5072099], two.Updates.Select(u => u.Kb));

        // Chaque édition a les siennes ; boot.wim n'a que celle de la version la plus récente.
        var client = Assert.Single(two.Preset.Updates.Packages, p => p.Path.EndsWith(Lcu, StringComparison.Ordinal));
        var server = Assert.Single(two.Preset.Updates.Packages, p => p.Path.EndsWith(ServerLcu, StringComparison.Ordinal));
        Assert.Equal(["1"], client.Editions);
        Assert.Equal(["2"], server.Editions);
        Assert.True(client.Targets.HasFlag(ImageTargets.Boot));
        Assert.Equal(ImageTargets.None, server.Targets & ImageTargets.Boot);
    }

    [Fact]
    public async Task AMessageOfOneVersionAmongSeveral_NamesItsEditions()
    {
        var request = CreateRequest();
        request.Indexes = [];
        request.KnownImages.Add(new WimImageInfo { Index = 2, Name = "Pro", Build = 26200, Architecture = ImageArchitecture.Amd64 });
        request.KnownImages.Add(new WimImageInfo { Index = 3, Name = "Serveur", Build = 26100, InstallationType = "Server", Architecture = ImageArchitecture.Amd64 });
        var result = await CreateResolver().ResolveAsync(CreatePreset(UpdateKind.Cumulative), request, OnlineUpdateMode.Search);
        Assert.Contains(result.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.StartsWith("Index 3 : ", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("Index 1", StringComparison.Ordinal));
        Assert.Equal(["1", "2"], Assert.Single(result.Preset.Updates.Packages, p => p.Kind == UpdateKind.Cumulative).Editions);
    }

    [Theory]
    [InlineData(19045, "Professional", null, "ESU", 5071000)]
    [InlineData(19044, "EnterpriseS", null, null, 5071001)]
    [InlineData(22631, "Core", null, "plus de mises à jour", null)]
    public async Task AnEndedSupport_IsSaidBeforeTheDownload_AndOnlyIntegrableUpdatesAreProposed(int build, string edition, string? installation, string? expected, int? kb)
    {
        foreach (var (id, number, date) in new[] { (20, 5071000, "10/14/2025"), (21, 5071001, "12/8/2026") })
        {
            _site.Updates.Add(new SiteUpdate(CatalogSite.Id(id), $"Cumulative Update for Windows 10 Version {(build == 19044 ? "21H2" : "22H2")} for x64-based Systems (KB{number}) ({build}.{number - 5065000})", date)
            {
                Files = [($"windows10.0-kb{number}-x64_{new string('a', 40)}.msu", DownloadSandbox.RandomBytes(100, id))],
            });
        }

        var request = CreateRequest();
        request.KnownImages[0] = new WimImageInfo { Index = 1, Name = "W", EditionId = edition, InstallationType = installation ?? "Client", Build = build, ServicePackBuild = 100, Architecture = ImageArchitecture.Amd64 };
        var result = await CreateResolver().ResolveAsync(CreatePreset(UpdateKind.Cumulative), request, OnlineUpdateMode.Search);

        var issue = result.Issues.SingleOrDefault(i => i.Code == UpdateIssueCodes.SupportEnded);
        Assert.Equal(expected is null, issue is null);
        if (expected is not null)
        {
            Assert.Contains(expected, issue!.Message);
            Assert.Equal(IssueSeverity.Warning, issue.Severity);
        }

        Assert.Equal(kb, result.Updates.SingleOrDefault()?.Kb);
    }

    [Theory]
    [InlineData(26200, 26100)]
    [InlineData(26100, 26200)]
    public async Task VersionsServedByTheSameUpdates_ShareOneSearch(int first, int second)
    {
        var request = CreateRequest();
        request.Indexes = [];
        request.KnownImages[0].Build = first;
        request.KnownImages[0].ServicePackBuild = 7462;
        request.KnownImages.Add(new WimImageInfo { Index = 2, Name = "Pro", Build = second, ServicePackBuild = 6584, Architecture = ImageArchitecture.Amd64 });

        // La moins à jour décide : la cumulative manque encore à l'index 2.
        var result = await CreateResolver().ResolveAsync(CreatePreset(UpdateKind.Cumulative), request, OnlineUpdateMode.Search);
        Assert.Equal(5072033, Assert.Single(result.Updates).Kb);
        Assert.DoesNotContain(result.Issues, i => i.Severity >= IssueSeverity.Warning);
        Assert.Contains("Windows11-25H2-x64", result.Updates[0].Paths[0]);
    }

    [Fact]
    public async Task EditionOfUnknownVersionAndArchitecture_ReceivesNothing()
    {
        var request = CreateRequest();
        request.Indexes = [];
        request.KnownImages.Add(new WimImageInfo { Index = 2, Name = "Autre", Build = 99999, Architecture = ImageArchitecture.Arm64 });
        var result = await CreateResolver().ResolveAsync(CreatePreset(UpdateKind.Cumulative), request, OnlineUpdateMode.Search);
        var issue = Assert.Single(result.Issues, i => i.Severity >= IssueSeverity.Warning);
        Assert.Equal(UpdateIssueCodes.OnlineUnknownVersion, issue.Code);
        Assert.Contains("rien n'est cherché pour l'index 2", issue.Message);
        Assert.All(result.Preset.Updates.Packages, p => Assert.Equal(["1"], p.Editions));
    }

    [Fact]
    public async Task EditionOfUnknownVersion_IsAWarning_AndTheOthersAreServed()
    {
        var request = CreateRequest();
        request.Indexes = [];
        request.KnownImages.Add(new WimImageInfo { Index = 2, Name = "Insider", Build = 99999, Architecture = ImageArchitecture.Amd64 });
        var result = await CreateResolver().ResolveAsync(CreatePreset(UpdateKind.Cumulative), request, OnlineUpdateMode.Search);
        Assert.Equal(5072033, Assert.Single(result.Updates).Kb);
        var issue = Assert.Single(result.Issues, i => i.Severity >= IssueSeverity.Warning);
        Assert.Equal((IssueSeverity.Warning, UpdateIssueCodes.OnlineUnknownVersion), (issue.Severity, issue.Code));
        Assert.Contains("index 2", issue.Message);
        Assert.Contains("99999", issue.Detail);
    }

    [Theory]
    [InlineData(ImageArchitecture.Arm64, "1")]
    [InlineData(ImageArchitecture.Unknown)]
    public async Task AnotherArchitecture_IsKeptApart_AndAnUnknownOneFollowsTheOthers(ImageArchitecture other, params string[] editions)
    {
        var request = CreateRequest();
        request.Indexes.Add(2);
        request.KnownImages.Add(new WimImageInfo { Index = 2, Name = "Pro", Build = 26200, Architecture = other });

        var result = await CreateResolver().ResolveAsync(CreatePreset(UpdateKind.Cumulative), request, OnlineUpdateMode.Download);

        Assert.Equal(5072033, Assert.Single(result.Updates).Kb);
        Assert.All(result.Preset.Updates.Packages, p => Assert.Equal(editions, p.Editions));
        Assert.Contains(result.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("ndex 2", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(@"D:\MAJ\windows11.0-kb5072033-arm64.msu")]
    [InlineData(@"D:\MAJ\KB5072033\windows11.0-kb5043080-x64.msu")]
    public async Task WrongArchitectureOrCheckpoint_DoesNotReplaceTheCumulative(string path)
    {
        var preset = CreatePreset(UpdateKind.Cumulative);
        preset.Updates.Packages.Add(new UpdatePackage { Path = path });

        var result = await ResolveAsync(preset, OnlineUpdateMode.Download);

        Assert.Contains(Lcu, Downloads);
        Assert.Equal(5072033, Assert.Single(result.Updates).Kb);
        Assert.DoesNotContain(result.Issues, i => i.Code == UpdateIssueCodes.OnlineAlreadyThere);
        Assert.Single(preset.Updates.Packages);
    }

    /// <summary>Crée des fichiers dans un dossier de l'utilisateur et rend le chemin demandé.</summary>
    private string Local(string package, params string[] files)
    {
        foreach (var file in files)
        {
            var path = _sandbox.At(file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [1]);
        }

        return _sandbox.At(package);
    }

    [Theory]
    [InlineData("MAJ/KB5072033", "MAJ/KB5072033/" + Lcu, "MAJ/KB5072033/" + Checkpoint)]
    [InlineData("MAJ", "MAJ/x64/" + Lcu)]
    [InlineData("MAJ/KB5072033.msu", "MAJ/KB5072033.msu")]
    [InlineData("KB5072033", "KB5072033/cumul-x64.msu")]
    [InlineData("KB5072033/cumul.msu", "KB5072033/cumul.msu")]
    public async Task LocalFolderOrFileWithoutArchitecture_CoversTheCumulative(string package, params string[] files)
    {
        var preset = CreatePreset(UpdateKind.Cumulative);
        preset.Updates.Packages.Add(new UpdatePackage { Path = Local(package, files) });

        var result = await ResolveAsync(preset, OnlineUpdateMode.Download);

        Assert.Empty(result.Updates);
        Assert.Single(result.Preset.Updates.Packages);
        Assert.Empty(Downloads);
        Assert.Contains(result.Issues, i => i.Code == UpdateIssueCodes.OnlineAlreadyThere && i.Message.Contains("KB5072033", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(@"D:\MAJ\KB5072033", true)]
    [InlineData(@"D:\MAJ\KB5072033.msu", true)]
    [InlineData(@"D:\KB5072033\cumul-x64.msu", true)]
    [InlineData(@"D:\MAJ\KB5072033-arm64", false)]
    [InlineData(@"D:\MAJ\KB5072033.exe", true)]
    [InlineData(@"D:\MAJ", false)]
    public async Task UnreadablePackage_IsKnownByItsName(string path, bool covered)
    {
        var preset = CreatePreset(UpdateKind.Cumulative);
        preset.Updates.Packages.Add(new UpdatePackage { Path = path });
        Assert.Equal(covered, (await ResolveAsync(preset, OnlineUpdateMode.Search)).Updates.Count == 0);
    }

    [Theory]
    [InlineData("KB5072033", "KB5072033/" + Checkpoint)]
    [InlineData("KB5072033", "KB5072033/windows11.0-kb5072033-arm64.msu")]
    [InlineData("KB5072033", "KB5072033/a.msu", "KB5072033/b.msu")]
    [InlineData("KB5072033/a.msu", "KB5072033/a.msu", "KB5072033/b.msu")]
    [InlineData("KB5072033", "KB5072033/sous-dossier/" + Lcu)]
    [InlineData("KB5072033", "KB5072033/lisez-moi.txt")]
    [InlineData("KB5072033.exe", "KB5072033.exe")]
    public async Task LocalFolderWithoutTheCumulative_DoesNotReplaceIt(string package, params string[] files)
    {
        var preset = CreatePreset(UpdateKind.Cumulative);
        preset.Updates.Packages.Add(new UpdatePackage { Path = Local(package, files), Recurse = false });
        Assert.Equal(5072033, Assert.Single((await ResolveAsync(preset, OnlineUpdateMode.Search)).Updates).Kb);
    }

    [Fact]
    public async Task LocalFolder_WithoutNetwork_IsEnough()
    {
        // Seule la recherche est en cache : ni fichiers, ni dossier préparé.
        await ResolveAsync(CreatePreset(UpdateKind.Cumulative), OnlineUpdateMode.Search);
        foreach (var file in Directory.GetFiles(_sandbox.At("cache"), "*", SearchOption.AllDirectories).Where(f => File.ReadAllText(f).Contains(Lcu, StringComparison.Ordinal)))
        {
            File.Delete(file);
        }

        _site.IsDown = true;
        _time.Advance(TimeSpan.FromDays(1));
        var preset = CreatePreset(UpdateKind.Cumulative);
        preset.Updates.Packages.Add(new UpdatePackage { Path = Local("KB5072033", "KB5072033/" + Lcu, "KB5072033/" + Checkpoint) });
        var result = await ResolveAsync(preset, OnlineUpdateMode.Download);
        Assert.DoesNotContain(result.Issues, i => i.Severity == IssueSeverity.Error);
        Assert.Contains(result.Issues, i => i.Code == UpdateIssueCodes.OnlineAlreadyThere);
    }

    [Fact]
    public async Task LocalSetupCab_OfAutomaticKind_ReceivesItsKind()
    {
        const string cab = @"D:\MAJ\windows11.0-kb5072003-x64_x.cab";
        var preset = CreatePreset(UpdateKind.SetupDynamicUpdate);
        preset.Updates.Packages.Add(new UpdatePackage { Path = cab });
        var result = await ResolveAsync(preset, OnlineUpdateMode.Search);

        Assert.Empty(result.Updates);
        Assert.Equal((cab, UpdateKind.SetupDynamicUpdate), (Assert.Single(result.Preset.Updates.Packages).Path, result.Preset.Updates.Packages[0].Kind));
        Assert.Equal(UpdateKind.Auto, Assert.Single(preset.Updates.Packages).Kind);

        var plan = new PlanBuilder(new DefaultToolLocator(), new InMemoryPlanInputs().AddText(@"D:\ISO\win11.iso", "ISO").AddText(cab, "CAB"))
            .Build(result.Preset, CreateRequest(), SecretResolver.Basic);
        Assert.Contains(plan.Steps, s => s.Id.Contains("setup-du", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Issues, i => i.Code == UpdateIssueCodes.UnknownKind);
    }

    [Theory]
    [InlineData(@"D:\MAJ\windows11.0-kb5072003-x64.cab", UpdateKind.Other)]
    [InlineData(@"D:\MAJ\KB5072003", UpdateKind.Auto)]
    [InlineData(@"D:\MAJ\windows11.0-kb5072003-arm64.cab", UpdateKind.Auto)]
    public async Task LocalPackage_NotAppliedToTheMedia_DoesNotReplaceTheSetupUpdate(string path, UpdateKind kind)
    {
        var preset = CreatePreset(UpdateKind.SetupDynamicUpdate);
        preset.Updates.Packages.Add(new UpdatePackage { Path = path, Kind = kind });
        var result = await ResolveAsync(preset, OnlineUpdateMode.Search);
        Assert.Equal(5072003, Assert.Single(result.Updates).Kb);
        Assert.Equal(kind, result.Preset.Updates.Packages[0].Kind);
    }

    [Fact]
    public async Task LocalCumulative_CoversOnlyItsOwnDestinations_EvenFromCache()
    {
        var preset = CreatePreset(UpdateKind.Cumulative);
        preset.BootImage = new BootImageOptions { Enabled = true, ServiceWinRE = true };
        preset.Updates.Packages.Add(new UpdatePackage { Path = @"D:\MAJ\" + Lcu, Targets = ImageTargets.Install });

        foreach (var mode in new[] { OnlineUpdateMode.Download, OnlineUpdateMode.Offline })
        {
            var result = await ResolveAsync(preset, mode);
            Assert.Equal(ImageTargets.Install, Assert.Single(preset.Updates.Packages).Targets);
            Assert.Equal([ImageTargets.Install, ImageTargets.Boot | ImageTargets.WinRE, ImageTargets.Boot],
                result.Preset.Updates.Packages.Select(p => p.Targets));
        }

        preset.Updates.Packages.Add(new UpdatePackage { Path = @"D:\MAJ\" + Lcu, Targets = ImageTargets.Boot | ImageTargets.WinRE });
        Assert.Empty((await ResolveAsync(preset, OnlineUpdateMode.Search)).Updates);
    }

    [Fact]
    public async Task AllImages_ReceiveTheirPackages()
    {
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(4), "2025-12 Safe OS Dynamic Update for Windows 11 Version 25H2 for x64-based Systems (KB5072002)", "12/9/2025")
        {
            Files = [("windows11.0-kb5072002-x64_x.cab", DownloadSandbox.RandomBytes(100, 7))],
        });
        var preset = CreatePreset();
        preset.BootImage = new BootImageOptions { Enabled = true, ServiceWinRE = true };
        var packages = (await ResolveAsync(preset, OnlineUpdateMode.Search)).Preset.Updates.Packages.ToDictionary(p => WinPath.GetFileName(p.Path), p => p.Targets);
        Assert.Equal(ImageTargets.Install | ImageTargets.Boot | ImageTargets.WinRE, packages[Lcu]);
        Assert.Equal(ImageTargets.Install | ImageTargets.Boot, packages[Checkpoint]);
        Assert.Equal(ImageTargets.Install, packages[Net]);
        Assert.Equal(ImageTargets.WinRE, packages["windows11.0-kb5072002-x64_x.cab"]);
    }

    [Fact]
    public async Task GroupedDotNet_IsTriedFileByFile()
    {
        const string net48 = "windows11.0-kb5066130-x64-ndp48.msu";
        const string net481 = "windows11.0-kb5066131-x64-ndp481.msu";
        _site.Updates.Clear();
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(7), "2025-12 Cumulative Update for .NET Framework 3.5, 4.8 and 4.8.1 for Windows 11, version 25H2 for x64 (KB5066746)", "12/9/2025")
        {
            Files = [(net48, [1]), (net481, [2])],
        });
        var request = CreateRequest();
        request.WorkspaceRoot = @"C:\NTLike";
        var result = await CreateResolver().ResolveAsync(CreatePreset(UpdateKind.DotNet), request, OnlineUpdateMode.Search);
        var plan = new PlanBuilder(new DefaultToolLocator(), result.WrapInputs(new InMemoryPlanInputs().AddText(request.SourcePath, "ISO"))).Build(result.Preset, request, SecretResolver.Basic);
        var script = Assert.IsType<PowerShellAction>(Assert.Single(plan.Steps, s => s.Id.Contains(":updates-dotnet", StringComparison.Ordinal)).Actions.Single()).Script;
        Assert.Contains(net48, script);
        Assert.Contains(net481, script);
        Assert.True(result.Updates[0].Paths.All(p => UpdateStore.IsFileOf(p, 5066746)));
    }

    [Theory]
    [InlineData(@"D:\MAJ\KB5066746\windows10.0-kb5066130-x64-ndp48.msu", 5066746, true)]
    [InlineData(@"D:\MAJ\windows10.0-kb5066746-x64.msu", 5066746, true)]
    [InlineData(@"D:\MAJ\KB50667461\a.msu", 5066746, false)]
    [InlineData(" ", 5066746, false)]
    [InlineData(null, 5066746, false)]
    public void FileOfAnUpdate_IsKnownByItsFolderOrItsName(string? path, int kb, bool expected) => Assert.Equal(expected, UpdateStore.IsFileOf(path, kb));

    [Theory]
    [InlineData(null, "Updates")]
    [InlineData("  ", "Updates")]
    [InlineData("{workspace}/MAJ", "MAJ")]
    [InlineData("{preset}/MAJ", "preset/MAJ")]
    public void Folder_AcceptsTokens(string? folder, string expected)
    {
        var request = CreateRequest();
        request.PresetDirectory = Path.Combine(_sandbox.Folder, "preset");
        Assert.Equal(
            Path.GetFullPath(Path.Combine(_sandbox.Folder, expected)),
            Path.GetFullPath(OnlineUpdateResolver.Root(new OnlineUpdateOptions { Folder = folder }, request)!));
    }

    [Fact]
    public async Task Progress_IsReported()
    {
        var texts = new List<string>();
        await CreateResolver().ResolveAsync(CreatePreset(UpdateKind.Cumulative), CreateRequest(), OnlineUpdateMode.Download, new Recorder(p => texts.Add(p.Text)));
        Assert.Contains("Recherche : mise à jour cumulative…", texts);
        Assert.Contains(texts, t => t.StartsWith("Téléchargement de KB5072033 : ", StringComparison.Ordinal));
    }

    private static Preset CreatePreset(params UpdateKind[] kinds)
    {
        var preset = new Preset { Name = "Essai" };
        preset.Updates.Online.Enabled = true;
        if (kinds.Length > 0)
        {
            preset.Updates.Online.Kinds = [.. kinds];
        }

        return preset;
    }

    private BuildRequest CreateRequest(int? revision = 6584) => new()
    {
        SourcePath = @"D:\ISO\win11.iso",
        WorkspaceRoot = _sandbox.Folder,
        Indexes = [1],
        KnownImages = [new WimImageInfo { Index = 1, Name = "Windows 11 Pro", Version = "10.0.26200", Build = 26200, ServicePackBuild = revision, Architecture = ImageArchitecture.Amd64, InstallationType = "Client", Created = new DateTime(2025, 9, 10) }],
    };

    private OnlineUpdateResolver CreateResolver() => new(_site.CreateCatalog(_sandbox.At("cache"), _time), _site.CreateDownloader(), _time);

    private Task<OnlineUpdateResult> ResolveAsync(Preset preset, OnlineUpdateMode mode, CancellationToken cancellationToken = default, int revision = 6584) =>
        CreateResolver().ResolveAsync(preset, CreateRequest(revision), mode, null, cancellationToken);

    private sealed class Recorder(Action<OnlineUpdateProgress> report) : IProgress<OnlineUpdateProgress>
    {
        public void Report(OnlineUpdateProgress value) => report(value);
    }
}
