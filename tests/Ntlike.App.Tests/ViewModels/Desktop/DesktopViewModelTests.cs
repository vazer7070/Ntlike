using Ntlike.App.Services.Desktop;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Desktop;

public class DesktopViewModelTests
{
    private const string Fonts = DesktopBench.Folder + @"\polices\";

    [Fact]
    public void Les_images_ont_une_miniature_et_leurs_dimensions() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench(new Preset { Settings = { Appearance = { Wallpaper = @"{preset}\fond.bmp", LockScreen = @"{preset}\absent.jpg" } } });
        bench.Inputs.AddBytes(DesktopBench.Folder + @"\fond.bmp", DesktopSamples.Picture(64, 36));
        var page = await bench.OpenAsync<DesktopViewModel>();

        var wallpaper = page.Pictures[0];
        Assert.True(wallpaper.HasPreview);
        Assert.Equal("64 × 36", wallpaper.Caption);
        Assert.Null(wallpaper.Attention);
        Assert.False(page.Pictures[1].HasPreview);
        Assert.Equal("Fichier introuvable.", page.Pictures[1].File.Issue?.Message);
        Assert.False(page.Pictures[2].IsChosen);
        Assert.False(page.Pictures[2].ClearCommand.CanExecute(null));
        Assert.False(bench.TakeDirty());
    });

    [Fact]
    public void Une_image_se_choisit_se_saisit_et_se_retablit() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        bench.Inputs.AddBytes(DesktopBench.Folder + @"\compte.bmp", DesktopSamples.Picture(8, 8));
        var page = await bench.OpenAsync<DesktopViewModel>();
        var picture = page.Pictures[2];

        bench.Files.Enqueue(DesktopBench.Folder + @"\compte.bmp");
        picture.File.ActionCommand!.Execute(null);
        await page.Inspection;
        Assert.Equal(@"{preset}\compte.bmp", bench.Preset.Settings.Appearance.UserPicture);
        Assert.Equal("8 × 8", picture.Caption);
        Assert.True(bench.TakeDirty());

        page.Pictures[0].File.Text = @"\\serveur\images\fond.gif";
        await page.Inspection;
        Assert.Equal(@"\\serveur\images\fond.gif", bench.Preset.Settings.Appearance.Wallpaper);
        Assert.Equal(IssueSeverity.Error, page.Pictures[0].Attention?.Severity);

        picture.ClearCommand.Execute(null);
        await page.Inspection;
        Assert.Null(bench.Preset.Settings.Appearance.UserPicture);
        Assert.False(picture.HasPreview);

        page.Enforce = true;
        Assert.True(bench.Preset.Settings.Appearance.Enforce);
        Assert.True(bench.TakeDirty());
    });

    [Fact]
    public void Sans_choix_l_image_montee_montre_la_sienne() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        bench.Inputs.AddBytes(DesktopBench.Mount + @"\Windows\Web\Wallpaper\Windows\img0.jpg", DesktopSamples.Picture(10, 10));
        var page = await bench.OpenAsync<DesktopViewModel>();
        Assert.False(page.Pictures[0].HasPreview);

        bench.MountImage();
        await page.Inspection;
        Assert.True(page.Pictures[0].HasPreview);
        Assert.Equal("Image actuelle", page.Pictures[0].Caption);
        Assert.False(page.Pictures[1].HasPreview);
    });

    [Fact]
    public void Tous_les_champs_d_un_raccourci_s_ecrivent() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        var page = await bench.OpenAsync<DesktopViewModel>();
        page.Shortcuts.Actions[0].Command.Execute(null);
        var row = Assert.IsType<ShortcutViewModel>(page.Shortcuts.Selected);
        await page.Inspection;
        Assert.Equal("Raccourcis (1)", page.Shortcuts.Header);
        Assert.NotNull(row.Attention);

        row.ShortcutName.Text = "Portail";
        row.Target.Text = "https://portail";
        row.Arguments.Text = "/x";
        row.WorkingDirectory.Text = @"C:\Outils";
        row.Icon.Text = "shell32.dll,13";
        row.Location = ShortcutLocation.Startup;
        row.IsEnabled = false;
        var item = Assert.Single(bench.Preset.Additions.Shortcuts);
        Assert.Equal(("Portail", "https://portail", "/x", @"C:\Outils", "shell32.dll,13"), (item.Name, item.Target, item.Arguments, item.WorkingDirectory, item.Icon));
        Assert.Equal((ShortcutLocation.Startup, false), (item.Location, item.Enabled));
        Assert.Equal(("Portail", "Démarrage", "https://portail"), (row.Name, row.Kind, row.Extra));
        row.Arguments.Text = string.Empty;
        Assert.Null(item.Arguments);
        Assert.True(bench.TakeDirty());
    });

    [Fact]
    public void Une_icone_locale_est_copiee_dans_l_image_puis_oubliee() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench(new Preset
        {
            Settings = { Files = { new FileCopy { Source = @"D:\autre.txt", Destination = @"Windows\autre.txt" } } },
            Additions = { Shortcuts = { new ShortcutAddition { Name = "Portail", Target = "https://portail" } } },
        });
        var page = await bench.OpenAsync<DesktopViewModel>();
        var row = (ShortcutViewModel)page.Shortcuts.Selected!;
        bench.Files.Enqueue(DesktopBench.Folder + @"\portail.ico");
        row.Icon.ActionCommand!.Execute(null);

        Assert.Equal(@"C:\ProgramData\NTLike\Icones\portail.ico", bench.Preset.Additions.Shortcuts[0].Icon);
        Assert.Equal((@"{preset}\portail.ico", @"ProgramData\NTLike\Icones\portail.ico"), (bench.Preset.Settings.Files[1].Source, bench.Preset.Settings.Files[1].Destination));
        Assert.Equal(@"{preset}\portail.ico", row.IconSource);

        // Une autre icône du même nom ne remplace pas la première.
        bench.Files.Enqueue(@"D:\portail.ico");
        row.Icon.ActionCommand.Execute(null);
        Assert.Equal(@"C:\ProgramData\NTLike\Icones\portail-2.ico", row.Icon.Text);

        bench.TakeDirty();
        page.OnDeactivated();
        Assert.Equal([@"D:\autre.txt", @"D:\portail.ico"], bench.Preset.Settings.Files.Select(f => f.Source));
        Assert.True(bench.TakeDirty());

        await page.OnActivatedAsync();
        page.Shortcuts.RemoveCommand.Execute(null);
        page.OnDeactivated();
        Assert.Equal([@"D:\autre.txt"], bench.Preset.Settings.Files.Select(f => f.Source));
    });

    [Fact]
    public void La_cible_se_choisit_dans_l_image_montee() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench(new Preset { Additions = { Shortcuts = { new ShortcutAddition() } } });
        var page = await bench.OpenAsync<DesktopViewModel>();
        var row = (ShortcutViewModel)page.Shortcuts.Selected!;
        Assert.False(row.PickTargetCommand.CanExecute(null));

        bench.MountImage();
        Assert.True(row.PickTargetCommand.CanExecute(null));
        bench.Files.Enqueue(DesktopBench.Mount + @"\Windows\System32\mstsc.exe");
        row.PickTargetCommand.Execute(null);
        Assert.Equal(("mstsc", @"C:\Windows\System32\mstsc.exe"), (row.ShortcutName.Text, row.Target.Text));

        bench.Files.Enqueue(DesktopBench.Mount + @"\Windows\System32\imageres.dll");
        row.PickIconCommand.Execute(null);
        Assert.Equal(@"C:\Windows\System32\imageres.dll", bench.Preset.Additions.Shortcuts[0].Icon);
        Assert.Empty(bench.Preset.Settings.Files);

        // Annuler ne change rien.
        row.PickIconCommand.Execute(null);
        Assert.Equal(@"C:\Windows\System32\imageres.dll", row.Icon.Text);
    });

    [Fact]
    public void Les_noms_des_polices_viennent_des_fichiers() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        bench.Inputs.AddBytes(Fonts + "a.ttf", DesktopSamples.Font("Contoso Sans")).AddBytes(Fonts + "b.ttf", DesktopSamples.Font("Contoso Serif"));
        var page = await bench.OpenAsync<DesktopViewModel>();

        bench.Files.Enqueue(Fonts + "a.ttf");
        page.Fonts.Actions[1].Command.Execute(null);
        bench.Folders.Enqueue(DesktopBench.Folder + @"\polices");
        page.Fonts.Actions[2].Command.Execute(null);
        page.Fonts.AddPaths!([@"D:\absente.otf"]);
        await page.Inspection;

        Assert.Equal([@"{preset}\polices\a.ttf", @"{preset}\polices", @"D:\absente.otf"], bench.Preset.Additions.Fonts);
        Assert.Equal(["Contoso Sans (TrueType)", "polices (2 polices)", "absente.otf"], page.Fonts.Rows.Select(r => r.Name));
        Assert.NotNull(page.Fonts.Rows[2].Attention);
        Assert.Equal(["Contoso Sans (TrueType)", "Contoso Serif (TrueType)"], ((FontViewModel)page.Fonts.Rows[1]).Fonts);
        Assert.False(page.Fonts.Rows[0].CanDisable);

        page.Fonts.Search = "serif";
        Assert.Equal("polices (2 polices)", Assert.Single(page.Fonts.Rows).Name);
        page.Fonts.Search = string.Empty;

        ((FontViewModel)page.Fonts.Rows[2]).Source.Text = @"D:\autre.otf";
        Assert.Equal(@"D:\autre.otf", bench.Preset.Additions.Fonts[2]);
        Assert.True(bench.TakeDirty());
    });

    [Fact]
    public void Ordre_copie_retrait_et_recherche() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench(new Preset
        {
            Additions = { Shortcuts = { new ShortcutAddition { Name = "A", Target = "a" }, new ShortcutAddition { Name = "B", Target = "b" }, new ShortcutAddition { Name = "C", Target = "c" } } },
        });
        var page = await bench.OpenAsync<DesktopViewModel>();
        var list = page.Shortcuts;
        string Names() => string.Concat(bench.Preset.Additions.Shortcuts.Select(s => s.Name));

        Assert.False(list.MoveUpCommand.CanExecute(null));
        list.MoveDownCommand.Execute(null);
        Assert.Equal("BAC", Names());
        Assert.Equal("A", list.Selected?.Name);

        list.DuplicateCommand.Execute(null);
        Assert.Equal("BAAC", Names());
        ((ShortcutViewModel)list.Selected!).ShortcutName.Text = "D";
        Assert.Equal("BADC", Names());

        list.Search = "c";
        Assert.Equal(["C"], list.Rows.Select(r => r.Name));
        Assert.False(list.MoveUpCommand.CanExecute(null));
        list.Search = string.Empty;

        list.Selection = [list.Rows[0], list.Rows[2]];
        list.RemoveCommand.Execute(null);
        Assert.Equal("AC", Names());
        list.RemoveCommand.Execute(null);
        list.RemoveCommand.Execute(null);
        Assert.Empty(Names());
        Assert.Null(list.Selected);
        Assert.False(list.RemoveCommand.CanExecute(null));
        Assert.True(bench.TakeDirty());
    });

    [Fact]
    public void Un_autre_preset_remplace_tout() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench(new Preset { Settings = { Appearance = { Wallpaper = "a.jpg", Enforce = true } }, Additions = { Shortcuts = { new ShortcutAddition { Name = "A" } } } });
        var page = await bench.OpenAsync<DesktopViewModel>();
        bench.Session.LoadPreset(new Preset { Additions = { Fonts = { "b.ttf" } } }, null);
        await page.Inspection;
        Assert.Empty(page.Pictures[0].File.Text);
        Assert.False(page.Enforce);
        Assert.Empty(page.Shortcuts.Rows);
        Assert.Equal("b.ttf", Assert.Single(page.Fonts.Rows).Name);
        Assert.False(bench.TakeDirty());
    });

    [Theory]
    [InlineData("8 × 8", 8, 8)]
    [InlineData("1920 × 1080", 1920, 1080)]
    public void Les_dimensions_se_lisent_sans_decoder(string expected, int width, int height)
    {
        var size = PictureSize.Read(DesktopSamples.Picture(width, height))!.Value;
        Assert.Equal(expected, $"{size.Width} × {size.Height}");
        Assert.Null(PictureSize.Read("GIF89a"u8.ToArray()));
        Assert.Null(PictureSize.Read([]));
    }
}
