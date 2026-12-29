using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Integrate;

public sealed class OnlineUpdatesViewModelTests : IDisposable
{
    private readonly string _workspace = Directory.CreateTempSubdirectory("ntlike-online-").FullName;
    private readonly FakeProcessRunner _runner = new();
    private readonly FakeShell _shell = new();
    private readonly IntegrateHost _host;

    public OnlineUpdatesViewModelTests()
    {
        // L'extraction crée le pilote dans le dossier demandé.
        _runner.When(r => r.Arguments.Contains(".partiel", StringComparison.Ordinal), request =>
        {
            var folder = Regex.Matches(request.Arguments, "\"([^\"]+)\"").Select(m => m.Groups[1].Value).Single(p => p.EndsWith(".partiel", StringComparison.Ordinal));
            File.WriteAllText(Path.Combine(folder, "e1d.inf"), "[Version]");
            return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        });
        _host = new IntegrateHost(configure: services =>
        {
            services.AddSingleton<IProcessRunner>(_runner);
            services.AddSingleton<IShellService>(_shell);
        });
        _host.Session.Settings.WorkspaceRoot = _workspace;
    }

    private FakeUpdateCatalog Catalog => _host.Host.UpdateCatalog;

    private DownloadQueue Queue => _host.Host.Get<DownloadQueue>();

    private OnlineUpdateOptions Options => _host.Session.Preset.Updates.Online;

    private string Store => Path.Combine(_workspace, "Updates", "Windows11-24H2-x64");

    public void Dispose()
    {
        _host.Dispose();
        TestFolder.Delete(_workspace);
    }

    private async Task<OnlineUpdatesViewModel> OpenAsync(bool withSource = true)
    {
        if (withSource)
        {
            _host.WithEdition();
        }

        var page = _host.Page<UpdatesViewModel>();
        page.AnalysisDelay = TimeSpan.Zero;
        await page.OnActivatedAsync();
        page.Online.IsSelected = true;
        await page.Online.Reading;
        return page.Online;
    }

    [Fact]
    public void Tab_ShowsTheUpdatesOfTheSource_OnlyWhenOpened() => UiThread.Run(async () =>
    {
        _host.WithEdition();
        var page = _host.Page<UpdatesViewModel>();
        await page.OnActivatedAsync();
        Assert.Empty(Catalog.Searches);

        page.Online.IsSelected = true;
        await page.Online.Reading;

        Assert.Equal("Windows 11 24H2 x64", page.Online.Summary);
        Assert.Equal(["KB5072033", "KB5072000", "KB5071000", "KB5039000"], page.Online.Rows.Select(r => r.KbText));
        Assert.All(page.Online.Rows, r => Assert.Equal("À ajouter", r.StateText));
        Assert.Equal("09/12/2025", page.Online.Rows[0].DateText);
        Assert.Contains("(26100.7462)", page.Online.Rows[0].FullTitle);

        // WinRE n'est pas traité par ce preset : sa mise à jour n'est pas cochée d'avance.
        Assert.Equal([true, true, false, true], page.Online.Rows.Select(r => r.IsChecked));

        // Revenir sur l'onglet ne cherche pas de nouveau ; « Actualiser » oui.
        var count = Catalog.Searches.Count;
        page.Online.IsSelected = false;
        page.Online.IsSelected = true;
        Assert.Equal(count, Catalog.Searches.Count);
        await page.Online.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(CatalogRead.Refresh, Catalog.Searches[^1].Read);
        Assert.False(_host.Session.IsDirty);
    });

    [Fact]
    public void Included_FollowsTheEdition() => UiThread.Run(async () =>
    {
        _host.WithEdition();
        _host.Session.SelectedEdition!.ServicePackBuild = 7462;
        _host.Session.SelectedEdition.Created = new DateTime(2025, 12, 20, 0, 0, 0, DateTimeKind.Utc);
        var online = await OpenAsync(withSource: false);

        Assert.Equal("Déjà dans l'image", online.Rows[0].StateText);
        Assert.All(online.Rows.Skip(1), r => Assert.Equal("Présence à vérifier", r.StateText));
        Assert.Equal([false, true, false, true], online.Rows.Select(r => r.IsChecked));
        Assert.True(online.DownloadCommand.CanExecute(null));
    });

    [Fact]
    public void MountedInventory_IsLimitedToTheSelectedEditionAndRefreshed() => UiThread.Run(async () =>
    {
        _host.WithMountedImage();
        _host.Session.SelectedEdition!.Created = new DateTime(2025, 12, 20, 0, 0, 0, DateTimeKind.Utc);
        foreach (var kb in new[] { "5072000", "5071000", "5039000" })
        {
            _host.Inventory.Packages.Add(new ImageCbsPackageInfo($"Package_for_KB{kb}~31bf3856ad364e35~amd64~~10.0.1.1") { State = 112 });
        }

        var online = await OpenAsync(withSource: false);
        Assert.Equal("Déjà dans l'image", online.Rows[1].StateText);
        Assert.Equal("Présence à vérifier", online.Rows[2].StateText);
        Assert.Equal("Présence à vérifier", online.Rows[3].StateText);

        _host.Session.Mounted = _host.Session.Mounted! with { Index = 4 };
        await online.Reading;
        Assert.Equal("Présence à vérifier", online.Rows[1].StateText);
        _host.WithMountedImage();
        await online.Reading;
        Assert.Equal("Déjà dans l'image", online.Rows[1].StateText);
        _host.Inventory.Packages.Clear();
        await online.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Présence à vérifier", online.Rows[1].StateText);
        Assert.True(online.Rows[1].IsChecked);
    });

    [Fact]
    public void WrongArchitectureOrDisabledFile_DoesNotHideAProposal() => UiThread.Run(async () =>
    {
        _host.Session.Preset.Updates.Packages.Add(new UpdatePackage { Path = "windows11.0-kb5072033-arm64.msu" });
        _host.Session.Preset.Updates.Packages.Add(new UpdatePackage { Path = "windows11.0-kb5072000-x64-ndp481.msu", Enabled = false });
        var online = await OpenAsync();
        Assert.True(online.Rows[0].IsChecked);
        Assert.True(online.Rows[1].IsChecked);
    });

    [Fact]
    public void LocalFolder_WithTheCumulative_IsInThePreset() => UiThread.Run(async () =>
    {
        var folder = Directory.CreateDirectory(Path.Combine(_workspace, "MAJ", "KB5072033")).FullName;
        var file = Path.Combine(folder, "windows11.0-kb5072033-x64.msu");
        File.WriteAllBytes(file, [1]);
        _host.Session.Preset.Updates.Packages.Add(new UpdatePackage { Path = Path.Combine(_workspace, "MAJ") });
        var online = await OpenAsync();
        Assert.Equal(("Dans le preset", false), (online.Rows[0].StateText, online.Rows[0].IsChecked));
        Assert.Equal("À ajouter", online.Rows[1].StateText);

        // Un dossier ajouté ensuite est lu aussi, et le contenu est relu quand la page revient.
        _host.Session.Preset.Updates.Packages.Clear();
        File.WriteAllBytes(Path.Combine(_workspace, "MAJ", "windows11.0-kb5072000-x64-ndp481.msu"), [1]);
        _host.Session.Preset.Updates.Packages.Add(new UpdatePackage { Path = Path.Combine(_workspace, "MAJ"), Recurse = false });
        online.MarkPreset();
        await online.PackagesReading;
        Assert.Equal(["À ajouter", "Dans le preset"], online.Rows.Take(2).Select(r => r.StateText));
        File.Delete(Path.Combine(_workspace, "MAJ", "windows11.0-kb5072000-x64-ndp481.msu"));
        online.Reload();
        await online.PackagesReading;
        Assert.Equal("À ajouter", online.Rows[1].StateText);
    });

    [Fact]
    public void Download_AddsThePackagesWithTheirKindAndTargets() => UiThread.Run(async () =>
    {
        var online = await OpenAsync();
        _host.Session.Preset.BootImage.Enabled = true;
        _host.Session.Preset.BootImage.ServiceWinRE = true;
        online.Rows[2].IsChecked = true;
        online.Rows[3].IsChecked = false;

        online.DownloadCommand.Execute(null);
        await Queue.WhenIdleAsync();

        var packages = _host.Session.Preset.Updates.Packages;
        Assert.Equal(
            [
                (Path.Combine(Store, "KB5072033", FakeUpdateCatalog.Lcu), UpdateKind.Cumulative),
                (Path.Combine(Store, "KB5072033", "windows11.0-kb5043080-x64.msu"), UpdateKind.Checkpoint),
                (Path.Combine(Store, "KB5072000", "windows11.0-kb5072000-x64-ndp481.msu"), UpdateKind.DotNet),
                (Path.Combine(Store, "KB5071000", "windows11.0-kb5071000-x64.cab"), UpdateKind.SafeOS),
            ],
            packages.Select(p => (p.Path, p.Kind)));
        Assert.All(packages, p => Assert.True(File.Exists(p.Path)));
        Assert.Equal(ImageTargets.WinRE, packages[3].Targets);
        Assert.True(packages[0].Targets.HasFlag(ImageTargets.Install | ImageTargets.WinRE));
        Assert.True(_host.Session.IsDirty);
        Assert.Equal(4, _host.Page<UpdatesViewModel>().Packages.Count);
        Assert.Equal(["Dans le preset", "Dans le preset", "Dans le preset", "À ajouter"], online.Rows.Select(r => r.StateText));
        Assert.Empty(online.Downloads);
        Assert.Empty(Queue.Items);
    });

    [Fact]
    public void GroupedDotNet_WhoseFilesHaveTheirOwnNumbers_IsSeenInThePreset() => UiThread.Run(async () =>
    {
        Catalog.AddUpdate(
            8,
            "2026-01 Cumulative Update for .NET Framework 3.5, 4.8 and 4.8.1 for Windows 11, version 24H2 for x64 (KB5080746)",
            "Security Updates",
            "2026-01-13",
            90_000_000,
            "windows11.0-kb5080130-x64-ndp48.msu",
            "windows11.0-kb5080131-x64-ndp481.msu");
        var online = await OpenAsync();
        foreach (var row in online.Rows)
        {
            row.IsChecked = row.KbText == "KB5080746";
        }

        online.DownloadCommand.Execute(null);
        await Queue.WhenIdleAsync();
        Assert.Equal(2, _host.Session.Preset.Updates.Packages.Count);
        await online.RefreshCommand.ExecuteAsync(null);
        var added = Assert.Single(online.Rows, r => r.KbText == "KB5080746");
        Assert.Equal(("Dans le preset", false), (added.StateText, added.IsChecked));
    });

    /// <summary>Source de deux versions : 24H2 (index 6) et 26H1 (index 7), dont boot.wim.</summary>
    private async Task<OnlineUpdatesViewModel> OpenTwoVersionsAsync()
    {
        Catalog.AddUpdate(9, "2025-12 Cumulative Update for Windows 11, version 26H1 for x64-based Systems (KB5079999) (28000.1500)", "Security Updates", "2025-12-09", 4_000_000_000, "windows11.0-kb5079999-x64.msu");
        _host.WithEdition();
        _host.Session.Editions.Add(new WimImageInfo { Index = 7, Name = "Windows 11 Professionnel", Architecture = ImageArchitecture.Amd64, Build = 28000, EditionId = "Professional" });
        _host.Session.Preset.BootImage.Enabled = true;
        return await OpenAsync(withSource: false);
    }

    [Fact]
    public void SeveralVersions_EachGetsItsUpdates_AndBootOnlyThoseOfItsOwn() => UiThread.Run(async () =>
    {
        var online = await OpenTwoVersionsAsync();
        Assert.Equal([true, true, false, false], online.Rows.Select(r => r.IsChecked));

        online.DownloadCommand.Execute(null);
        await Queue.WhenIdleAsync();
        Assert.Equal(["Dans le preset", "Dans le preset"], online.Rows.Take(2).Select(r => r.StateText));
        await online.RefreshCommand.ExecuteAsync(null);
        Assert.All(online.Rows, r => Assert.False(r.IsChecked));

        _host.Session.SelectedEdition = _host.Session.Editions[1];
        await online.Reading;
        Assert.Equal("KB5079999", online.Rows[0].KbText);
        Assert.Equal(("À ajouter", true), (online.Rows[0].StateText, online.Rows[0].IsChecked));
        online.DownloadCommand.Execute(null);
        await Queue.WhenIdleAsync();

        var packages = _host.Session.Preset.Updates.Packages;
        Assert.Equal((ImageTargets.Install, "6"), Assert.Single(packages, p => p.Path.EndsWith(FakeUpdateCatalog.Lcu, StringComparison.Ordinal)) is var old ? (old.Targets, string.Join(',', old.Editions)) : default);
        Assert.Equal((ImageTargets.Install | ImageTargets.Boot, "7"), Assert.Single(packages, p => p.Path.Contains("kb5079999", StringComparison.Ordinal)) is var recent ? (recent.Targets, string.Join(',', recent.Editions)) : default);
    });

    [Fact]
    public void AnotherEditionChosenDuringTheDownload_ChangesNothing() => UiThread.Run(async () =>
    {
        var online = await OpenTwoVersionsAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Catalog.BeforeTransfer = _ => release.Task;
        online.DownloadCommand.Execute(null);
        _host.Session.SelectedEdition = _host.Session.Editions[1];
        await online.Reading;
        release.SetResult();
        await Queue.WhenIdleAsync();

        Assert.NotEmpty(_host.Session.Preset.Updates.Packages);
        Assert.All(_host.Session.Preset.Updates.Packages, p => Assert.Equal((ImageTargets.Install, "6"), (p.Targets, string.Join(',', p.Editions))));
    });

    /// <summary>Le fichier, réservé à une édition, est ajouté pour une autre, puis pour toutes.</summary>
    [Fact]
    public void AFileAddedForAnotherEdition_ServesBoth() => UiThread.Run(async () =>
    {
        var file = Path.Combine(Store, "KB5072000", "windows11.0-kb5072000-x64-ndp481.msu");
        _host.Session.Preset.Updates.Packages.Add(new UpdatePackage { Path = file, Kind = UpdateKind.DotNet, Editions = ["7"] });
        var online = await OpenTwoVersionsAsync();
        async Task AddAsync()
        {
            foreach (var row in online.Rows)
            {
                row.IsChecked = row.Kind == UpdateKind.DotNet;
            }

            online.DownloadCommand.Execute(null);
            await Queue.WhenIdleAsync();
        }

        await AddAsync();
        Assert.Equal(["7", "6"], Assert.Single(_host.Session.Preset.Updates.Packages).Editions);

        // Une seule version : plus rien ne le réserve.
        _host.Session.Preset.Updates.Packages[0].Editions = ["7"];
        _host.Session.Editions.RemoveAt(1);
        await online.RefreshCommand.ExecuteAsync(null);
        await AddAsync();
        Assert.Empty(Assert.Single(_host.Session.Preset.Updates.Packages).Editions);
    });

    [Fact]
    public void SafeOs_ChosenByHand_TargetsWinRe() => UiThread.Run(async () =>
    {
        var online = await OpenAsync();
        foreach (var row in online.Rows)
        {
            row.IsChecked = row.Kind == UpdateKind.SafeOS;
        }

        online.DownloadCommand.Execute(null);
        await Queue.WhenIdleAsync();
        Assert.Equal(ImageTargets.WinRE, Assert.Single(_host.Session.Preset.Updates.Packages).Targets);
    });

    [Fact]
    public void Failure_StaysInTheListWithARetry_AndProgressIsShown() => UiThread.Run(async () =>
    {
        var online = await OpenAsync();
        var fails = true;
        Catalog.BeforeTransfer = _ => fails ? throw new HttpRequestException("coupure") : Task.CompletedTask;
        foreach (var row in online.Rows)
        {
            row.IsChecked = row.Kind == UpdateKind.DotNet;
        }

        online.DownloadCommand.Execute(null);
        await Queue.WhenIdleAsync();
        var item = Assert.Single(online.Downloads);
        Assert.True(item.HasFailed);
        Assert.Contains("KB5072000", item.Title);
        Assert.Equal("Échec", online.Rows[1].StateText);
        Assert.Empty(_host.Session.Preset.Updates.Packages);

        fails = false;
        online.ResumeCommand.Execute(item);
        await Queue.WhenIdleAsync();
        Assert.Single(_host.Session.Preset.Updates.Packages);
        Assert.Empty(online.Downloads);
    });

    [Fact]
    public void Cancel_AddsNothing() => UiThread.Run(async () =>
    {
        var online = await OpenAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Catalog.BeforeTransfer = token =>
        {
            started.TrySetResult();
            return Task.Delay(Timeout.Infinite, token);
        };
        foreach (var row in online.Rows)
        {
            row.IsChecked = row.Kind == UpdateKind.Cumulative;
        }

        online.DownloadCommand.Execute(null);
        await started.Task;
        online.CancelDownloadCommand.Execute(Assert.Single(online.Downloads));
        await Queue.WhenIdleAsync();
        Assert.Empty(online.Downloads);
        Assert.Empty(_host.Session.Preset.Updates.Packages);
        Assert.Equal("À ajouter", online.Rows[0].StateText);
    });

    [Fact]
    public void AnotherPreset_ReceivesNothing() => UiThread.Run(async () =>
    {
        var online = await OpenAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Catalog.BeforeTransfer = _ => release.Task;
        online.DownloadCommand.Execute(null);
        _host.Session.LoadPreset(new Preset(), null);
        release.SetResult();
        await Queue.WhenIdleAsync();
        Assert.Empty(_host.Session.Preset.Updates.Packages);
        Assert.Contains(_host.Host.Get<ActivityLog>().Entries, e => e.Message.Contains("Le preset a changé", StringComparison.Ordinal));
    });

    [Fact]
    public void Search_ShowsAnything_WithoutSource() => UiThread.Run(async () =>
    {
        var online = await OpenAsync(withSource: false);
        Assert.Equal("Aucune source ouverte", online.EmptyText);
        Assert.Empty(Catalog.Searches);

        Catalog.HasMore = true;
        online.SearchText = " KB5072033 ";
        await online.SearchCommand.ExecuteAsync(null);
        Assert.Equal(("KB5072033", 1, CatalogRead.Normal), Catalog.Searches[^1]);
        Assert.True(online.IsSearch);
        Assert.Null(online.EmptyText);
        var row = Assert.Single(online.Rows);
        Assert.False(row.IsChecked);
        Assert.Equal(string.Empty, row.StateText);

        // La page suivante complète la liste, sans doublon.
        await online.MoreCommand.ExecuteAsync(null);
        Assert.Equal(2, Catalog.Searches[^1].Page);
        Assert.Single(online.Rows);

        // Sans version connue, les fichiers vont à la racine du dossier des mises à jour.
        row = online.Rows[0];
        row.IsChecked = true;
        online.DownloadCommand.Execute(null);
        await Queue.WhenIdleAsync();
        Assert.True(File.Exists(Path.Combine(_workspace, "Updates", "KB5072033", FakeUpdateCatalog.Lcu)));
        Assert.Equal(2, _host.Session.Preset.Updates.Packages.Count);

        online.SearchText = "introuvable";
        await online.SearchCommand.ExecuteAsync(null);
        Assert.Equal("Aucun résultat", online.EmptyText);

        await online.ShowSourceCommand.ExecuteAsync(null);
        Assert.False(online.IsSearch);
        Assert.Equal(string.Empty, online.SearchText);
        Assert.Equal("Aucune source ouverte", online.EmptyText);
    });

    [Fact]
    public void InstalledWindows_GetsItsUpdates_WithoutSource() => UiThread.Run(async () =>
    {
        var windows = new Core.Installed.InstalledWindows { Root = @"C:\", Online = true, Computer = "PC-12", EditionId = "Professional", Build = 26100, Revision = 4349 };
        _host.Session.Mounted = new MountedImageState(@"C:\", 1, @"C:\", true, windows.ToImageInfo()) { Installed = windows };
        var online = await OpenAsync(withSource: false);
        Assert.StartsWith("Windows 11 24H2 x64", online.Summary, StringComparison.Ordinal);
        Assert.Null(online.EmptyText);
        Assert.NotEmpty(online.Rows);
    });

    [Fact]
    public void Driver_IsExtractedAndAddedToTheDrivers() => UiThread.Run(async () =>
    {
        var online = await OpenAsync();
        online.SearchText = "Net - 12.19.2.45";
        await online.SearchCommand.ExecuteAsync(null);
        Assert.Single(online.Rows).IsChecked = true;
        online.DownloadCommand.Execute(null);
        await Queue.WhenIdleAsync();

        var source = Assert.Single(_host.Session.Preset.Drivers.Sources);
        Assert.Equal("Intel - Net - 12.19.2.45", source.Label);
        Assert.Equal(ImageTargets.Install | ImageTargets.Boot, source.Targets);
        Assert.StartsWith(Path.Combine(_workspace, "Drivers"), source.Path, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(source.Path, "e1d.inf")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_workspace, "Drivers")));
        Assert.Empty(_host.Session.Preset.Updates.Packages);
        Assert.Equal("Dans le preset", online.Rows[0].StateText);

        // Déjà extrait : ni nouveau transfert, ni doublon.
        var transfers = Catalog.Transfers.Count;
        online.Rows[0].IsChecked = true;
        online.DownloadCommand.Execute(null);
        await Queue.WhenIdleAsync();
        Assert.Equal(transfers, Catalog.Transfers.Count);
        Assert.Single(_host.Session.Preset.Drivers.Sources);
    });

    [Fact]
    public void Driver_WhoseExtractionFails_IsReported() => UiThread.Run(async () =>
    {
        var online = await OpenAsync();
        online.SearchText = "Firmware";
        await online.SearchCommand.ExecuteAsync(null);
        Assert.False(Assert.Single(online.Rows).Update!.IsNetworkDriver);

        // Une archive sans fichier .inf.
        _runner.Clear();
        online.Rows[0].IsChecked = true;
        online.DownloadCommand.Execute(null);
        await Queue.WhenIdleAsync();
        Assert.Contains(".inf", Assert.Single(online.Downloads).Message);
        Assert.Empty(_host.Session.Preset.Drivers.Sources);
    });

    [Fact]
    public void CatalogFailure_IsShown_AndTheBrowserOpensTheSearch() => UiThread.Run(async () =>
    {
        Catalog.Failure = new UpdateCatalogException(CatalogErrorKind.Network, "Catalogue Microsoft injoignable.", "https://catalogue.test/");
        var online = await OpenAsync();
        Assert.Equal("Catalogue Microsoft injoignable.", online.Error);
        Assert.All(online.Rows, r => Assert.Equal("Échec", r.StateText));
        Assert.All(online.Rows, r => Assert.False(r.CanCheck));

        online.SearchText = "KB1";
        await online.SearchCommand.ExecuteAsync(null);
        Assert.Equal("Catalogue Microsoft injoignable.", online.Error);
        online.OpenCatalogCommand.Execute(null);
        Assert.Equal("https://catalogue.test/Search.aspx?q=KB1", Assert.Single(_shell.Urls));

        Catalog.Failure = null;
        await online.ShowSourceCommand.ExecuteAsync(null);
        Assert.Null(online.Error);
        Assert.Equal(4, online.Rows.Count);
    });

    [Fact]
    public void EveryPropertyOfThePresetIsEditable() => UiThread.Run(async () =>
    {
        var online = await OpenAsync();
        Assert.False(_host.Session.IsDirty);

        online.IsEnabled = true;
        online.Kinds[2].IsChecked = false;
        online.Kinds[1].IsChecked = false;
        online.Kinds[1].IsChecked = true;
        online.Folder.Text = @"{preset}\MAJ";
        online.IncludePreviews = true;
        await online.Reading;

        Assert.True(_host.Session.IsDirty);
        Assert.True(Options.Enabled);
        Assert.Equal([UpdateKind.Cumulative, UpdateKind.DotNet, UpdateKind.SafeOS, UpdateKind.SetupDynamicUpdate], Options.Kinds);
        Assert.True(Options.IncludePreviews);
        Assert.Equal(@"{preset}\MAJ", Options.Folder);

        // Les préversions sont aussi proposées dans la liste.
        Assert.Equal("KB5074000", online.Rows[0].KbText);

        online.Folder.Text = string.Empty;
        Assert.Null(Options.Folder);

        _host.Session.LoadPreset(new Preset(), null);
        await online.Reading;
        Assert.False(online.IsEnabled);
        Assert.All(online.Kinds, k => Assert.Equal(k != online.Kinds[^1], k.IsChecked));
        Assert.Equal("KB5072033", online.Rows[0].KbText);
    });

    private sealed class FakeShell : IShellService
    {
        public List<string> Urls { get; } = [];

        public void OpenFolder(string path)
        {
        }

        public void ShowInFolder(string filePath)
        {
        }

        public void OpenFile(string path)
        {
        }

        public void OpenUrl(string url) => Urls.Add(url);
    }
}
