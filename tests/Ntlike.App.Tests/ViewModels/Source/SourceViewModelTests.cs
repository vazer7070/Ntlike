using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Conversion;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Registry;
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
        Assert.False(page.HasSource);
        Assert.False(page.LoadCommand.CanExecute(null));
        Assert.False(page.RefreshCommand.CanExecute(null));
        Assert.False(page.MountCommand.CanExecute(null));
        Assert.True(page.ChooseFileCommand.CanExecute(null));
    }

    [Fact]
    public void EditionMenu_OpensTheConversionWithItsChange() => UiThread.Run(async () =>
    {
        var dialog = new RecordingConversionDialog();
        using var bench = new SourceTestBench(services => services.AddSingleton<IConversionDialog>(dialog)).AddMedia();
        var page = bench.Host.Get<SourceViewModel>();

        // Sans image ouverte, la fenêtre s'ouvre vide.
        page.ConvertCommand.Execute(null);
        Assert.Empty(dialog.Starts[0].Sources);
        Assert.False(page.DeleteEditionCommand.CanExecute(null));

        page = await LoadedAsync(bench);
        var row = page.Editions[1];
        page.ConvertCommand.Execute(null);
        page.ConvertEditionCommand.Execute(row);
        page.EditEditionCommand.Execute(row);
        page.DuplicateEditionCommand.Execute(row);
        page.DeleteEditionCommand.Execute(row);

        Assert.All(dialog.Starts.Skip(1), s => Assert.Equal([Media], s.Sources));
        Assert.Equal(
            [(null, EditionChange.None), (row.Index, EditionChange.None), (row.Index, EditionChange.Rename), (row.Index, EditionChange.Duplicate), (row.Index, EditionChange.Delete)],
            dialog.Starts.Skip(1).Select(s => (s.Edition, s.Change)));
    });

    [Fact]
    public void ReplacedImage_IsReadAgain_AndKeepsItsChoices() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = await LoadedAsync(bench);
        page.Editions[^1].IsChecked = true;
        bench.Dism.Images[Wim] = [SourceTestBench.Edition(1, "Atelier", "Professional")];

        // Une autre image ne concerne pas la page.
        bench.Host.Messenger.Send(new ImageReplacedMessage(@"D:\Autre\install.wim", new Dictionary<int, int>()));
        Assert.Equal(3, page.Editions.Count);

        bench.Host.Messenger.Send(new ImageReplacedMessage(Media, new Dictionary<int, int> { [6] = 1 }));
        while (page.Operation.IsRunning)
        {
            await Task.Yield();
        }

        Assert.Equal((1, "Atelier"), (Assert.Single(page.Editions).Index, page.SelectedEdition?.Name));
        Assert.Equal([1], bench.Session.SelectedIndexes);
    });

    [Fact]
    public void LoadsAPastedPathAndDescribesTheMedia() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();

        var page = await LoadedAsync(bench, $" \"{Media}\\\" ");

        Assert.Equal(Media, bench.Session.SourcePath);
        Assert.Equal(Media, page.PathInput);
        Assert.Equal([Media], page.RecentSources);
        Assert.Equal("Win11", page.SourceName);
        Assert.Equal("Dossier", page.KindText);
        Assert.Equal(Media, page.MediaText);
        Assert.StartsWith(Wim + " — ", page.InstallImageText, StringComparison.Ordinal);
        Assert.Contains($"Image ouverte : {Media} (3 éditions).", bench.LogText);
        Assert.Empty(page.Notices);
        Assert.False(page.Operation.IsRunning);
        Assert.False(bench.Host.Get<BusyService>().IsBusy);

        var row = page.Editions[^1];
        Assert.Equal((6, "Windows 11 Professionnel", "Professional", "x64", "26100.1742", "fr-FR", "15,8 Go"),
            (row.Index, row.Name, row.EditionId, row.Architecture, row.Build, row.Languages, row.Size));
        Assert.Equal(("24H2 à 26H2 (26100.1742)", "Windows 11 24H2 à 26H2"), (row.Version, row.ReleaseName));
        Assert.Same(row, page.SelectedEdition);
    });

    [Fact]
    public void ChoosesAnIso() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddIso();
        bench.Inputs.AddBytes(SourceTestBench.IsoFile, new byte[3 * 1024 * 1024]);
        bench.Dialogs.FilesToOpen.Enqueue(SourceTestBench.IsoFile);
        var page = bench.Host.Get<SourceViewModel>();

        await page.ChooseFileCommand.ExecuteAsync(null);

        Assert.Equal(SourceTestBench.IsoFile, bench.Session.SourcePath);
        Assert.Equal("ISO — 3 Mo", page.TotalSizeText);
        Assert.Equal(@"E:\ (CCCOMA_X64FRE_FR-FR_DV9)", page.MediaText);
        Assert.False(page.CanAllowChanges);
        Assert.Contains("ISO", page.ChangesHint);
    });

    [Fact]
    public void ChoosesAFolderOrASingleImage() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = bench.Host.Get<SourceViewModel>();

        bench.Dialogs.FoldersToOpen.Enqueue(Media + @"\sources");
        await page.ChooseFolderCommand.ExecuteAsync(null);
        Assert.Equal(Media, bench.Session.SourcePath);

        bench.Dialogs.FilesToOpen.Enqueue(Wim);
        await page.ChooseFileCommand.ExecuteAsync(null);
        Assert.Equal(Wim, bench.Session.SourcePath);
        Assert.Null(bench.Session.MediaRoot);
        Assert.Equal("WIM", page.KindText);
        Assert.Null(page.MediaText);
        Assert.Empty(page.Notices);
        Assert.Equal(Media, page.ContainingMedia);

        // Boîte de dialogue annulée : rien ne change.
        await page.ChooseFileCommand.ExecuteAsync(null);
        Assert.Equal(Wim, bench.Session.SourcePath);

        await page.OpenPathCommand.ExecuteAsync(page.ContainingMedia);
        Assert.Equal(Media, bench.Session.SourcePath);
        Assert.Null(page.ContainingMedia);
    });

    [Fact]
    public void CheckedEditionsAreTheOnesToProcess() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = await LoadedAsync(bench);
        Assert.Equal("À traiter : Windows 11 Professionnel", page.SelectionText);

        page.Editions[2].IsChecked = true;
        page.Editions[0].IsChecked = true;

        Assert.Equal([1, 6], bench.Session.SelectedIndexes);
        Assert.Contains("2 éditions", page.SelectionText);

        page.Editions[2].IsChecked = false;
        Assert.Equal([1], bench.Session.SelectedIndexes);
        Assert.Contains("À traiter : Windows 11 Famille", page.SelectionText);

        page.CheckAllCommand.Execute(null);
        Assert.Equal([1, 5, 6], bench.Session.SelectedIndexes);

        page.UncheckAllCommand.Execute(null);
        Assert.Empty(bench.Session.SelectedIndexes);
        Assert.All(page.Editions, r => Assert.False(r.IsChecked));

        // Modification faite ailleurs : les cases suivent.
        bench.Session.SelectedIndexes.Add(5);
        Assert.True(page.Editions[1].IsChecked);
    });

    [Fact]
    public void SelectedRowIsTheCurrentEdition() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = await LoadedAsync(bench);

        page.SelectedEdition = page.Editions[1];
        Assert.Equal("Enterprise", bench.Session.SelectedEdition?.EditionId);
        Assert.Equal("Monter « Windows 11 Entreprise »", page.MountButtonText);

        // La grille perd sa sélection pendant une mise à jour : l'édition de la session est conservée.
        page.SelectedEdition = null;
        Assert.Same(page.Editions[1], page.SelectedEdition);
    });

    [Fact]
    public void MountsTheSelectedEditionReadOnlyThenUnmounts() => UiThread.Run(async () =>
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
    });

    /// <summary>Le fichier d'un support 25H2 dit 26100 : la version n'est affirmée qu'une fois le registre de l'image lu.</summary>
    [Fact]
    public void MountingTellsTheVersionThatTheFileDoesNot() => UiThread.Run(async () =>
    {
        var inventory = new FakeImageInventory().AddKey(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", new OfflineRegistryValue("CurrentBuildNumber", RegistryValueType.String, "26200"));
        using var bench = new SourceTestBench(s => s.AddSingleton<IImageInventory>(inventory)).AddMedia();
        var page = await LoadedAsync(bench);
        Assert.Equal("Windows 11 24H2 à 26H2", page.SelectedEdition!.ReleaseName);

        await page.MountCommand.ExecuteAsync(null);
        Assert.Equal(("25H2 (26200.1742)", "Windows 11 25H2"), (page.SelectedEdition!.Version, page.SelectedEdition.ReleaseName));
        Assert.Equal((26100, 26200), (bench.Session.Mounted!.Info!.Build, bench.Session.Mounted.Info.InstalledBuild));
        Assert.Same(bench.Session.Mounted.Info, bench.Session.SelectedEdition);

        // Relire la source ne l'oublie pas ; les autres éditions du même fichier restent incertaines.
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("25H2 (26200.1742)", page.SelectedEdition!.Version);
        Assert.Equal("24H2 à 26H2 (26100.1742)", page.Editions[0].Version);
    });

    [Fact]
    public void ChangesCanBeSavedOnlyAfterConfirmation() => UiThread.Run(async () =>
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
        Assert.Equal(["Enregistrer et démonter", "Démonter"], bench.Dialogs.Messages.Select(m => m.Title));
        Assert.Contains(Wim, bench.Dialogs.Messages[0].Message);

        bench.Dialogs.ConfirmAnswer = true;
        await page.SaveAndUnmountCommand.ExecuteAsync(null);
        Assert.Equal([$"Unmount {Browse} commit=True"], bench.DismCalls("Unmount "));
        Assert.False(page.IsMounted);
    });

    [Fact]
    public void ReadOnlyPreferenceDisablesChanges() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        bench.Session.Settings.ReadOnlyBrowse = true;
        var page = await LoadedAsync(bench);

        Assert.False(page.CanAllowChanges);
        Assert.Contains("lecture seule", page.ChangesHint);
        page.AllowChanges = true;
        await page.MountCommand.ExecuteAsync(null);

        Assert.Contains($"Mount {Wim} 6 {Browse} readOnly=True", bench.Dism.Calls);
    });

    [Fact]
    public void EsdIsExportedAndTheQuestionIsAskedOnlyWithoutSpace() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia(installName: "install.esd");
        var page = await LoadedAsync(bench);
        Assert.Empty(page.Notices);
        Assert.False(page.CanAllowChanges);

        bench.Drives.Add('C', freeGigabytes: 5);
        bench.Dialogs.ConfirmAnswer = false;
        await page.MountCommand.ExecuteAsync(null);
        Assert.Empty(bench.DismCalls("Run "));
        var question = Assert.Single(bench.Dialogs.Messages).Message;
        Assert.Contains("15,8 Go, 5 Go libres", question);

        bench.Drives.Add('C');
        bench.Dialogs.Messages.Clear();
        await page.MountCommand.ExecuteAsync(null);
        Assert.Empty(bench.Dialogs.Messages);
        Assert.Single(bench.DismCalls("Run /Export-Image"));
        Assert.Equal("Lecture seule", page.MountedModeText);
        Assert.True(page.Editions[^1].IsMounted);
        Assert.False(page.CanOfferMount);
    });

    [Fact]
    public void MountingAnotherEditionReplacesTheCurrentOne() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = await LoadedAsync(bench);
        page.AllowChanges = true;
        await page.MountCommand.ExecuteAsync(null);
        page.SelectedEdition = page.Editions[0];
        Assert.Equal("Monter « Windows 11 Famille »", page.MountButtonText);

        bench.Dialogs.ConfirmAnswer = false;
        await page.MountCommand.ExecuteAsync(null);
        Assert.Equal(6, bench.Session.Mounted?.Index);

        bench.Dialogs.ConfirmAnswer = true;
        await page.MountCommand.ExecuteAsync(null);
        Assert.Equal(1, bench.Session.Mounted?.Index);
        Assert.Equal([$"Unmount {Browse} commit=False"], bench.DismCalls("Unmount "));
        Assert.Equal([true, false, false], page.Editions.Select(r => r.IsMounted));
    });

    [Fact]
    public void ChangingTheSourceUnmountsFirst() => UiThread.Run(async () =>
    {
        const string Other = @"D:\Support\Win10";
        using var bench = new SourceTestBench().AddMedia().AddMedia(Other);
        var page = await LoadedAsync(bench);
        page.AllowChanges = true;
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
    });

    [Fact]
    public void ClosingTheSourceEmptiesThePage() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddIso();
        var page = await LoadedAsync(bench, SourceTestBench.IsoFile);

        await page.CloseSourceCommand.ExecuteAsync(null);

        Assert.False(page.HasSource);
        Assert.Empty(page.Editions);
        Assert.Equal(string.Empty, page.PathInput);
        Assert.Equal(1, bench.CountDismounts());
        Assert.False(page.CloseSourceCommand.CanExecute(null));
    });

    [Fact]
    public void DismErrorIsExplainedAndThePreviousSourceKept() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia().AddMedia(@"D:\Support\Win10");
        var page = await LoadedAsync(bench);
        bench.Dism.FailNext = new DismException("Données non valides.", 13, "0x8007000d", string.Empty, "Le fichier est incomplet ou endommagé.");

        page.PathInput = @"D:\Support\Win10";
        await page.LoadCommand.ExecuteAsync(null);

        var (kind, title, message) = Assert.Single(bench.Dialogs.Messages);
        Assert.Equal(("error", "Ouvrir une image"), (kind, title));
        Assert.Contains("Données non valides.", message);
        Assert.Contains("Le fichier est incomplet ou endommagé.", message);
        Assert.Contains("Ouvrir une image :", bench.LogText);
        Assert.Equal(Media, bench.Session.SourcePath);
        Assert.False(page.Operation.IsRunning);
        Assert.True(page.LoadCommand.CanExecute(null));
    });

    [Fact]
    public void LoadingCanBeCancelled() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        bench.Dism.Delay = TimeSpan.FromMinutes(5);
        var page = bench.Host.Get<SourceViewModel>();
        page.PathInput = Media;

        var loading = page.LoadCommand.ExecuteAsync(null);
        Assert.True(page.Operation.IsRunning);
        Assert.True(bench.Host.Get<BusyService>().IsBusy);
        Assert.False(page.ChooseFileCommand.CanExecute(null));
        Assert.False(page.MountCommand.CanExecute(null));
        Assert.True(page.Operation.CancelCommand.CanExecute(null));

        page.Operation.CancelCommand.Execute(null);
        Assert.False(page.Operation.CancelCommand.CanExecute(null));
        await loading;

        Assert.False(page.Operation.IsRunning);
        Assert.Null(page.Operation.Text);
        Assert.Empty(bench.Dialogs.Messages);
        Assert.Contains("Ouvrir une image : opération annulée.", bench.LogText);
        Assert.Null(bench.Session.SourcePath);
        Assert.True(page.LoadCommand.CanExecute(null));
    });

    [Fact]
    public void MountCannotBeCancelledOnceStarted() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = await LoadedAsync(bench);
        var cancellable = new List<(string? Text, bool CanCancel)>();
        page.Operation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PageOperation.CanCancel) && page.Operation.IsRunning)
            {
                cancellable.Add((page.Operation.Text, page.Operation.CanCancel));
            }
        };

        await page.MountCommand.ExecuteAsync(null);

        Assert.Contains(cancellable, c => c is { Text: "Montage de « Windows 11 Professionnel »…", CanCancel: false });
        Assert.False(page.Operation.CanCancel);
    });

    [Theory]
    [InlineData(false, false, "Windows")]
    [InlineData(true, false, "administrateur")]
    public void ExplainsWhatTheMachineLacks(bool isWindows, bool isElevated, string expected) => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        bench.Machine.IsWindows = isWindows;
        bench.Machine.IsElevated = isElevated;
        bench.Tools.Elevation = new ElevationReport(isElevated, true, string.Empty);
        var page = bench.Host.Get<SourceViewModel>();

        Assert.Contains(expected, page.HostWarning);
        Assert.Equal(isWindows, page.CanRestartElevated);
        page.PathInput = Media;
        await page.LoadCommand.ExecuteAsync(null);

        Assert.Equal("warning", Assert.Single(bench.Dialogs.Messages).Kind);
        Assert.Empty(bench.Dism.Calls);
        Assert.False(page.MountCommand.CanExecute(null));
    });

    [Fact]
    public void MissingRecentSourceCanBeForgotten() => UiThread.Run(async () =>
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
    });

    [Fact]
    public void DroppedFilesAreLoadedAndPresetsOpened() => UiThread.Run(async () =>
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
    });

    [Fact]
    public void CommandsWaitForOtherOperations() => UiThread.Run(async () =>
    {
        using var bench = new SourceTestBench().AddMedia();
        var page = await LoadedAsync(bench);
        IRelayCommand[] commands = [page.LoadCommand, page.ChooseFileCommand, page.RefreshCommand, page.CloseSourceCommand, page.MountCommand];
        Assert.All(commands, c => Assert.True(c.CanExecute(null)));

        var notified = 0;
        page.MountCommand.CanExecuteChanged += (_, _) => notified++;
        using (bench.Host.Get<BusyService>().Begin("Application du preset"))
        {
            Assert.All(commands, c => Assert.False(c.CanExecute(null)));
            Assert.True(notified > 0);
        }

        Assert.All(commands, c => Assert.True(c.CanExecute(null)));
    });

    [Fact]
    public void OpensTheSourceFolder() => UiThread.Run(async () =>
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
    });

    [Fact]
    public void LastSourceIsProposedWithoutBeingLoaded() => UiThread.Run(async () =>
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
    });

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
        Assert.Equal("Dossier", page.KindText);
        Assert.Equal(3, page.Editions.Count);
        Assert.True(page.Editions[0].IsMounted);
        Assert.Same(page.Editions[0], page.SelectedEdition);
    }

    [Fact]
    public void RestartsWithTheRightsItNeeds()
    {
        using var bench = new SourceTestBench();
        bench.Session.MarkDirty();
        var page = bench.Host.Get<SourceViewModel>();

        bench.Dialogs.ConfirmAnswer = false;
        page.RestartElevatedCommand.Execute(null);
        Assert.Equal(0, bench.Tools.Restarts);

        bench.Dialogs.ConfirmAnswer = true;
        page.RestartElevatedCommand.Execute(null);
        Assert.Equal(1, bench.Tools.Restarts);
        Assert.False(bench.Session.IsDirty);
    }

    [Fact]
    public void DownloadLeadsToItsPage()
    {
        using var bench = new SourceTestBench();
        var target = string.Empty;
        bench.Host.Messenger.Register<NavigateToPageNamedRequest>(this, (_, m) => target = m.PageTypeName);

        bench.Host.Get<SourceViewModel>().DownloadCommand.Execute(null);

        Assert.Equal("DownloadViewModel", target);
    }

    [Theory]
    [InlineData("Server", "ServerStandard", 26100, "2025")]
    [InlineData("Client", "Professional", 19045, "22H2")]
    [InlineData("Client", "Professional", 99999, null)]
    public void TheVersionIsNamed(string type, string edition, int build, string? expected)
    {
        var info = SourceTestBench.Edition(1, "A", edition, build: build);
        info.InstallationType = type;
        var row = new EditionRowViewModel(info, isChecked: false, (_, _) => { });

        Assert.Equal(expected is null ? $"{build}.1742" : $"{expected} ({build}.1742)", row.Version);
        Assert.Equal(expected is null, row.ReleaseName is null);
    }

    private sealed class RecordingConversionDialog : IConversionDialog
    {
        public List<ConversionStart> Starts { get; } = [];

        public void Show(ConversionStart start) => Starts.Add(start);
    }
}
