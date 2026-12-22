using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Imaging;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Source;

public sealed class SourceViewModelTests
{
    private const string Media = SourceTestBench.MediaFolder;
    private const string Wim = SourceTestBench.MediaInstallWim;
    private const string Browse = SourceTestBench.BrowseDirectory;

    private static async Task<SourceViewModel> LoadedAsync(SourceTestBench bench, string path = Media)
    {
        var page = bench.Host.Get<SourceViewModel>();
        page.PathInput = path;
        await page.LoadCommand.ExecuteAsync(null);
        Assert.Empty(bench.Dialogs.Messages);
        bench.Dism.Calls.Clear();
        return page;
    }

    [Fact]
    public void PageMatchesTheCatalogue()
    {
        using var bench = new SourceTestBench();
        var page = bench.Host.Get<SourceViewModel>();

        Assert.Equal(("Source", NavGroup.Source, 10), (page.Title, page.Group, page.Order));
        Assert.True(page.HasNoSource);
        Assert.False(page.LoadCommand.CanExecute(null));
        Assert.False(page.RefreshCommand.CanExecute(null));
        Assert.False(page.MountCommand.CanExecute(null));
        Assert.True(page.ChooseIsoCommand.CanExecute(null));
    }

    [Fact]
    public async Task LoadsAPastedPathAndDescribesTheMedia()
    {
        using var bench = new SourceTestBench().AddMedia();

        var page = await LoadedAsync(bench, $" \"{Media}\\\" ");

        Assert.Equal(Media, bench.Session.SourcePath);
        Assert.Equal(Media, page.PathInput);
        Assert.Equal([Media], page.RecentSources);
        Assert.Equal("Win11", page.SourceName);
        Assert.Equal("Dossier de support", page.KindText);
        Assert.Equal(Media, page.MediaText);
        Assert.StartsWith(Wim + " — ", page.InstallImageText, StringComparison.Ordinal);
        Assert.Contains("boot.wim", page.BootImageText);
        Assert.Contains($"Source chargée : {Media} (3 éditions).", bench.LogText);
        Assert.Empty(page.Notices);
        Assert.False(page.IsWorking);
        Assert.False(bench.Host.Get<BusyService>().IsBusy);

        var row = page.Editions[^1];
        Assert.Equal((6, "Windows 11 Professionnel", "Professional", "x64", "26100.1742", "fr-FR", "15,8 Go"),
            (row.Index, row.Name, row.EditionId, row.Architecture, row.Build, row.Languages, row.Size));
        Assert.Same(row, page.SelectedEdition);
    }

    [Fact]
    public async Task ChoosesAnIso()
    {
        using var bench = new SourceTestBench().AddIso();
        bench.Inputs.AddBytes(SourceTestBench.IsoFile, new byte[3 * 1024 * 1024]);
        bench.Dialogs.FilesToOpen.Enqueue(SourceTestBench.IsoFile);
        var page = bench.Host.Get<SourceViewModel>();

        await page.ChooseIsoCommand.ExecuteAsync(null);

        Assert.Equal(SourceTestBench.IsoFile, bench.Session.SourcePath);
        Assert.Equal("Image disque (ISO) — 3 Mo", page.TotalSizeText);
        Assert.Equal(@"E:\ (CCCOMA_X64FRE_FR-FR_DV9)", page.MediaText);
        Assert.False(page.CanAllowChanges);
        Assert.Contains("ISO", page.ChangesHint);
    }

    [Fact]
    public async Task ChoosesAFolderOrASingleImage()
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = bench.Host.Get<SourceViewModel>();

        bench.Dialogs.FoldersToOpen.Enqueue(Media + @"\sources");
        await page.ChooseFolderCommand.ExecuteAsync(null);
        Assert.Equal(Media, bench.Session.SourcePath);

        bench.Dialogs.FilesToOpen.Enqueue(Wim);
        await page.ChooseImageCommand.ExecuteAsync(null);
        Assert.Equal(Wim, bench.Session.SourcePath);
        Assert.Null(bench.Session.MediaRoot);
        Assert.Equal("Image WIM seule", page.KindText);
        Assert.StartsWith("Sans objet", page.BootImageText, StringComparison.Ordinal);
        Assert.Contains(page.Notices, n => n.Severity == IssueSeverity.Info && n.Text.Contains(Media, StringComparison.Ordinal));

        // Boîte de dialogue annulée : rien ne change.
        await page.ChooseIsoCommand.ExecuteAsync(null);
        Assert.Equal(Wim, bench.Session.SourcePath);
    }

    [Fact]
    public async Task CheckedEditionsAreTheOnesToProcess()
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = await LoadedAsync(bench);
        Assert.Contains("« Windows 11 Professionnel »", page.SelectionText);

        page.Editions[2].IsChecked = true;
        page.Editions[0].IsChecked = true;

        Assert.Equal([1, 6], bench.Session.SelectedIndexes);
        Assert.Contains("2 éditions", page.SelectionText);

        page.Editions[2].IsChecked = false;
        Assert.Equal([1], bench.Session.SelectedIndexes);
        Assert.Contains("Une édition sera traitée : Windows 11 Famille.", page.SelectionText);

        page.CheckAllCommand.Execute(null);
        Assert.Equal([1, 5, 6], bench.Session.SelectedIndexes);

        page.UncheckAllCommand.Execute(null);
        Assert.Empty(bench.Session.SelectedIndexes);
        Assert.All(page.Editions, r => Assert.False(r.IsChecked));

        // Modification faite ailleurs : les cases suivent.
        bench.Session.SelectedIndexes.Add(5);
        Assert.True(page.Editions[1].IsChecked);
    }

    [Fact]
    public async Task SelectedRowIsTheCurrentEdition()
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = await LoadedAsync(bench);

        page.SelectedEdition = page.Editions[1];
        Assert.Equal("Enterprise", bench.Session.SelectedEdition?.EditionId);
        Assert.Equal("Monter « Windows 11 Entreprise »", page.MountButtonText);

        // La grille perd sa sélection pendant une mise à jour : l'édition de la session est conservée.
        page.SelectedEdition = null;
        Assert.Same(page.Editions[1], page.SelectedEdition);
    }

    [Fact]
    public async Task MountsTheSelectedEditionReadOnlyThenUnmounts()
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = await LoadedAsync(bench);

        await page.MountCommand.ExecuteAsync(null);

        Assert.Equal([$"Mount {Wim} 6 {Browse} readOnly=True"], bench.DismCalls("Mount "));
        Assert.True(page.IsMounted);
        Assert.Equal("Windows 11 Professionnel", page.MountedTitle);
        Assert.Equal("Lecture seule", page.MountedModeText);
        Assert.True(page.SelectedEdition?.IsMounted);
        Assert.False(page.CanOfferMount);
        Assert.False(page.MountCommand.CanExecute(null));
        Assert.False(page.SaveAndUnmountCommand.CanExecute(null));
        Assert.Empty(bench.Dialogs.Messages);

        page.OpenMountDirectoryCommand.Execute(null);
        Assert.Equal(["dossier " + Browse], bench.Shell.Calls);

        await page.UnmountCommand.ExecuteAsync(null);

        Assert.Equal([$"Unmount {Browse} commit=False"], bench.DismCalls("Unmount "));
        Assert.False(page.IsMounted);
        Assert.True(page.CanOfferMount);
        Assert.Empty(bench.Dialogs.Messages);
        Assert.Equal(2, bench.ContentsChangedCount);
    }

    [Fact]
    public async Task ChangesCanBeSavedOnlyAfterConfirmation()
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = await LoadedAsync(bench);
        Assert.True(page.CanAllowChanges);
        page.AllowChanges = true;
        await page.MountCommand.ExecuteAsync(null);
        Assert.Contains($"Mount {Wim} 6 {Browse} readOnly=False", bench.Dism.Calls);
        Assert.True(page.CanSaveChanges);

        bench.Dialogs.ConfirmAnswer = false;
        await page.SaveAndUnmountCommand.ExecuteAsync(null);
        await page.UnmountCommand.ExecuteAsync(null);
        Assert.Empty(bench.DismCalls("Unmount "));
        Assert.Equal(["Enregistrer dans l'image d'origine", "Démonter sans enregistrer"], bench.Dialogs.Messages.Select(m => m.Title));
        Assert.Contains(Wim, bench.Dialogs.Messages[0].Message);

        bench.Dialogs.ConfirmAnswer = true;
        await page.SaveAndUnmountCommand.ExecuteAsync(null);
        Assert.Equal([$"Unmount {Browse} commit=True"], bench.DismCalls("Unmount "));
        Assert.False(page.IsMounted);
    }

    [Fact]
    public async Task ReadOnlyPreferenceDisablesChanges()
    {
        using var bench = new SourceTestBench().AddMedia();
        bench.Session.Settings.ReadOnlyBrowse = true;
        var page = await LoadedAsync(bench);

        Assert.False(page.CanAllowChanges);
        Assert.Contains("préférence", page.ChangesHint);
        page.AllowChanges = true;
        await page.MountCommand.ExecuteAsync(null);

        Assert.Contains($"Mount {Wim} 6 {Browse} readOnly=True", bench.Dism.Calls);
    }

    [Fact]
    public async Task EsdIsExportedAfterExplainingTheCost()
    {
        using var bench = new SourceTestBench().AddMedia(installName: "install.esd");
        var page = await LoadedAsync(bench);
        Assert.Contains(page.Notices, n => n.Text.Contains("ESD", StringComparison.Ordinal));
        Assert.False(page.CanAllowChanges);

        bench.Dialogs.ConfirmAnswer = false;
        await page.MountCommand.ExecuteAsync(null);
        Assert.Empty(bench.DismCalls("Run "));
        var question = Assert.Single(bench.Dialogs.Messages).Message;
        Assert.Contains("install.esd ne peut pas être monté directement", question);
        Assert.Contains(SourceTestBench.TemporaryDirectory + " (200 Go libres)", question);
        Assert.Contains("Prévoyez jusqu'à 15,8 Go", question);

        bench.Dialogs.ConfirmAnswer = true;
        await page.MountCommand.ExecuteAsync(null);
        Assert.Single(bench.DismCalls("Run /Export-Image"));
        Assert.Contains("WIM temporaire", page.MountedModeText);
        Assert.True(page.Editions[^1].IsMounted);
        Assert.False(page.CanOfferMount);
    }

    [Fact]
    public async Task MountingAnotherEditionReplacesTheCurrentOne()
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = await LoadedAsync(bench);
        await page.MountCommand.ExecuteAsync(null);
        page.SelectedEdition = page.Editions[0];
        Assert.Equal("Monter « Windows 11 Famille » à la place", page.MountButtonText);

        bench.Dialogs.ConfirmAnswer = false;
        await page.MountCommand.ExecuteAsync(null);
        Assert.Equal(6, bench.Session.Mounted?.Index);

        bench.Dialogs.ConfirmAnswer = true;
        await page.MountCommand.ExecuteAsync(null);
        Assert.Equal(1, bench.Session.Mounted?.Index);
        Assert.Equal([$"Unmount {Browse} commit=False"], bench.DismCalls("Unmount "));
        Assert.Equal([true, false, false], page.Editions.Select(r => r.IsMounted));
    }

    [Fact]
    public async Task ChangingTheSourceUnmountsFirst()
    {
        const string Other = @"D:\Support\Win10";
        using var bench = new SourceTestBench().AddMedia().AddMedia(Other);
        var page = await LoadedAsync(bench);
        await page.MountCommand.ExecuteAsync(null);

        bench.Dialogs.ConfirmAnswer = false;
        page.PathInput = Other;
        await page.LoadCommand.ExecuteAsync(null);
        Assert.Equal(Media, bench.Session.SourcePath);
        Assert.True(page.IsMounted);

        bench.Dialogs.ConfirmAnswer = true;
        await page.LoadCommand.ExecuteAsync(null);
        Assert.Equal(Other, bench.Session.SourcePath);
        Assert.False(page.IsMounted);
        Assert.Equal([Other, Media], page.RecentSources);

        // Relire la même source ne touche pas à l'image montée.
        await page.MountCommand.ExecuteAsync(null);
        bench.Dialogs.Messages.Clear();
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.True(page.IsMounted);
        Assert.Empty(bench.Dialogs.Messages);
    }

    [Fact]
    public async Task ClosingTheSourceEmptiesThePage()
    {
        using var bench = new SourceTestBench().AddIso();
        var page = await LoadedAsync(bench, SourceTestBench.IsoFile);

        await page.CloseSourceCommand.ExecuteAsync(null);

        Assert.True(page.HasNoSource);
        Assert.Empty(page.Editions);
        Assert.Equal(string.Empty, page.PathInput);
        Assert.Equal(1, bench.CountDismounts());
        Assert.False(page.CloseSourceCommand.CanExecute(null));
    }

    [Fact]
    public async Task DismErrorIsExplainedAndThePreviousSourceKept()
    {
        using var bench = new SourceTestBench().AddMedia().AddMedia(@"D:\Support\Win10");
        var page = await LoadedAsync(bench);
        bench.Dism.FailNext = new DismException("Données non valides.", 13, "0x8007000d", string.Empty, "Le fichier est incomplet ou endommagé.");

        page.PathInput = @"D:\Support\Win10";
        await page.LoadCommand.ExecuteAsync(null);

        var (kind, title, message) = Assert.Single(bench.Dialogs.Messages);
        Assert.Equal(("error", "Charger la source"), (kind, title));
        Assert.Contains("Données non valides.", message);
        Assert.Contains("Le fichier est incomplet ou endommagé.", message);
        Assert.Contains("Charger la source :", bench.LogText);
        Assert.Equal(Media, bench.Session.SourcePath);
        Assert.False(page.IsWorking);
        Assert.True(page.LoadCommand.CanExecute(null));
    }

    [Fact]
    public async Task LoadingCanBeCancelled()
    {
        using var bench = new SourceTestBench().AddMedia();
        bench.Dism.Delay = TimeSpan.FromMinutes(5);
        var page = bench.Host.Get<SourceViewModel>();
        page.PathInput = Media;

        var loading = page.LoadCommand.ExecuteAsync(null);
        Assert.True(page.IsWorking);
        Assert.True(bench.Host.Get<BusyService>().IsBusy);
        Assert.False(page.ChooseIsoCommand.CanExecute(null));
        Assert.False(page.MountCommand.CanExecute(null));
        Assert.True(page.CancelCommand.CanExecute(null));

        page.CancelCommand.Execute(null);
        Assert.False(page.CancelCommand.CanExecute(null));
        await loading;

        Assert.False(page.IsWorking);
        Assert.Null(page.ProgressText);
        Assert.Empty(bench.Dialogs.Messages);
        Assert.Contains("Charger la source : opération annulée.", bench.LogText);
        Assert.Null(bench.Session.SourcePath);
        Assert.True(page.LoadCommand.CanExecute(null));
    }

    [Fact]
    public async Task MountCannotBeCancelledOnceStarted()
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = await LoadedAsync(bench);
        var cancellable = new List<(string? Text, bool CanCancel)>();
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(page.ProgressPercent) && page.IsWorking)
            {
                cancellable.Add((page.ProgressText, page.CanCancel));
            }
        };
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(page.CanCancel) && page.IsWorking)
            {
                cancellable.Add((page.ProgressText, page.CanCancel));
            }
        };

        await page.MountCommand.ExecuteAsync(null);

        Assert.Contains(cancellable, c => c is { Text: "Montage de « Windows 11 Professionnel »…", CanCancel: false });
        Assert.False(page.CanCancel);
    }

    [Theory]
    [InlineData(false, false, "Windows")]
    [InlineData(true, false, "administrateur")]
    public async Task ExplainsWhatTheMachineLacks(bool isWindows, bool isElevated, string expected)
    {
        using var bench = new SourceTestBench().AddMedia();
        bench.Machine.IsWindows = isWindows;
        bench.Machine.IsElevated = isElevated;
        var page = bench.Host.Get<SourceViewModel>();

        Assert.Contains(expected, page.HostWarning);
        Assert.Equal(isWindows, page.NeedsElevation);
        page.PathInput = Media;
        await page.LoadCommand.ExecuteAsync(null);

        Assert.Equal("warning", Assert.Single(bench.Dialogs.Messages).Kind);
        Assert.Empty(bench.Dism.Calls);
        Assert.False(page.MountCommand.CanExecute(null));
    }

    [Fact]
    public async Task MissingRecentSourceCanBeForgotten()
    {
        const string Gone = @"D:\ISO\Disparu.iso";
        using var bench = new SourceTestBench();
        bench.Session.Settings.RecentSources.Add(Gone);
        var page = bench.Host.Get<SourceViewModel>();
        page.PathInput = Gone;

        bench.Dialogs.ConfirmAnswer = false;
        await page.LoadCommand.ExecuteAsync(null);
        Assert.Equal([Gone], page.RecentSources);
        Assert.Equal(["error", "confirm"], bench.Dialogs.Messages.Select(m => m.Kind));

        bench.Dialogs.ConfirmAnswer = true;
        await page.LoadCommand.ExecuteAsync(null);
        Assert.Empty(page.RecentSources);
        Assert.Equal(Gone, page.PathInput);
    }

    [Fact]
    public async Task DroppedFilesAreLoadedAndPresetsOpened()
    {
        const string Split = @"D:\Images\install.swm";
        using var bench = new SourceTestBench();
        bench.Files.AddFile(Split).AddFile(@"D:\Images\install2.swm");
        bench.Dism.Images[Split] = SourceTestBench.FrenchEditions();
        var opened = new List<string>();
        bench.Host.Messenger.Register<OpenPresetRequest>(this, (_, m) => opened.Add(m.Path));
        var page = bench.Host.Get<SourceViewModel>();

        await page.DropAsync([@"D:\Images\install2.swm", Split]);
        Assert.Equal(Split, bench.Session.SourcePath);
        Assert.Contains("2 fichiers", page.InstallImageText);

        await page.DropAsync([@"D:\Presets\poste.ntlike.json"]);
        Assert.Contains(@"D:\Presets\poste.ntlike.json", opened);
        Assert.Equal(Split, bench.Session.SourcePath);

        using (bench.Host.Get<BusyService>().Begin("Autre opération"))
        {
            await page.DropAsync([Media]);
        }

        Assert.Equal(Split, bench.Session.SourcePath);
    }

    [Fact]
    public async Task CommandsWaitForOtherOperations()
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = await LoadedAsync(bench);
        IRelayCommand[] commands = [page.LoadCommand, page.ChooseIsoCommand, page.RefreshCommand, page.CloseSourceCommand, page.MountCommand];
        Assert.All(commands, c => Assert.True(c.CanExecute(null)));

        var notified = 0;
        page.MountCommand.CanExecuteChanged += (_, _) => notified++;
        using (bench.Host.Get<BusyService>().Begin("Application du preset"))
        {
            Assert.All(commands, c => Assert.False(c.CanExecute(null)));
            Assert.True(notified > 0);
        }

        Assert.All(commands, c => Assert.True(c.CanExecute(null)));
    }

    [Fact]
    public async Task OpensTheSourceFolder()
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = await LoadedAsync(bench);
        page.ShowSourceCommand.Execute(null);

        page.PathInput = Wim;
        await page.LoadCommand.ExecuteAsync(null);
        page.ShowSourceCommand.Execute(null);
        Assert.Equal(["dossier " + Media, "fichier " + Wim], bench.Shell.Calls);

        bench.Shell.Failure = "Impossible d'ouvrir le dossier.";
        page.ShowSourceCommand.Execute(null);
        Assert.Equal("Impossible d'ouvrir le dossier.", Assert.Single(bench.Dialogs.Messages).Message);
    }

    [Fact]
    public async Task LastSourceIsProposedWithoutBeingLoaded()
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = bench.Host.Get<SourceViewModel>();
        bench.Session.Settings.LastSourcePath = Media;
        bench.Session.Settings.RecentSources.Add(Media);

        await page.OnActivatedAsync();

        Assert.Equal(Media, page.PathInput);
        Assert.Equal([Media], page.RecentSources);
        Assert.Null(bench.Session.SourcePath);
        Assert.Empty(bench.Dism.Calls);
        Assert.True(page.LoadCommand.CanExecute(null));
    }

    [Fact]
    public void FollowsASourceSetElsewhere()
    {
        using var bench = new SourceTestBench();
        var page = bench.Host.Get<SourceViewModel>();
        bench.Files.AddFile(Media + @"\sources\boot.wim");

        bench.Session.SourcePath = Media;
        bench.Session.MediaRoot = Media;
        bench.Session.InstallImagePath = Wim;
        foreach (var edition in SourceTestBench.FrenchEditions())
        {
            bench.Session.Editions.Add(edition);
        }

        bench.Session.SelectedEdition = bench.Session.Editions[0];
        bench.Session.Mounted = new MountedImageState(Wim, 1, Browse, ReadOnly: true, bench.Session.Editions[0]);

        Assert.Equal(Media, page.PathInput);
        Assert.Equal("Dossier de support", page.KindText);
        Assert.StartsWith("Présente", page.BootImageText, StringComparison.Ordinal);
        Assert.Equal(3, page.Editions.Count);
        Assert.True(page.Editions[0].IsMounted);
        Assert.Same(page.Editions[0], page.SelectedEdition);
    }

    [Fact]
    public void WorkspaceButtonNavigates()
    {
        using var bench = new SourceTestBench();
        var target = string.Empty;
        bench.Host.Messenger.Register<NavigateToPageNamedRequest>(this, (_, m) => target = m.PageTypeName);

        bench.Host.Get<SourceViewModel>().GoToWorkspaceCommand.Execute(null);

        Assert.Equal(nameof(WorkspaceViewModel), target);
    }
}
