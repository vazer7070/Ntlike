using Ntlike.App.Services.Remove;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Desktop;

public class MediaViewModelTests
{
    private static DesktopBench CreateBench(Preset? preset = null, bool open = true)
    {
        var bench = new DesktopBench(preset);
        bench.Inventory.Under(DesktopBench.MediaRoot)
            .AddFile("autorun.inf", 128)
            .AddFile("setup.exe", 97_240)
            .AddFile(@"boot\boot.sdi", 3_170_304)
            .AddFile(@"boot\etfsboot.com", 4_096)
            .AddFile(@"boot\fonts\a.ttf", 1)
            .AddFile(@"boot\fonts\b.ttf", 2)
            .AddFile(@"sources\install.wim", 5_000)
            .AddFile(@"sources\boot.wim", 500);
        if (open)
        {
            bench.OpenMedia();
        }

        return bench;
    }

    private static async Task<MediaViewModel> OpenAsync(DesktopBench bench, params string[] folders)
    {
        var page = await bench.OpenAsync<MediaViewModel>();
        foreach (var folder in folders)
        {
            Row(page, folder).IsExpanded = true;
            await page.Explorer.Loading;
        }

        return page;
    }

    private static MediaRow Row(MediaViewModel page, string path) => page.Explorer.Rows.Single(r => r.Path == path);

    private static void Select(MediaViewModel page, params string[] paths) => page.Explorer.Selection = paths.Select(p => Row(page, p)).ToList();

    [Fact]
    public void Sans_support_ouvert_les_ajouts_et_les_retraits_restent_libres() => UiThread.Run(async () =>
    {
        using var bench = CreateBench(open: false);
        var page = await OpenAsync(bench);

        Assert.Equal(1, page.SelectedTab);
        Assert.False(page.Explorer.HasMedia);
        Assert.Empty(page.Explorer.Rows);
        Assert.False(page.Explorer.AddFilesCommand.CanExecute(null));
        Assert.Null(page.SourceIssue);

        page.Removals.Text = @"\sources\*.txt";
        page.Removals.AddCommand.Execute(null);
        Assert.Equal([@"sources\*.txt"], bench.Preset.Media.RemovePaths);
        Assert.Equal("Retraits (1)", page.RemovalsHeader);
        Assert.True(bench.TakeDirty());
    });

    [Fact]
    public void Une_image_seule_est_signalee_sans_rien_bloquer() => UiThread.Run(async () =>
    {
        using var bench = CreateBench(open: false);
        var page = await OpenAsync(bench);
        bench.Session.SourcePath = @"D:\install.wim";
        Assert.Equal(IssueSeverity.Warning, page.SourceIssue?.Severity);
        bench.Session.SourcePath = @"D:\windows.iso";
        Assert.Null(page.SourceIssue);
    });

    [Fact]
    public void Le_support_se_parcourt_et_la_case_ecrit_les_retraits() => UiThread.Run(async () =>
    {
        using var bench = CreateBench();
        var page = await OpenAsync(bench, "boot", @"boot\fonts");
        Assert.Equal(0, page.SelectedTab);
        Assert.Equal(["boot", @"boot\fonts", @"boot\fonts\a.ttf", @"boot\fonts\b.ttf", @"boot\boot.sdi", @"boot\etfsboot.com", "sources", "autorun.inf", "setup.exe"], page.Explorer.Rows.Select(r => r.Path));

        Row(page, @"boot\boot.sdi").IsRemoved = true;
        Assert.Equal([@"boot\boot.sdi"], bench.Preset.Media.RemovePaths);
        Assert.True(Row(page, @"boot\boot.sdi").IsRemoved);
        Assert.NotNull(Row(page, @"boot\boot.sdi").Warning);
        Assert.Null(Row(page, "boot").IsRemoved);
        Assert.Null(Row(page, "autorun.inf").Warning);
        Assert.True(bench.TakeDirty());

        // Le dossier entier remplace le retrait de son contenu.
        Row(page, "boot").IsRemoved = true;
        Assert.Equal(["boot"], bench.Preset.Media.RemovePaths);
        Assert.True(Row(page, @"boot\fonts\a.ttf").IsRemoved);

        // Garder un seul fichier : tout le reste du dossier reste retiré.
        Row(page, @"boot\fonts\a.ttf").IsRemoved = false;
        Assert.Equal(["boot", @"!boot\fonts\a.ttf"], bench.Preset.Media.RemovePaths);
        Assert.Equal("Conservé", Row(page, @"boot\fonts\a.ttf").Choice);
        Assert.Null(Row(page, "boot").IsRemoved);
        Assert.False(Row(page, @"boot\fonts\a.ttf").IsRemoved);
        Assert.True(Row(page, @"boot\fonts\b.ttf").IsRemoved);
    });

    [Fact]
    public void Un_motif_retabli_en_partie_garde_ses_autres_retraits() => UiThread.Run(async () =>
    {
        using var bench = CreateBench(new Preset { Media = { RemovePaths = { @"boot\fonts\*.ttf", "autorun.inf" } } });
        var page = await OpenAsync(bench, "boot", @"boot\fonts");
        Assert.True(Row(page, @"boot\fonts\a.ttf").IsRemoved);

        Select(page, @"boot\fonts\a.ttf", "autorun.inf");
        page.Explorer.RestoreCommand.Execute(null);
        Assert.Equal([@"boot\fonts\*.ttf", @"!boot\fonts\a.ttf"], bench.Preset.Media.RemovePaths);
        Assert.True(Row(page, @"boot\fonts\b.ttf").IsRemoved);
    });

    /// <summary>Un motif <c>!</c> du preset se voit dans l'explorateur et la liste, et survit aux autres choix.</summary>
    [Fact]
    public void Un_motif_a_conserver_se_voit_et_reste() => UiThread.Run(async () =>
    {
        using var bench = CreateBench(new Preset { Media = { RemovePaths = { "boot", @"!boot\etfsboot.com" } } });
        var page = await OpenAsync(bench, "boot", @"boot\fonts");
        Assert.Equal(("Conservé", false), (Row(page, @"boot\etfsboot.com").Choice, Row(page, @"boot\etfsboot.com").IsRemoved));
        Assert.True(Row(page, @"boot\boot.sdi").IsRemoved);
        page.SelectedTab = 2;
        Assert.Equal(["boot", @"!boot\etfsboot.com"], page.Removals.Rows.Select(r => r.Pattern));

        Row(page, @"boot\fonts\a.ttf").IsRemoved = false;
        Row(page, "autorun.inf").IsRemoved = true;
        Assert.Equal(["boot", @"!boot\etfsboot.com", @"!boot\fonts\a.ttf", "autorun.inf"], bench.Preset.Media.RemovePaths);

        Row(page, @"boot\etfsboot.com").IsRemoved = true;
        Assert.Equal(["boot", @"!boot\fonts\a.ttf", "autorun.inf"], bench.Preset.Media.RemovePaths);
        Assert.True(Row(page, @"boot\etfsboot.com").IsRemoved);
    });

    [Fact]
    public void Les_ajouts_apparaissent_a_leur_place() => UiThread.Run(async () =>
    {
        using var bench = CreateBench();
        var page = await OpenAsync(bench, "boot");
        Select(page, "boot");
        bench.Files.Enqueue(DesktopBench.Folder + @"\outils\test.cmd");
        page.Explorer.AddFilesCommand.Execute(null);
        var added = Assert.Single(bench.Preset.Media.Files);
        Assert.Equal((@"{preset}\outils\test.cmd", @"boot\"), (added.Source, added.Destination));
        Assert.Equal("Ajouté", Row(page, @"boot\test.cmd").Choice);
        Assert.Equal("Ajouts (1)", page.Files.Header);

        // À la racine, un dossier est écrit avec son nom : sinon son contenu serait fusionné.
        page.Explorer.Selection = [];
        page.Explorer.AddPaths([@"E:\Pilotes"]);
        Assert.Equal((@"E:\Pilotes", "Pilotes"), (bench.Preset.Media.Files[1].Source, bench.Preset.Media.Files[1].Destination));

        // Remplacer garde le nom du fichier du support.
        Select(page, "setup.exe");
        bench.Files.Enqueue(@"E:\autre.exe");
        page.Explorer.ReplaceCommand.Execute(null);
        Assert.Equal((@"E:\autre.exe", "setup.exe"), (bench.Preset.Media.Files[2].Source, bench.Preset.Media.Files[2].Destination));
        Assert.Equal("Remplacé", Row(page, "setup.exe").Choice);
        Assert.True(bench.TakeDirty());

        page.Explorer.RestoreCommand.Execute(null);
        Assert.Equal(2, bench.Preset.Media.Files.Count);
        Assert.Null(Row(page, "setup.exe").Choice);
    });

    [Fact]
    public void Les_dossiers_crees_par_une_copie_sont_montres() => UiThread.Run(async () =>
    {
        using var bench = CreateBench(new Preset
        {
            Media =
            {
                Files =
                {
                    new MediaFile { Source = @"{preset}\outils", Destination = @"sources\$OEM$\$1\Outils" },
                    new MediaFile { Source = "outil.cmd", Destination = @"boot\boot.sdi" },
                    new MediaFile { Destination = "autounattend.xml" },
                    new MediaFile { Source = "x", Enabled = false },
                },
                RemovePaths = { "autorun.inf", @"sources\*.wim", "*.absent" },
            },
        });
        var page = await OpenAsync(bench, "boot", "sources", @"sources\$OEM$", @"sources\$OEM$\$1");
        Assert.Equal("Remplacé", Row(page, @"boot\boot.sdi").Choice);
        Assert.Equal(["Ajouté", "Ajouté", "Ajouté", "Ajouté"], new[] { @"sources\$OEM$", @"sources\$OEM$\$1", @"sources\$OEM$\$1\Outils", "autounattend.xml" }.Select(p => Row(page, p).Choice));
        Assert.False(Row(page, @"sources\$OEM$").IsRemoved);
    });

    [Fact]
    public void Remplacer_ne_concerne_qu_un_fichier_du_support() => UiThread.Run(async () =>
    {
        using var bench = CreateBench();
        var page = await OpenAsync(bench);
        Assert.False(page.Explorer.ReplaceCommand.CanExecute(null));
        Assert.False(page.Explorer.RemoveCommand.CanExecute(null));
        Select(page, "boot");
        Assert.False(page.Explorer.ReplaceCommand.CanExecute(null));
        Assert.True(page.Explorer.RemoveCommand.CanExecute(null));
        Select(page, "setup.exe");
        Assert.True(page.Explorer.ReplaceCommand.CanExecute(null));
    });

    [Fact]
    public void Une_lecture_impossible_est_dite_et_se_recommence() => UiThread.Run(async () =>
    {
        using var bench = CreateBench();
        var page = await OpenAsync(bench);
        bench.Inventory.Under(DesktopBench.MediaRoot).FailNext = new IOException("disque retiré");
        Row(page, "boot").IsExpanded = true;
        await page.Explorer.Loading;
        Assert.Contains("disque retiré", page.Explorer.Error, StringComparison.Ordinal);
        Assert.False(Row(page, "boot").IsExpanded);
        Assert.False(page.Explorer.IsBusy);

        Row(page, "boot").IsExpanded = true;
        await page.Explorer.Loading;
        Assert.Null(page.Explorer.Error);
        Assert.Contains(page.Explorer.Rows, r => r.Path == @"boot\boot.sdi");
    });

    [Fact]
    public void Quitter_la_page_annule_la_lecture() => UiThread.Run(async () =>
    {
        using var bench = CreateBench();
        var page = await OpenAsync(bench);
        bench.Inventory.Under(DesktopBench.MediaRoot).Delay = TimeSpan.FromMinutes(5);
        Row(page, "boot").IsExpanded = true;
        Assert.True(page.Explorer.IsBusy);
        page.OnDeactivated();
        await page.Explorer.Loading.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(page.Explorer.IsBusy);
        Assert.False(Row(page, "boot").IsExpanded);
        Assert.Null(page.Explorer.Error);
    });

    [Fact]
    public void Changer_de_support_relit_le_contenu() => UiThread.Run(async () =>
    {
        using var bench = CreateBench();
        var page = await OpenAsync(bench);
        bench.Inventory.Under(@"E:\Autre").AddFile("lisezmoi.txt");
        bench.Session.MediaRoot = @"E:\Autre";
        await page.Explorer.Loading;
        Assert.Equal(["lisezmoi.txt"], page.Explorer.Rows.Select(r => r.Path));
        bench.Session.MediaRoot = null;
        Assert.Empty(page.Explorer.Rows);
        Assert.False(page.Explorer.HasMedia);
    });

    [Fact]
    public void Un_fichier_ajoute_se_modifie_et_se_verifie() => UiThread.Run(async () =>
    {
        using var bench = CreateBench(new Preset { Media = { Files = { new MediaFile { Source = @"{preset}\absent.txt", Destination = @"..\dehors" } } } });
        var page = await OpenAsync(bench);
        var file = Assert.IsType<MediaFileViewModel>(page.Files.Selected);
        Assert.Equal(IssueSeverity.Error, file.Destination.Issue?.Severity);
        Assert.NotNull(file.Attention);

        bench.Inputs.AddText(DesktopBench.Folder + @"\note.txt", "note");
        file.Source.Text = @"""C:\Presets\note.txt""";
        file.Destination.Text = @"sources\";
        await page.Inspection;
        Assert.Null(file.Attention);
        Assert.Equal((@"C:\Presets\note.txt", @"sources\"), (bench.Preset.Media.Files[0].Source, bench.Preset.Media.Files[0].Destination));
        Assert.True(bench.TakeDirty());

        file.Source.Text = @"{preset}\absent.txt";
        await page.Inspection;
        Assert.NotNull(file.Attention);
        file.IsEnabled = false;
        await page.Inspection;
        Assert.Null(file.Attention);
        Assert.False(bench.Preset.Media.Files[0].Enabled);
    });

    [Fact]
    public void Ei_cfg_reprend_celui_du_support() => UiThread.Run(async () =>
    {
        using var bench = CreateBench();
        bench.Inputs.AddText(DesktopBench.MediaRoot + @"\sources\ei.cfg", "[EditionID]\r\nProfessional\r\n[Channel]\r\n_Default\r\n[VL]\r\n1\r\n");
        var page = await OpenAsync(bench);
        var setup = page.Setup;
        Assert.False(setup.WritesEdition);
        Assert.Contains("Professional", setup.CurrentText, StringComparison.Ordinal);

        setup.WritesEdition = true;
        var config = bench.Preset.Media.EditionConfig!;
        Assert.Equal(("Professional", LicenseChannel.Retail, true), (config.EditionId, config.Channel, config.VolumeLicense));

        setup.EditionId = " EditionInventee ";
        setup.Channel = LicenseChannel.Volume;
        setup.VolumeLicense = false;
        Assert.Equal(("EditionInventee", LicenseChannel.Volume, false), (config.EditionId, config.Channel, config.VolumeLicense));
        setup.EditionId = string.Empty;
        Assert.Null(config.EditionId);
        Assert.True(bench.TakeDirty());

        setup.WritesEdition = false;
        Assert.Null(bench.Preset.Media.EditionConfig);
    });

    [Fact]
    public void La_cle_est_libre_verifiee_et_se_choisit_dans_les_cles_publiques() => UiThread.Run(async () =>
    {
        using var bench = CreateBench();
        var page = await OpenAsync(bench);
        page.Setup.ProductKey.Text = "pas-une-cle";
        await page.Inspection;
        Assert.Equal("PAS-UNE-CLE", bench.Preset.Media.SetupProductKey);
        Assert.NotNull(page.Setup.ProductKey.Issue);

        var key = page.Setup.GenericKeys[0].Value;
        page.Setup.GenericKey = key;
        await page.Inspection;
        Assert.Equal(key, bench.Preset.Media.SetupProductKey);
        Assert.Null(page.Setup.ProductKey.Issue);
        Assert.Equal(key, page.Setup.GenericKey);

        page.Setup.ProductKey.Text = string.Empty;
        Assert.Null(bench.Preset.Media.SetupProductKey);
        Assert.Null(page.Setup.GenericKey);
    });

    [Fact]
    public void Un_autre_preset_remplace_tout() => UiThread.Run(async () =>
    {
        using var bench = CreateBench(new Preset { Media = { Files = { new MediaFile { Source = "a", Destination = "a" } }, RemovePaths = { "autorun.inf" }, SetupProductKey = "AAAAA" } });
        var page = await OpenAsync(bench);
        bench.Session.LoadPreset(new Preset { Media = { RemovePaths = { "setup.exe" }, EditionConfig = new EditionConfigOptions { EditionId = "Core" } } }, null);
        await page.Inspection;
        Assert.Empty(page.Files.Rows);
        Assert.Null(page.Files.Selected);
        Assert.False(Row(page, "autorun.inf").IsRemoved);
        Assert.True(Row(page, "setup.exe").IsRemoved);
        Assert.Equal(string.Empty, page.Setup.ProductKey.Text);
        Assert.Equal("Core", page.Setup.EditionId);
        Assert.False(bench.TakeDirty());
    });

    [Theory]
    [InlineData("sources", @"sources\install.wim", true)]
    [InlineData(@"sources\*.wim", @"sources\install.wim", true)]
    [InlineData(@"sources\*.wim", @"sources\sxs\a.cab", false)]
    [InlineData("setup.exe", @"sources\setup.exe", false)]
    [InlineData(@"..\dehors", "dehors", false)]
    public void Un_motif_designe_un_element_ou_son_dossier(string pattern, string path, bool expected) =>
        Assert.Equal(expected, PathRemovals.Evaluate(path, new RemovalRules([pattern], [])).State == RemovalState.Removed);
}
