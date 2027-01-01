using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Remove;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.Tests.ViewModels.Registry;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Remove;
using Ntlike.Core.Execution;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Remove;

public class FilesViewModelTests
{
    private const string Wallpaper = @"Windows\Web\Wallpaper";

    private static readonly FakeFileSystem NoFiles = new();

    private static RemoveTestImage CreateImage(IFileSystem? files = null, bool mounted = true)
    {
        var image = new RemoveTestImage(mounted, services => services.AddSingleton(files ?? NoFiles));
        image.Inventory
            .AddFolder("Documents and Settings", isLink: true)
            .AddFile(@"Program Files (x86)\Microsoft\Edge\msedge.exe", 100)
            .AddFile(@"Windows\explorer.exe", 10)
            .AddFile(@"Windows\System32\shell32.dll", 20)
            .AddFile(Wallpaper + @"\img0.jpg", 1)
            .AddFile(Wallpaper + @"\img1.jpg", 2)
            .AddFile(Wallpaper + @"\img2.jpg", 4);
        return image;
    }

    private static async Task<FilesViewModel> OpenAsync(RemoveTestImage image, params string[] folders)
    {
        var page = image.Host.Get<FilesViewModel>();
        page.Copies.CheckDelay = TimeSpan.Zero;
        await page.OnActivatedAsync();
        foreach (var folder in folders)
        {
            Row(page, folder).IsExpanded = true;
            await page.Explorer.Loading;
        }

        return page;
    }

    private static FileRow Row(FilesViewModel page, string path) => page.Explorer.Rows.Single(r => r.Path == path);

    private static void Select(FilesViewModel page, params string[] paths) => page.Explorer.Selection = paths.Select(p => Row(page, p)).ToList();

    [Fact]
    public void Les_dossiers_sont_lus_a_leur_ouverture() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        Assert.Equal(["Documents and Settings", "Program Files (x86)", "Windows"], page.Explorer.Rows.Select(r => r.Name));
        Assert.False(page.Explorer.Rows[0].CanExpand);
        Assert.Single(image.Inventory.Calls, c => c.StartsWith("ListFolder", StringComparison.Ordinal));

        var windows = Row(page, "Windows");
        windows.IsExpanded = true;
        await page.Explorer.Loading;
        Assert.Equal(["Windows", "System32", "Web", "explorer.exe"], page.Explorer.Rows.Skip(2).Select(r => r.Name));
        Assert.Equal(1, page.Explorer.Rows[^1].Level);
        Assert.Equal(10, page.Explorer.Rows[^1].Size);

        windows.IsExpanded = false;
        Assert.Equal(3, page.Explorer.Rows.Count);
        windows.IsExpanded = true;
        await page.Explorer.Loading;
        Assert.Equal(2, image.Inventory.Calls.Count(c => c.StartsWith("ListFolder", StringComparison.Ordinal)));
    });

    [Theory]
    [InlineData(true, true, "\nCaché, système")]
    [InlineData(true, false, "\nCaché")]
    [InlineData(false, true, "\nSystème")]
    [InlineData(false, false, "")]
    public void Les_attributs_cache_et_systeme_se_voient(bool isHidden, bool isSystem, string expected) => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        var row = Row(page, "Windows");
        row.Info = new ImageFileInfo("Windows") { IsDirectory = true, IsHidden = isHidden, IsSystem = isSystem };
        Assert.Equal((isHidden || isSystem, "Windows" + expected), (row.IsHidden, row.ToolTip));
    });

    [Fact]
    public void Une_lecture_impossible_referme_le_dossier_et_peut_etre_refaite() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        image.Inventory.FailNext = new UnauthorizedAccessException("Accès refusé");
        Row(page, "Windows").IsExpanded = true;
        await page.Explorer.Loading;
        Assert.Contains("Accès refusé", page.Explorer.Error, StringComparison.Ordinal);
        Assert.False(Row(page, "Windows").IsExpanded);

        Row(page, "Windows").IsExpanded = true;
        await page.Explorer.Loading;
        Assert.Null(page.Explorer.Error);
        Assert.Contains(page.Explorer.Rows, r => r.Name == "explorer.exe");
    });

    [Fact]
    public void Quitter_la_page_arrete_la_lecture_qui_reprend_au_retour() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        image.Inventory.Delay = TimeSpan.FromMinutes(5);
        var page = image.Host.Get<FilesViewModel>();
        var opening = page.OnActivatedAsync();
        Assert.True(page.Explorer.IsBusy);
        page.OnDeactivated();
        await opening;
        Assert.False(page.Explorer.IsBusy);
        Assert.Empty(page.Explorer.Rows);
        Assert.Null(page.Explorer.Error);

        image.Inventory.Delay = TimeSpan.Zero;
        await page.OnActivatedAsync();
        Assert.Equal(3, page.Explorer.Rows.Count);
    });

    [Fact]
    public void Une_case_retire_ou_retablit_un_fichier() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image, "Windows");
        var paths = image.Session.Preset.Components.RemovePaths;
        image.Session.IsDirty = false;

        Row(page, @"Windows\explorer.exe").IsRemoved = true;
        Assert.Equal([@"Windows\explorer.exe"], paths);
        Assert.True(image.Session.IsDirty);
        Assert.Null(Row(page, "Windows").IsRemoved);
        Assert.Equal("Indispensable au système", Row(page, @"Windows\explorer.exe").Warning);
        Assert.Equal("1 chemin retiré, 0 copie", page.Explorer.Summary);

        Row(page, @"Windows\explorer.exe").IsRemoved = false;
        Assert.Empty(paths);
        Assert.False(Row(page, "Windows").IsRemoved);
    });

    [Fact]
    public void Un_choix_s_applique_a_toute_la_selection() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image, "Windows", @"Windows\Web", Wallpaper);
        var paths = image.Session.Preset.Components.RemovePaths;
        Select(page, Wallpaper + @"\img0.jpg", Wallpaper + @"\img1.jpg");
        page.Explorer.RemoveCommand.Execute(null);
        Assert.Equal([Wallpaper + @"\img0.jpg", Wallpaper + @"\img1.jpg"], paths);

        // Le dossier remplace ce qui était écrit pour son contenu.
        Select(page, Wallpaper, Wallpaper + @"\img0.jpg");
        page.Explorer.RemoveCommand.Execute(null);
        Assert.Equal([Wallpaper], paths);
        Assert.True(Row(page, Wallpaper + @"\img2.jpg").IsRemoved);

        Select(page, Wallpaper + @"\img2.jpg");
        page.Explorer.KeepCommand.Execute(null);
        Assert.Equal([Wallpaper, "!" + Wallpaper + @"\img2.jpg"], paths);
        Assert.Equal("Conservé", Row(page, Wallpaper + @"\img2.jpg").Choice);
        Assert.Null(Row(page, Wallpaper).IsRemoved);

        page.Explorer.ToggleSelectionCommand.Execute(null);
        Assert.Equal([Wallpaper], paths);

        Select(page, Wallpaper);
        page.Explorer.RestoreCommand.Execute(null);
        Assert.Empty(paths);
    });

    [Fact]
    public void Un_fichier_retire_par_un_ensemble_ou_un_motif_l_indique_et_peut_etre_garde() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var components = image.Session.Preset.Components;
        components.RemoveBundles.Add("edge");
        components.RemovePaths.Add(Wallpaper + @"\*");
        var page = await OpenAsync(image, "Windows", @"Windows\Web", Wallpaper, "Program Files (x86)", @"Program Files (x86)\Microsoft");
        var edge = Row(page, @"Program Files (x86)\Microsoft\Edge");
        Assert.True(edge.IsRemoved);
        Assert.Equal("Microsoft Edge", edge.Choice);
        Assert.Equal(Wallpaper + @"\*", Row(page, Wallpaper + @"\img0.jpg").Choice);

        edge.IsRemoved = false;
        Row(page, Wallpaper + @"\img0.jpg").IsRemoved = false;
        Assert.Equal([Wallpaper + @"\*", @"!Program Files (x86)\Microsoft\Edge", "!" + Wallpaper + @"\img0.jpg"], components.RemovePaths);
        Assert.True(Row(page, Wallpaper + @"\img1.jpg").IsRemoved);
    });

    [Fact]
    public void Des_fichiers_sont_ajoutes_dans_le_dossier_selectionne_et_apparaissent_dans_l_image() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image, "Windows");
        var files = image.Session.Preset.Settings.Files;
        image.Host.Dialogs.FilesToOpen.Enqueue(@"D:\Fichiers\outil.exe");
        page.Explorer.AddFilesCommand.Execute(null);
        Select(page, @"Windows\explorer.exe");
        image.Host.Dialogs.FoldersToOpen.Enqueue(@"D:\Fichiers\Contoso");
        page.Explorer.AddFolderCommand.Execute(null);

        Assert.Equal([(@"D:\Fichiers\outil.exe", "outil.exe"), (@"D:\Fichiers\Contoso", @"Windows\")], files.Select(f => (f.Source, f.Destination)));
        Assert.Equal("Ajouté", Row(page, "outil.exe").Choice);
        Assert.Equal("Ajouté", Row(page, @"Windows\Contoso").Choice);
        Assert.Equal("0 chemin retiré, 2 copies", page.Explorer.Summary);

        page.Copies.Rows[0].IsEnabled = false;
        Assert.DoesNotContain(page.Explorer.Rows, r => r.Path == "outil.exe");

        Select(page, @"Windows\Contoso");
        page.Explorer.RemoveCommand.Execute(null);
        Assert.Equal("outil.exe", Assert.Single(files).Destination);
        Assert.Empty(image.Session.Preset.Components.RemovePaths);
    });

    [Fact]
    public void Un_fichier_est_remplace_puis_retabli() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image, "Windows");
        Select(page, "Windows");
        Assert.False(page.Explorer.ReplaceCommand.CanExecute(null));
        Select(page, @"Windows\explorer.exe");
        Assert.True(page.Explorer.ReplaceCommand.CanExecute(null));
        image.Host.Dialogs.FilesToOpen.Enqueue(@"D:\un.exe");
        page.Explorer.ReplaceCommand.Execute(null);
        image.Host.Dialogs.FilesToOpen.Enqueue(@"D:\deux.exe");
        page.Explorer.ReplaceCommand.Execute(null);

        var copy = Assert.Single(image.Session.Preset.Settings.Files);
        Assert.Equal((@"D:\deux.exe", @"Windows\explorer.exe"), (copy.Source, copy.Destination));
        Assert.Equal("Remplacé", Row(page, @"Windows\explorer.exe").Choice);

        page.Copies.Rows[0].Overwrite = false;
        Assert.False(image.Session.Preset.Settings.Files[0].Overwrite);
        Assert.Equal("Conservé", Row(page, @"Windows\explorer.exe").Choice);
        page.Copies.DuplicateCommand.Execute(null);
        Assert.False(image.Session.Preset.Settings.Files[1].Overwrite);
        page.Copies.RemoveCommand.Execute(null);

        page.Explorer.RestoreCommand.Execute(null);
        Assert.Empty(image.Session.Preset.Settings.Files);
        Assert.Null(Row(page, @"Windows\explorer.exe").Choice);
    });

    [Fact]
    public void La_selection_est_extraite_avec_ses_dossiers() => UiThread.Run(async () =>
    {
        const string root = RemoveTestImage.MountDirectory;
        var files = new FakeFileSystem()
            .AddFile(root + @"\Windows\explorer.exe", "exe")
            .AddFile(root + @"\" + Wallpaper + @"\img0.jpg", "image")
            .AddFile(@"D:\Sortie\explorer.exe", "ancien");
        using var image = CreateImage(files);
        var page = await OpenAsync(image, "Windows", @"Windows\Web");
        Assert.False(page.Explorer.ExtractCommand.CanExecute(null));
        Select(page, @"Windows\explorer.exe", Wallpaper);

        // Refus de remplacer : rien n'est copié.
        image.Host.Dialogs.ConfirmAnswer = false;
        image.Host.Dialogs.FoldersToOpen.Enqueue(@"D:\Sortie");
        await page.Explorer.ExtractCommand.ExecuteAsync(null);
        Assert.Equal("ancien", files.Files[@"D:\Sortie\explorer.exe"]);

        image.Host.Dialogs.ConfirmAnswer = true;
        image.Host.Dialogs.FoldersToOpen.Enqueue(@"D:\Sortie");
        await page.Explorer.ExtractCommand.ExecuteAsync(null);
        Assert.Equal("exe", files.Files[@"D:\Sortie\explorer.exe"]);
        Assert.Equal("image", files.Files[@"D:\Sortie\Wallpaper\img0.jpg"]);
        Assert.DoesNotContain(image.Host.Dialogs.Messages, m => m.Kind == "error");
    });

    [Fact]
    public void Annuler_arrete_l_extraction() => UiThread.Run(async () =>
    {
        const string root = RemoveTestImage.MountDirectory;
        using var reached = new ManualResetEventSlim();
        using var held = new ManualResetEventSlim();
        var files = new FakeFileSystem().AddFile(root + @"\" + Wallpaper + @"\img0.jpg", "image");
        files.OnEnumerate = (_, _) =>
        {
            reached.Set();
            held.Wait(TimeSpan.FromSeconds(30));
        };
        using var image = CreateImage(files);
        var page = await OpenAsync(image, "Windows", @"Windows\Web");
        Select(page, Wallpaper);
        Assert.False(page.Explorer.ExtractCancelCommand.CanExecute(null));
        image.Host.Dialogs.FoldersToOpen.Enqueue(@"D:\Sortie");
        var extraction = page.Explorer.ExtractCommand.ExecuteAsync(null);
        await Task.Run(() => reached.Wait(TimeSpan.FromSeconds(30)));

        Assert.True(page.Explorer.ExtractCancelCommand.CanExecute(null));
        page.Explorer.ExtractCancelCommand.Execute(null);
        held.Set();
        await extraction;

        Assert.DoesNotContain(files.Files.Keys, f => f.StartsWith(@"D:\", StringComparison.Ordinal));
        Assert.Empty(image.Host.Dialogs.Messages);
        Assert.True(page.Explorer.ExtractCommand.CanExecute(null));
    });

    [Fact]
    public void Un_lien_n_apporte_pas_les_fichiers_de_l_ordinateur() => UiThread.Run(async () =>
    {
        const string root = RemoveTestImage.MountDirectory;
        var files = new FakeFileSystem()
            .AddFile(root + @"\ProgramData\Editeur\licence.key", "image")
            .AddFile(root + @"\Users\All Users\Editeur\licence.key", "ordinateur")
            .AddFile(root + @"\Windows\explorer.exe", "exe")
            .AddFile(root + @"\Windows\hosts", "ordinateur")
            .AddFile(root + @"\Outils\outil.exe", "ordinateur");
        files.Links.UnionWith([root + @"\Users\All Users", root + @"\Windows\hosts", root + @"\Outils"]);

        var result = await new ImageFileExtractor(files).ExtractAsync(
            root, [@"Users\All Users", "Windows", "Outils"], @"D:\Sortie", new Progress<(int Done, int Total)>(), CancellationToken.None);

        Assert.Equal((2, 2), result);
        Assert.Equal(
            [(@"D:\Sortie\All Users\Editeur\licence.key", "image"), (@"D:\Sortie\Windows\explorer.exe", "exe")],
            files.Files.Where(f => f.Key.StartsWith(@"D:\", StringComparison.Ordinal)).Select(f => (f.Key, f.Value)).Order());
    });

    [Fact]
    public void Une_extraction_impossible_est_signalee() => UiThread.Run(async () =>
    {
        using var image = CreateImage(new ReadOnlyFileSystem());
        var page = await OpenAsync(image, "Windows");
        Select(page, @"Windows\explorer.exe");
        image.Host.Dialogs.FoldersToOpen.Enqueue(@"D:\Sortie");
        await page.Explorer.ExtractCommand.ExecuteAsync(null);

        var message = Assert.Single(image.Host.Dialogs.Messages);
        Assert.Equal("error", message.Kind);
        Assert.Contains("Accès refusé", message.Message, StringComparison.Ordinal);
    });

    [Fact]
    public void Une_extraction_annulee_s_arrete() => UiThread.Run(async () =>
    {
        var files = new FakeFileSystem().AddFile(RemoveTestImage.MountDirectory + @"\Windows\explorer.exe");
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ImageFileExtractor(files).ExtractAsync(
            RemoveTestImage.MountDirectory, [@"Windows\explorer.exe"], @"D:\Sortie", new Progress<(int Done, int Total)>(), cancelled.Token));
        Assert.Single(files.Files);
    });

    [Fact]
    public void La_taille_d_un_dossier_est_calculee_a_la_demande() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        Select(page, "Windows");
        await page.Explorer.MeasureCommand.ExecuteAsync(null);
        await page.Explorer.Measuring;
        Assert.Equal(37, Row(page, "Windows").Size);
        Assert.False(page.Explorer.IsBusy);
    });

    [Theory]
    [InlineData(@"windows\web\wallpaper\img1.jpg")]
    [InlineData(@"C:\Windows\Web\Wallpaper\img1.jpg")]
    [InlineData(RemoveTestImage.MountDirectory + @"\Windows\Web\Wallpaper\img1.jpg")]
    public void Un_chemin_saisi_ouvre_ses_dossiers(string address) => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        Assert.False(page.Explorer.GoToCommand.CanExecute(null));
        page.Explorer.Address = address;
        await page.Explorer.GoToCommand.ExecuteAsync(null);
        Assert.Equal(Wallpaper + @"\img1.jpg", page.Explorer.Current?.Path);

        page.Explorer.Address = @"Windows\absent";
        await page.Explorer.GoToCommand.ExecuteAsync(null);
        Assert.Equal(@"Introuvable : Windows\absent", page.Explorer.Error);
    });

    [Fact]
    public void Les_motifs_libres_sont_normalises_et_comptes() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        page.SelectedTab = 1;
        page.Removals.Text = @"C:\Windows\Web\Wallpaper\*.jpg; !Windows/Web/Wallpaper/img0.jpg; Windows\absent";
        page.Removals.AddCommand.Execute(null);
        await page.Removals.Completion;
        Assert.Equal([Wallpaper + @"\*.jpg", "!" + Wallpaper + @"\img0.jpg", @"Windows\absent"], image.Session.Preset.Components.RemovePaths);
        Assert.Equal([3, 1, 0], page.Removals.Rows.Select(r => r.Count));
        Assert.Null(Row(page, "Windows").IsRemoved);
    });

    [Fact]
    public void Sans_image_seules_les_listes_sont_proposees() => UiThread.Run(async () =>
    {
        using var image = CreateImage(mounted: false);
        image.Session.Preset.Components.RemovePaths.Add(@"Windows\Help");
        var page = await OpenAsync(image);
        Assert.Equal(1, page.SelectedTab);
        Assert.Empty(page.Explorer.Rows);
        Assert.Equal(@"Windows\Help", Assert.Single(page.Removals.Rows).Pattern);
        Assert.Null(page.Removals.Rows[0].Count);

        image.Mount();
        await page.Explorer.Loading;
        Assert.Equal(3, page.Explorer.Rows.Count);
        image.Session.Mounted = null;
        Assert.Empty(page.Explorer.Rows);
    });

    [Fact]
    public void Une_copie_se_modifie_champ_par_champ() => UiThread.Run(async () =>
    {
        using var image = CreateImage(mounted: false);
        var page = await OpenAsync(image);
        var files = image.Session.Preset.Settings.Files;
        Assert.False(page.Copies.RemoveCommand.CanExecute(null));
        page.Copies.AddEmptyCommand.Execute(null);
        var row = page.Copies.Selected!;
        image.Session.IsDirty = false;
        row.Source = @"""D:\Fichiers\fond.jpg""";
        row.Destination = @"Windows\Web\Wallpaper\";
        row.IsEnabled = false;
        row.Targets.WinRE = true;
        var copy = Assert.Single(files);
        Assert.Equal((@"D:\Fichiers\fond.jpg", @"Windows\Web\Wallpaper\", false), (copy.Source, copy.Destination, copy.Enabled));
        Assert.Equal(ImageTargets.Install | ImageTargets.WinRE, copy.Targets);
        Assert.Equal("Installation, WinRE", row.TargetText);
        Assert.True(image.Session.IsDirty);

        image.Host.Dialogs.FilesToOpen.Enqueue(@"D:\autre.jpg");
        row.BrowseFileCommand.Execute(null);
        Assert.Equal(@"D:\autre.jpg", copy.Source);
        image.Host.Dialogs.FoldersToOpen.Enqueue(@"D:\Dossier");
        row.BrowseFolderCommand.Execute(null);
        Assert.Equal(@"D:\Dossier", copy.Source);
        Assert.False(row.BrowseDestinationCommand.CanExecute(null));
        image.Mount();
        Assert.True(row.BrowseDestinationCommand.CanExecute(null));
        image.Host.Dialogs.FoldersToOpen.Enqueue(RemoveTestImage.MountDirectory + @"\Windows\System32");
        row.BrowseDestinationCommand.Execute(null);
        Assert.Equal(@"Windows\System32\", copy.Destination);
    });

    [Fact]
    public void Les_copies_se_reordonnent_se_dupliquent_et_se_suppriment() => UiThread.Run(async () =>
    {
        using var image = CreateImage(mounted: false);
        var files = image.Session.Preset.Settings.Files;
        files.AddRange([new FileCopy { Source = @"D:\a" }, new FileCopy { Source = @"D:\b" }]);
        var page = await OpenAsync(image);
        var copies = page.Copies;
        Assert.False(copies.MoveUpCommand.CanExecute(null));
        copies.MoveDownCommand.Execute(null);
        Assert.Equal([@"D:\b", @"D:\a"], files.Select(f => f.Source));
        Assert.Equal(@"D:\a", copies.Selected?.Source);
        Assert.False(copies.MoveDownCommand.CanExecute(null));

        copies.DuplicateCommand.Execute(null);
        Assert.Equal([@"D:\b", @"D:\a", @"D:\a"], files.Select(f => f.Source));
        copies.RemoveCommand.Execute(null);
        copies.RemoveCommand.Execute(null);
        copies.RemoveCommand.Execute(null);
        Assert.Empty(files);
        Assert.Null(copies.Selected);
    });

    [Fact]
    public void Le_dossier_oem_se_saisit_ou_se_choisit() => UiThread.Run(async () =>
    {
        using var image = CreateImage(mounted: false);
        var page = await OpenAsync(image);
        image.Host.Dialogs.FoldersToOpen.Enqueue(@"D:\$OEM$");
        page.Copies.BrowseOemFolderCommand.Execute(null);
        Assert.Equal(@"D:\$OEM$", image.Session.Preset.Settings.OemFolder);
        await page.Copies.Checking;
        Assert.NotNull(page.Copies.OemFolderIssue);

        page.Copies.OemFolder = " ";
        Assert.Null(image.Session.Preset.Settings.OemFolder);
        await page.Copies.Checking;
        Assert.Null(page.Copies.OemFolderIssue);
    });

    [Fact]
    public void Les_problemes_sont_montres_sur_leur_copie() => UiThread.Run(async () =>
    {
        using var image = CreateImage(mounted: false);
        image.Session.Preset.Settings.Files.AddRange(
        [
            new FileCopy { Source = @"D:\absent.txt", Destination = @"Windows\" },
            new FileCopy { Source = @"D:\absent.txt", Destination = @"Windows\", Enabled = false },
        ]);
        var page = await OpenAsync(image);
        await page.Copies.Checking;
        Assert.NotNull(page.Copies.Rows[0].Issue);
        Assert.Null(page.Copies.Rows[1].Issue);
    });

    [Fact]
    public void Un_autre_preset_remplace_les_listes() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image, "Windows");
        page.SelectedTab = 1;
        image.Session.LoadPreset(
            new Preset
            {
                Components = { RemovePaths = { @"Windows\explorer.exe" } },
                Settings = { Files = { new FileCopy { Source = @"D:\a.txt", Destination = "a.txt" } }, OemFolder = @"D:\oem" },
            },
            null);
        Assert.True(Row(page, @"Windows\explorer.exe").IsRemoved);
        Assert.Equal("Ajouté", Row(page, "a.txt").Choice);
        Assert.Equal(@"D:\oem", page.Copies.OemFolder);
        Assert.Single(page.Removals.Rows);
        Assert.False(image.Session.IsDirty);

        page.Copies.Rows[0].Destination = "b.txt";
        Assert.Equal("b.txt", image.Session.Preset.Settings.Files[0].Destination);
    });
}
