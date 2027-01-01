using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Imaging;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Source;

public sealed class WorkspaceViewModelTests
{
    private const string Browse = SourceTestBench.BrowseDirectory;
    private const string PlanMount = @"C:\NTLike\Mount\Install";
    private const string Wim = SourceTestBench.MediaInstallWim;

    private static WorkspaceViewModel Page(SourceTestBench bench) => bench.Host.Get<WorkspaceViewModel>();

    private static MountedImageInfo Mount(string directory, string status, bool readWrite = false, string image = Wim, int index = 6) =>
        new() { MountDir = directory, ImageFile = image, Index = index, ReadWrite = readWrite, Status = status };

    private static async Task<WorkspaceViewModel> ActivatedAsync(SourceTestBench bench)
    {
        var page = Page(bench);
        await page.OnActivatedAsync();
        bench.Dism.Calls.Clear();
        return page;
    }

    // ----- Présentation -----

    [Fact]
    public void ShowsTheFolderTheToolsAndThePreferences() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Files.Directories.Add(@"C:\NTLike\Output");

        var page = await ActivatedAsync(bench);

        Assert.Equal(("Espace de travail", NavGroup.Source, 20), (page.Title, page.Group, page.Order));
        Assert.Equal(@"C:\NTLike", page.RootInput);
        Assert.True(page.IsRootValid);
        Assert.Equal(@"C:\ (NTFS) : 200 Go libres sur 500 Go", page.DriveText);
        Assert.Empty(page.RootNotices);
        Assert.Equal(["Media", "Mount", "Output", "Temp", "Scratch", "Logs"], page.Folders.Select(f => f.Name));
        Assert.Equal(["Output"], page.Folders.Where(f => f.Exists).Select(f => f.Name));
        Assert.Equal(["DISM", "oscdimg"], page.Tools.Select(t => t.Name));
        Assert.Equal("L'ADK n'est pas installé.", page.AdkSummary);
        Assert.True(page.Elevation.IsElevated);
        Assert.Null(page.HostWarning);
        Assert.False(page.ConfirmRiskyRemovals);
        Assert.False(page.ReadOnlyBrowse);
        Assert.Equal("Aucun montage", page.LeftoversText);
    });

    // ----- Dossier de travail -----

    [Fact]
    public void SavesAValidFolder()
    {
        using var bench = new SourceTestBench();
        var page = Page(bench);

        page.RootInput = " \"D:\\Images\\\" ";

        Assert.Equal(@"D:\Images", page.RootInput);
        Assert.Equal(@"D:\Images", page.EffectiveRoot);
        Assert.Equal(@"D:\Images", bench.Host.Get<IAppSettingsStore>().Load().WorkspaceRoot);
        Assert.Equal(@"D:\Images\Mount\Browse", bench.Host.Get<ImageBrowseService>().BrowseDirectory);
        Assert.All(page.Folders, f => Assert.StartsWith(@"D:\Images\", f.Path, StringComparison.Ordinal));
        Assert.Contains(@"Dossier de travail : D:\Images", bench.LogText);
    }

    [Fact]
    public void KeepsThePreviousFolderWhenTheInputIsRefused()
    {
        using var bench = new SourceTestBench();
        var page = Page(bench);

        page.RootInput = @"\\serveur\partage";

        Assert.False(page.IsRootValid);
        Assert.Equal(@"\\serveur\partage", page.RootInput);
        Assert.Equal(@"C:\NTLike", page.EffectiveRoot);
        Assert.Equal(@"C:\NTLike", bench.Session.Settings.WorkspaceRoot);
        Assert.Equal(IssueSeverity.Error, Assert.Single(page.RootNotices).Severity);

        page.ResetRootCommand.Execute(null);

        Assert.True(page.IsRootValid);
        Assert.Equal(@"C:\NTLike", page.RootInput);
        Assert.Empty(page.RootNotices);
    }

    [Fact]
    public void SavesAnInconvenientFolderWithAWarning()
    {
        using var bench = new SourceTestBench();
        bench.Drives.Add('F', DriveType.Removable, "NTFS", 30);
        var page = Page(bench);

        page.RootInput = @"F:\NTLike";

        Assert.Equal(@"F:\NTLike", page.EffectiveRoot);
        Assert.Equal(2, page.RootNotices.Count);
        Assert.All(page.RootNotices, n => Assert.Equal(IssueSeverity.Warning, n.Severity));
    }

    [Theory]
    [InlineData(@"D:\", @"D:\NTLike")]
    [InlineData(@"D:\Images", @"D:\Images")]
    [InlineData(null, @"C:\NTLike")]
    public void BrowsesForAFolder(string? chosen, string expected)
    {
        using var bench = new SourceTestBench();
        bench.Dialogs.FoldersToOpen.Enqueue(chosen);
        var page = Page(bench);

        page.BrowseRootCommand.Execute(null);

        Assert.Equal(expected, page.EffectiveRoot);
    }

    [Fact]
    public void OpensTheFoldersAndCreatesTheMissingRoot()
    {
        using var bench = new SourceTestBench();
        var page = Page(bench);

        page.OpenFolderCommand.Execute(null);
        page.OpenFolderCommand.Execute(@"C:\NTLike\Output");

        Assert.Equal([@"dossier C:\NTLike", @"dossier C:\NTLike\Output"], bench.Shell.Calls);
        Assert.Contains(@"C:\NTLike", bench.Files.Directories);

        bench.Shell.Failure = "Explorateur indisponible.";
        page.OpenFolderCommand.Execute(null);
        Assert.Contains(bench.Dialogs.Messages, m => m.Kind == "error" && m.Message == "Explorateur indisponible.");
    }

    [Fact]
    public void TheFolderIsLockedDuringAnOperation()
    {
        using var bench = new SourceTestBench();
        var page = Page(bench);

        using (bench.Host.Get<BusyService>().Begin("Application du preset"))
        {
            Assert.False(page.CanEditRoot);
            Assert.False(page.BrowseRootCommand.CanExecute(null));
            Assert.False(page.ResetRootCommand.CanExecute(null));
            Assert.False(page.RefreshLeftoversCommand.CanExecute(null));
            Assert.False(page.CleanupCommand.CanExecute(null));
        }

        Assert.True(page.CanEditRoot);
        Assert.True(page.CleanupCommand.CanExecute(null));
    }

    // ----- Outils et droits -----

    [Fact]
    public void RefreshesTheToolsAndRemembersTheAdkFolder()
    {
        using var bench = new SourceTestBench();
        var page = Page(bench);
        Assert.Equal(0, bench.Tools.Refreshes);
        bench.Tools.Report = new ToolStatusReport([new ToolStatusItem("oscdimg", ToolAvailability.Available, "Présent")], true, "ADK installé.");

        page.RefreshToolsCommand.Execute(null);
        Assert.Equal(1, bench.Tools.Refreshes);
        Assert.Equal("ADK installé.", page.AdkSummary);
        Assert.Equal("Présent", Assert.Single(page.Tools).Summary);

        bench.Dialogs.FoldersToOpen.Enqueue(@"D:\Kits\10");
        page.BrowseAdkCommand.Execute(null);
        Assert.Equal((@"D:\Kits\10", @"D:\Kits\10"), (page.AdkRootInput, bench.Session.Settings.AdkRoot));
        Assert.Equal(2, bench.Tools.Refreshes);

        page.AdkRootInput = "  ";
        Assert.Null(bench.Session.Settings.AdkRoot);
        Assert.Equal(3, bench.Tools.Refreshes);

        page.AdkRootInput = string.Empty;
        Assert.Equal(3, bench.Tools.Refreshes);
    }

    [Fact]
    public void WarnsAboutAFolderWithoutTheAdk()
    {
        using var bench = new SourceTestBench();
        var page = Page(bench);
        var changes = new List<string?>();
        page.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        Assert.Null(page.AdkRootWarning);

        page.AdkRootInput = @"D:\Kits\10";
        Assert.Contains("Assessment and Deployment Kit", page.AdkRootWarning, StringComparison.Ordinal);
        Assert.Contains(nameof(WorkspaceViewModel.AdkRootWarning), changes);

        bench.Files.CreateDirectory(@"D:\Kits\10\Assessment and Deployment Kit");
        Assert.Null(page.AdkRootWarning);
        page.AdkRootInput = @"D:\Kits\10\Assessment and Deployment Kit\";
        Assert.Null(page.AdkRootWarning);
    }

    [Fact]
    public void OpensTheAdkPage()
    {
        using var bench = new SourceTestBench();
        var page = Page(bench);

        page.DownloadAdkCommand.Execute(null);
        Assert.Equal(["adresse " + WorkspaceViewModel.AdkDownloadUrl], bench.Shell.Calls);

        bench.Shell.Failure = "Aucun navigateur.";
        page.DownloadAdkCommand.Execute(null);
        Assert.Contains(WorkspaceViewModel.AdkDownloadUrl, Assert.Single(bench.Dialogs.Messages).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutAdministratorRightsNothingTouchesDism() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Machine.IsElevated = false;
        bench.Tools.Elevation = new ElevationReport(false, true, "Sans élévation");
        var page = Page(bench);

        await page.OnActivatedAsync();

        Assert.NotNull(page.HostWarning);
        Assert.True(page.Elevation.CanRestartElevated);
        Assert.False(page.RefreshLeftoversCommand.CanExecute(null));
        Assert.False(page.CleanupCommand.CanExecute(null));
        Assert.Empty(bench.Dism.Calls);
    });

    [Fact]
    public void RestartsAsAdministrator()
    {
        using var bench = new SourceTestBench();
        var page = Page(bench);

        page.RestartElevatedCommand.Execute(null);
        Assert.Equal(1, bench.Tools.Restarts);
        Assert.DoesNotContain("annulée", bench.LogText, StringComparison.Ordinal);

        bench.Tools.RestartResult = false;
        page.RestartElevatedCommand.Execute(null);
        Assert.Contains("Relance en administrateur annulée.", bench.LogText);
        Assert.Empty(bench.Dialogs.Messages);

        // Modifications non enregistrées : l'abandon est demandé une seule fois, avant la relance.
        bench.Tools.RestartResult = true;
        bench.Session.MarkDirty();
        bench.Dialogs.ConfirmAnswer = false;
        page.RestartElevatedCommand.Execute(null);
        Assert.Equal(2, bench.Tools.Restarts);
        Assert.True(bench.Session.IsDirty);
        bench.Dialogs.ConfirmAnswer = true;
        page.RestartElevatedCommand.Execute(null);
        Assert.Equal(3, bench.Tools.Restarts);
        Assert.False(bench.Session.IsDirty);
        bench.Dialogs.Messages.Clear();

        bench.Tools.RestartFailure = "Compte non administrateur.";
        page.RestartElevatedCommand.Execute(null);
        Assert.Equal(("error", "Relancer en administrateur", "Compte non administrateur."), Assert.Single(bench.Dialogs.Messages));
    }

    // ----- Montages laissés de côté -----

    [Fact]
    public void ListsTheLeftoversWithTheirActions() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Dism.Mounted.AddRange(
        [
            Mount(Browse, "Ok"),
            Mount(Browse + "2", "Needs Remount", readWrite: true),
            Mount(PlanMount, "Needs Remount", readWrite: true),
            Mount(@"C:\NTLike\Mount\WinRE", "Invalid"),
            Mount(@"D:\MDT\Montage", "Ok", readWrite: true),
            Mount(@"C:\NTLike\Mount\Boot", "Bizarre"),
        ]);
        bench.Files.AddFile(@"C:\NTLike\Mount\Kit\Windows\System32\config\SOFTWARE");

        var page = await ActivatedAsync(bench);

        Assert.Equal(7, page.Leftovers.Count);
        Assert.Empty(page.LeftoversText);
        var rows = page.Leftovers.ToDictionary(r => r.Mount.MountDirectory);

        Assert.Equal((true, false, IssueSeverity.Info), Describe(rows[Browse]));
        Assert.Equal("install.wim, index 6", rows[Browse].Title);
        Assert.Equal((true, false, IssueSeverity.Warning), Describe(rows[Browse + "2"]));
        Assert.Equal((false, true, IssueSeverity.Warning), Describe(rows[PlanMount]));
        Assert.Equal((false, false, IssueSeverity.Error), Describe(rows[@"C:\NTLike\Mount\WinRE"]));
        Assert.Equal("Nettoyer", rows[@"C:\NTLike\Mount\WinRE"].DiscardText);
        Assert.Equal((false, false, IssueSeverity.Warning), Describe(rows[@"D:\MDT\Montage"]));
        Assert.Contains("autre outil", rows[@"D:\MDT\Montage"].OriginText, StringComparison.Ordinal);
        Assert.Null(rows[PlanMount].OriginText);
        Assert.Equal((false, false, IssueSeverity.Warning), Describe(rows[@"C:\NTLike\Mount\Boot"]));
        Assert.Equal((false, false, IssueSeverity.Warning), Describe(rows[@"C:\NTLike\Mount\Kit"]));
        Assert.Equal(("Dossier abandonné", "Supprimer"), (rows[@"C:\NTLike\Mount\Kit"].Title, rows[@"C:\NTLike\Mount\Kit"].DiscardText));
        Assert.All(page.Leftovers, r => Assert.False(string.IsNullOrWhiteSpace(r.StatusText)));

        static (bool, bool, IssueSeverity) Describe(LeftoverRowViewModel row) => (row.CanResume, row.CanRemount, row.Severity);
    });

    [Fact]
    public void ResumesABrowseMount() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        bench.Dism.Mounted.Add(Mount(Browse, "Needs Remount"));
        var page = await ActivatedAsync(bench);
        var row = Assert.Single(page.Leftovers);
        Assert.True(page.ResumeCommand.CanExecute(row));

        await page.ResumeCommand.ExecuteAsync(row);

        Assert.Equal([$"Remount {Browse}"], bench.DismCalls("Remount"));
        Assert.Equal((Browse, 6, true), (bench.Session.Mounted!.MountDirectory, bench.Session.Mounted.Index, bench.Session.Mounted.ReadOnly));
        Assert.Equal("Windows 11 Professionnel", bench.Session.Mounted.DisplayName);
        Assert.Empty(page.Leftovers);
        Assert.Equal("Aucun montage", page.LeftoversText);
        Assert.Contains("de nouveau l'image consultée", bench.LogText);
        Assert.Empty(bench.Dialogs.Messages);
    });

    [Fact]
    public void CannotResumeWhileAnotherImageIsMounted() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        bench.Dism.Mounted.Add(Mount(Browse + "2", "Ok"));
        var page = await ActivatedAsync(bench);
        var row = Assert.Single(page.Leftovers);
        var changes = 0;
        page.ResumeCommand.CanExecuteChanged += (_, _) => changes++;

        bench.Session.Mounted = new MountedImageState(Wim, 1, Browse, true, null);

        Assert.True(changes > 0);
        Assert.False(page.ResumeCommand.CanExecute(row));
        Assert.True(page.DiscardCommand.CanExecute(row));
    });

    [Fact]
    public void RemountsAnInterruptedPlan() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Dism.Mounted.Add(Mount(PlanMount, "Needs Remount", readWrite: true));
        var page = await ActivatedAsync(bench);
        var row = Assert.Single(page.Leftovers);
        Assert.False(page.ResumeCommand.CanExecute(row));

        await page.RemountCommand.ExecuteAsync(row);

        Assert.Equal([$"Remount {PlanMount}", "GetMountedImages"], bench.Dism.Calls);
        Assert.Null(bench.Session.Mounted);
        Assert.Contains($"Image remontée : {PlanMount}", bench.LogText);
    });

    [Fact]
    public void DiscardsALeftoverAfterConfirmation() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Dism.Mounted.Add(Mount(PlanMount, "Ok", readWrite: true));
        var page = await ActivatedAsync(bench);
        var row = Assert.Single(page.Leftovers);

        bench.Dialogs.ConfirmAnswer = false;
        await page.DiscardCommand.ExecuteAsync(row);
        Assert.Empty(bench.Dism.Calls);
        Assert.Contains("seront perdues", Assert.Single(bench.Dialogs.Messages).Message, StringComparison.Ordinal);

        bench.Dialogs.ConfirmAnswer = true;
        await page.DiscardCommand.ExecuteAsync(row);
        Assert.Equal([$"Unmount {PlanMount} commit=False", "GetMountedImages"], bench.Dism.Calls);
        Assert.Empty(page.Leftovers);
        Assert.Contains($"Montage nettoyé : {PlanMount}", bench.LogText);
    });

    [Fact]
    public void WarnsBeforeTouchingAMountOfAnotherTool() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Dism.Mounted.Add(Mount(@"D:\MDT\Montage", "Ok"));
        var page = await ActivatedAsync(bench);
        bench.Dialogs.ConfirmAnswer = false;

        await page.DiscardCommand.ExecuteAsync(page.Leftovers[0]);

        Assert.Contains("autre outil", Assert.Single(bench.Dialogs.Messages).Message, StringComparison.Ordinal);
        Assert.Single(bench.Dism.Mounted);
    });

    [Fact]
    public void DeletesAnOrphanFolder() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Files.AddFile(Browse + @"\Windows\System32\config\SOFTWARE");
        var page = await ActivatedAsync(bench);

        await page.DiscardCommand.ExecuteAsync(Assert.Single(page.Leftovers));

        Assert.False(bench.Files.DirectoryExists(Browse));
        Assert.Contains("CleanupMountpoints", bench.Dism.Calls);
        Assert.Empty(page.Leftovers);
        Assert.Contains("et son contenu", bench.Dialogs.Messages[0].Message, StringComparison.Ordinal);
    });

    [Fact]
    public void ShowsADismFailureAndRefreshesTheList() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Dism.Mounted.Add(Mount(PlanMount, "Ok"));
        var page = await ActivatedAsync(bench);
        bench.Dism.FailNext = new DismException("Fichier utilisé par un autre processus.", 32, "0x80070020", string.Empty);

        await page.DiscardCommand.ExecuteAsync(page.Leftovers[0]);

        Assert.Contains(bench.Dialogs.Messages, m => m.Kind == "error" && m.Message.Contains("Fichier utilisé", StringComparison.Ordinal));
        Assert.Contains("GetMountedImages", bench.Dism.Calls);
        Assert.Single(page.Leftovers);
        Assert.False(page.Operation.IsRunning);
    });

    [Fact]
    public void CleansTheDamagedMountsOfTheMachine() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        var page = await ActivatedAsync(bench);

        await page.CleanupCommand.ExecuteAsync(null);

        Assert.Equal(["CleanupMountpoints", "GetMountedImages"], bench.Dism.Calls);
        Assert.Contains("Montages endommagés nettoyés.", bench.LogText);
    });

    [Fact]
    public void AFailedSearchIsOnlyAWarning() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Dism.FailNext = new DismException("DISM ne répond pas.", 1, null, string.Empty);
        var page = Page(bench);

        await page.OnActivatedAsync();

        Assert.Empty(bench.Dialogs.Messages);
        Assert.Contains("DISM ne répond pas.", page.LeftoversText, StringComparison.Ordinal);
        Assert.Contains("Recherche des montages impossible", bench.LogText);
        Assert.False(page.IsBusy);
    });

    [Fact]
    public void AChangedFolderRefreshesTheLeftovers() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Files.AddFile(@"D:\Images\Mount\Install\Windows\System32\config\SOFTWARE");
        var page = await ActivatedAsync(bench);
        Assert.Empty(page.Leftovers);

        page.RootInput = @"D:\Images";
        await (page.RefreshLeftoversCommand.ExecutionTask ?? Task.CompletedTask);

        Assert.Equal(@"D:\Images\Mount\Install", Assert.Single(page.Leftovers).Mount.MountDirectory);
    });

    // ----- Préférences -----

    [Fact]
    public void SavesThePreferences()
    {
        using var bench = new SourceTestBench();
        var page = Page(bench);

        page.ConfirmRiskyRemovals = true;
        page.ReadOnlyBrowse = true;
        Assert.Equal((0, "Automatique"), (page.ProcessorIndex, page.ProcessorChoices[0]));
        page.ProcessorIndex = 1;

        var saved = bench.Host.Get<IAppSettingsStore>().Load();
        Assert.Equal(1, saved.Processors);
        page.ProcessorIndex = 0;
        Assert.Null(bench.Host.Get<IAppSettingsStore>().Load().Processors);
        Assert.True(saved.ConfirmRiskyRemovals);
        Assert.True(saved.ReadOnlyBrowse);
    }

    [Fact]
    public void ClearsTheHistory() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Session.Settings.AddRecentPreset(@"D:\a.ntlike.json");
        bench.Session.Settings.AddRecentSource(@"D:\a.iso");
        bench.Session.Settings.LastSourcePath = @"D:\a.iso";
        var page = await ActivatedAsync(bench);
        Assert.True(page.ClearHistoryCommand.CanExecute(null));

        page.ClearHistoryCommand.Execute(null);

        Assert.Empty(bench.Session.Settings.RecentPresets);
        Assert.Empty(bench.Session.Settings.RecentSources);
        Assert.Null(bench.Session.Settings.LastSourcePath);
        Assert.False(page.ClearHistoryCommand.CanExecute(null));
    });

    /// <summary>La barre du haut ouvre un preset sans quitter la page : le bouton n'attend pas qu'on y revienne.</summary>
    [Fact]
    public void AnOpenedPresetMakesTheHistoryClearableAgain() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench();
        bench.Session.Settings.AddRecentPreset(@"D:\a.ntlike.json");
        var page = await ActivatedAsync(bench);
        page.ClearHistoryCommand.Execute(null);
        var told = 0;
        page.ClearHistoryCommand.CanExecuteChanged += (_, _) => told += page.ClearHistoryCommand.CanExecute(null) ? 1 : 0;

        bench.Session.Remember(@"D:\b.ntlike.json");

        Assert.Equal(1, told);
    });
}
