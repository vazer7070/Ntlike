using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services.Remove;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Remove;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using static Ntlike.App.Tests.ViewModels.Remove.RemoveTestImage;

namespace Ntlike.App.Tests.ViewModels.Remove;

public class ComponentsViewModelTests
{
    private const string Shell = "ShellExperienceHost_cw5n1h2txyewy";
    private const string Contacts = "Microsoft.Windows.PeopleExperienceHost_cw5n1h2txyewy";
    private const string Math = "Microsoft-Windows-TabletPCMath-Package";

    private static RemoveTestImage CreateImage()
    {
        var image = new RemoveTestImage();
        image.Dism.Appx.AddRange([Appx("Microsoft.BingNews"), Appx("Microsoft.BingWeather"), Appx("Microsoft.GamingApp"), Appx("Microsoft.WindowsStore"), Appx("Contoso.Poste")]);
        image.Dism.Capabilities.AddRange(
        [
            Capability("App.StepsRecorder~~~~0.0.1.0"),
            Capability("Language.OCR~~~fr-FR~0.0.1.0"),
            Capability("Language.OCR~~~en-US~0.0.1.0"),
            Capability("OpenSSH.Server~~~~0.0.1.0", InstallState.NotPresent),
        ]);
        image.Dism.Features.AddRange([Feature("SMB1Protocol", FeatureState.Disabled), Feature("Contoso-Inconnue"), Feature("NetFx3", FeatureState.DisabledWithPayloadRemoved)]);
        image.Inventory.SystemApps.AddRange(
        [
            new ImageSystemAppInfo(Shell) { SizeBytes = 1000 },
            new ImageSystemAppInfo(Contacts) { SizeBytes = 200 },
            new ImageSystemAppInfo("SxS"),
        ]);
        image.Inventory.Packages.AddRange(
        [
            new ImageCbsPackageInfo($"{Math}~31bf3856ad364e35~amd64~~10.0.26100.1") { State = 112, IsHidden = true },
            new ImageCbsPackageInfo($"{Math}~31bf3856ad364e35~amd64~fr-FR~10.0.26100.1") { State = 112, IsHidden = true },
            new ImageCbsPackageInfo("Contoso-LanguagePack~31bf3856ad364e35~amd64~fr-FR~1.0.0.0") { State = 112 },
            new ImageCbsPackageInfo("Contoso-LanguagePack~31bf3856ad364e35~amd64~en-US~1.0.0.0") { State = 64 },
        ]);
        image.Inventory
            .AddFile(@"Program Files\WindowsApps\Microsoft.BingNews_1.0.0.0_x64__8wekyb3d8bbwe\News.dll", 500)
            .AddFile(@"Program Files\WindowsApps\Microsoft.BingNews_1.0.0.0_neutral_split.language-fr_8wekyb3d8bbwe\resources.pri", 50)
            .AddFile(@"Program Files (x86)\Microsoft\Edge\Application\msedge.exe", 7000);
        return image;
    }

    private static async Task<ComponentsViewModel> OpenAsync(RemoveTestImage image)
    {
        var page = image.Host.Get<ComponentsViewModel>();
        await page.OnActivatedAsync();
        return page;
    }

    private static ComponentRow Row(ComponentsViewModel page, string identity) =>
        page.AllRows.Single(r => r.Identity.Equals(identity, StringComparison.OrdinalIgnoreCase) || r.Identities.Contains(identity) && r.IsInImage);

    [Fact]
    public void Sans_image_les_catalogues_sont_proposes() => UiThread.Run(async () =>
    {
        using var image = new RemoveTestImage(mounted: false);
        var page = await OpenAsync(image);

        foreach (var tab in page.Tabs.Where(t => t.Group is not null))
        {
            page.SelectedTab = tab;
            Assert.NotEmpty(page.Rows);
            Assert.All(page.Rows, r => Assert.True(r.IsInImage && r.Group == tab.Group));
        }

        Assert.Empty(image.Dism.Calls);
        Assert.False(page.IsBusy);
    });

    [Fact]
    public void L_image_montee_donne_les_lignes_et_leurs_tailles() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);

        page.SelectedTab = page.Tabs.Single(t => t.Group == ComponentGroup.Appx);
        Assert.Equal(5, page.Rows.Count);
        Assert.Equal(550, page.Rows.Single(r => r.Target.Patterns[0] == "Microsoft.BingNews").Size);
        Assert.Null(page.Rows.Single(r => r.Name == "Contoso.Poste").Size);

        page.SelectedTab = page.Tabs.Single(t => t.Group == ComponentGroup.SystemApp);
        Assert.Equal([Contacts, Shell], page.Rows.Select(r => r.Identity).Order());
        Assert.Equal(RiskLevel.Dangerous, page.Rows.Single(r => r.Identity == Shell).Risk);

        page.SelectedTab = page.Tabs.Single(t => t.Group == ComponentGroup.Capability);
        Assert.Equal(["App.StepsRecorder~*", "Language.OCR~*~en-US~*", "Language.OCR~*~fr-FR~*"], page.Rows.Select(r => r.Target.Patterns[0]).Order(StringComparer.Ordinal));

        page.SelectedTab = page.Tabs.Single(t => t.Group == ComponentGroup.Feature);
        Assert.Equal(["Contoso-Inconnue", "SMB1Protocol"], page.Rows.Select(r => r.Target.Patterns[0]).Order(StringComparer.Ordinal));

        page.SelectedTab = page.Tabs.Single(t => t.Group == ComponentGroup.Package);
        Assert.Equal(
            ["Contoso-LanguagePack~*~en-US~*", "Contoso-LanguagePack~*~fr-FR~*", Math + "~*"],
            page.Rows.Select(r => r.Target.Patterns[0]).Order(StringComparer.Ordinal));
        Assert.True(page.Rows.Single(r => r.Identity == Math).IsHidden);
        Assert.Equal(7000, page.AllRows.Single(r => r.Identity == "edge").Size);
    });

    [Fact]
    public void Sans_paquets_dans_le_registre_ceux_de_DISM_sont_lus() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        image.Inventory.Packages.Clear();
        image.Dism.Packages.Add(new PackageInfo { Identity = "Package_for_KB1~31bf3856ad364e35~amd64~~1.0.0.0", State = InstallState.Installed });
        var page = await OpenAsync(image);
        Assert.Equal("Package_for_KB1", Assert.Single(page.AllRows, r => r is { Group: ComponentGroup.Package, IsInImage: true }).Identity);
    });

    [Theory]
    [InlineData(ComponentGroup.Appx, "Contoso.Poste", "Contoso.Poste")]
    [InlineData(ComponentGroup.SystemApp, Shell, Shell)]
    [InlineData(ComponentGroup.Capability, "App.StepsRecorder~~~~0.0.1.0", "App.StepsRecorder~*")]
    [InlineData(ComponentGroup.Feature, "SMB1Protocol", "SMB1Protocol")]
    [InlineData(ComponentGroup.Package, Math, Math + "~*")]
    [InlineData(ComponentGroup.Bundle, "onedrive", "onedrive")]
    public void Chaque_ligne_ecrit_dans_sa_liste(ComponentGroup group, string identity, string pattern) => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        var row = page.AllRows.Single(r => r.Group == group && (r.Identity == identity || r.Identities.Contains(identity)));

        row.IsRemoved = true;
        Assert.Equal([pattern], ComponentGroups.ListOf(image.Session.Preset, group));
        Assert.True(row.IsRemoved);
        Assert.True(image.Session.IsDirty);

        row.IsRemoved = false;
        Assert.Empty(ComponentGroups.ListOf(image.Session.Preset, group));

        page.Selection = [row];
        page.KeepCommand.Execute(null);
        Assert.Equal(group == ComponentGroup.Bundle ? [] : ["!" + pattern], ComponentGroups.ListOf(image.Session.Preset, group));
    });

    [Fact]
    public void La_case_d_une_ligne_selectionnee_s_applique_a_la_selection() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        var rows = page.AllRows.Where(r => r is { Group: ComponentGroup.Appx, IsInImage: true }).ToList();
        page.Selection = rows;

        rows[0].IsRemoved = true;
        Assert.Equal(5, image.Session.Preset.Components.RemoveAppx.Count);
        Assert.Equal("5 éléments retirés", page.Summary);
        page.ToggleSelectionCommand.Execute(null);
        Assert.Empty(image.Session.Preset.Components.RemoveAppx);
        Assert.Equal("0 élément retiré", page.Summary);
    });

    [Fact]
    public void Un_ensemble_retire_ses_elements_et_l_un_d_eux_peut_etre_conserve() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        var consumer = Row(page, "consumer");
        var xbox = Row(page, "xbox");
        var news = Row(page, "Microsoft.BingNews_1.0.0.0_neutral_~_8wekyb3d8bbwe");
        consumer.IsRemoved = true;

        Assert.Equal(["consumer"], image.Session.Preset.Components.RemoveBundles);
        Assert.True(xbox.IsRemoved);
        Assert.Equal("Applications grand public", xbox.Choice);
        Assert.Equal("Applications grand public", news.Choice);
        Assert.Equal("2 ensembles, 3 éléments retirés", page.Summary);
        Assert.Equal(550, page.RemovedSize);

        consumer.IsExpanded = true;
        var part = consumer.Parts.Single(p => p.Text == "Microsoft.Bing*");
        Assert.True(part.CanKeep && part.IsIncluded);
        Assert.False(consumer.Parts.Single(p => p.Type == "Ensemble").CanKeep);
        part.IsIncluded = false;
        Assert.Equal(["!Microsoft.Bing*"], image.Session.Preset.Components.RemoveAppx);
        Assert.True(news.IsKept);
        Assert.Null(consumer.IsRemoved);
        part.IsIncluded = true;
        Assert.Empty(image.Session.Preset.Components.RemoveAppx);

        news.IsRemoved = false;
        Assert.Equal(["!Microsoft.BingNews"], image.Session.Preset.Components.RemoveAppx);
        Assert.Equal("Conservé", news.Choice);
        Assert.True(Row(page, "Microsoft.BingWeather_1.0.0.0_neutral_~_8wekyb3d8bbwe").IsRemoved);
    });

    [Fact]
    public void Un_ensemble_entraine_par_un_autre_peut_etre_conserve() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        Row(page, "consumer").IsRemoved = true;
        var xbox = Row(page, "xbox");

        xbox.IsRemoved = false;
        Assert.True(xbox.IsKept);
        Assert.Contains("!Microsoft.GamingApp", image.Session.Preset.Components.RemoveAppx);
        Assert.Contains(@"!\Microsoft\XblGameSave\*", image.Session.Preset.Components.RemoveTasks);

        xbox.IsRemoved = true;
        Assert.True(xbox.IsRemoved);
        Assert.Empty(image.Session.Preset.Components.RemoveAppx);
        Assert.Equal(["consumer"], image.Session.Preset.Components.RemoveBundles);
    });

    [Fact]
    public void Un_element_protege_se_retire_comme_un_autre() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        var store = Row(page, "Microsoft.WindowsStore_1.0.0.0_neutral_~_8wekyb3d8bbwe");
        store.IsRemoved = true;
        Assert.Equal(["Microsoft.WindowsStore"], image.Session.Preset.Components.RemoveAppx);
        Assert.Empty(image.Host.Dialogs.Messages);
    });

    [Fact]
    public void Les_filtres_et_la_recherche_ignorent_les_accents() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        page.SelectedTab = page.Tabs.Single(t => t.Group == ComponentGroup.Appx);
        var inImage = page.Rows.Count;
        page.Filter = ComponentFilter.All;
        Assert.True(page.Rows.Count > inImage);
        Assert.Contains(page.Rows, r => !r.IsInImage && r.ToolTip == "Absent de l'image");

        page.Filter = ComponentFilter.InImage;
        page.SearchText = "METEO";
        Assert.Equal("Microsoft.BingWeather", Assert.Single(page.Rows).Target.Patterns[0]);

        page.SearchText = string.Empty;
        page.Rows[0].IsRemoved = true;
        page.Filter = ComponentFilter.Removed;
        var removed = Assert.Single(page.Rows);
        page.Filter = ComponentFilter.Different;
        Assert.Same(removed, Assert.Single(page.Rows));
        page.Filter = ComponentFilter.Kept;
        Assert.Empty(page.Rows);
        page.Filter = ComponentFilter.Safe;
        Assert.All(page.Rows, r => Assert.Equal(RiskLevel.Safe, r.Risk));
    });

    [Fact]
    public void Les_ensembles_d_une_autre_version_sont_masques() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        Assert.DoesNotContain(page.AllRows, r => r.Identity == "windows10-only");
    });

    [Fact]
    public void Les_options_sont_ecrites_et_relues() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        page.RemoveFeaturePayload = true;
        page.UnhidePackages = true;
        page.TrimComponentStore = true;
        var options = image.Session.Preset.Components;
        Assert.True(options is { RemoveFeaturePayload: true, UnhidePackages: true, TrimComponentStore: true });
        Assert.True(image.Session.IsDirty);

        image.Session.LoadPreset(new Preset { Components = { RemoveAppx = { "Contoso*" }, UnhidePackages = true } }, null);
        Assert.True(page is { RemoveFeaturePayload: false, UnhidePackages: true, TrimComponentStore: false });
        Assert.Equal("Contoso*", Row(page, "Contoso.Poste").Choice);
        Assert.False(image.Session.IsDirty);
    });

    [Fact]
    public void Les_motifs_libres_sont_ajoutes_comptes_et_retires() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        page.SelectedTab = page.Tabs.Single(t => t.IsPatterns);
        var patterns = page.Patterns;
        Assert.False(patterns.AddCommand.CanExecute(null));
        patterns.Source = patterns.Sources.Single(s => s.PropertyPath == "components.removeAppx");
        patterns.Text = "\"Microsoft.*\" ; !Microsoft.WindowsStore ; * ; Rien.Du.Tout";
        patterns.AddCommand.Execute(null);
        await patterns.Completion;

        Assert.Equal(["Microsoft.*", "!Microsoft.WindowsStore", "*", "Rien.Du.Tout"], image.Session.Preset.Components.RemoveAppx);
        Assert.Equal([4, 1, 5, 0], patterns.Rows.Select(r => r.Count!.Value));
        Assert.True(patterns.Rows[3].HasNoMatch);
        Assert.True(Row(page, "Microsoft.WindowsStore_1.0.0.0_neutral_~_8wekyb3d8bbwe").IsKept);

        patterns.RemoveCommand.Execute(patterns.Rows[2]);
        patterns.Selection = [patterns.Rows[0], patterns.Rows[2]];
        patterns.RemoveCommand.Execute(null);
        Assert.Equal(["!Microsoft.WindowsStore"], image.Session.Preset.Components.RemoveAppx);
        Assert.False(patterns.RemoveCommand.CanExecute(null));
    });

    [Fact]
    public void Une_liste_illisible_n_empeche_pas_les_autres() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        image.Dism.FailNext = new DismException("Lecture impossible.\nCode 87", 87, "/Get-ProvisionedAppxPackages", string.Empty);
        var page = await OpenAsync(image);
        var error = Assert.Single(page.Errors);
        Assert.StartsWith("Applications : ", error, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', error);
        Assert.Contains(page.AllRows, r => r is { Group: ComponentGroup.Feature, IsInImage: true });
        Assert.Empty(image.Host.Dialogs.Messages);

        await page.ReloadCommand.ExecuteAsync(null);
        Assert.Empty(page.Errors);
        Assert.Contains(page.AllRows, r => r is { Group: ComponentGroup.Appx, IsInImage: true });
    });

    [Fact]
    public void Quitter_la_page_abandonne_la_lecture_et_la_retrouve_au_retour() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var end = new TaskCompletionSource();
        image.Dism.Hold = end.Task;
        var page = image.Host.Get<ComponentsViewModel>();
        var opening = page.OnActivatedAsync();
        Assert.True(page.IsBusy);
        page.OnDeactivated();
        await opening;
        Assert.False(page.IsBusy);

        // DISM lit toujours : la page attend la fin de cette lecture, sans en lancer une autre.
        var back = page.OnActivatedAsync();
        end.SetResult();
        await back;
        Assert.Contains(page.AllRows, r => r is { Group: ComponentGroup.Appx, IsInImage: true });
        Assert.Single(image.Dism.Calls, c => c.StartsWith("GetProvisionedAppx", StringComparison.Ordinal));
    });

    [Fact]
    public void L_image_est_relue_quand_son_contenu_change_ou_disparait() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        image.Dism.Appx.Add(Appx("Contoso.Nouveau"));
        image.Session.Contents.Invalidate();
        image.Host.Messenger.Send(new ImageContentsChanged());
        await page.Loading;
        Assert.Contains(page.AllRows, r => r.Name == "Contoso.Nouveau");

        image.Session.Mounted = null;
        await page.Loading;
        Assert.DoesNotContain(page.AllRows, r => r.Name == "Contoso.Nouveau");
        Assert.All(page.AllRows, r => Assert.True(r.IsInImage));
    });

    [Fact]
    public void Un_composant_au_nom_code_part_quel_que_soit_son_nombre() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        image.Inventory.SystemApps.Add(new ImageSystemAppInfo("MicrosoftWindows.54792954.Filons_cw5n1h2txyewy") { DisplayName = "Composant d'interface (Filons)", Applications = ["App", "Bureaux"] });
        var page = await OpenAsync(image);
        var row = page.AllRows.Single(r => r.Name == "Composant d'interface (Filons)");
        Assert.Equal("Applications : App, Bureaux", row.Description);
        Assert.Null(row.Risk);

        page.Selection = [row];
        page.RemoveCommand.Execute(null);
        Assert.Equal(["MicrosoftWindows.*.Filons_*"], image.Session.Preset.Components.RemoveSystemApps);
        Assert.True(row.IsRemoved);
        page.RestoreCommand.Execute(null);
        Assert.Empty(image.Session.Preset.Components.RemoveSystemApps);
    });

    [Fact]
    public void Chaque_application_systeme_est_unique()
    {
        Assert.Equal(SystemAppDirectory.Entries.Count, SystemAppDirectory.Entries.Select(e => e.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(SystemAppDirectory.Entries, e => Assert.True(e.Effect is null || e.Effect.Length <= 100));
    }

    [Fact]
    public void Un_grand_nombre_de_paquets_reste_utilisable() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        for (var i = 0; i < 1200; i++)
        {
            image.Inventory.Packages.Add(new ImageCbsPackageInfo($"Microsoft-Windows-Contoso-Feature{i}-Package~31bf3856ad364e35~amd64~~10.0.26100.1") { State = 112 });
            image.Inventory.Packages.Add(new ImageCbsPackageInfo($"Microsoft-Windows-Contoso-Feature{i}-Package~31bf3856ad364e35~amd64~fr-FR~10.0.26100.1") { State = 112 });
        }

        var page = await OpenAsync(image);
        page.SelectedTab = page.Tabs.Single(t => t.Group == ComponentGroup.Package);
        page.Selection = page.Rows.ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        page.RemoveCommand.Execute(null);
        Assert.Equal(page.Rows.Count, image.Session.Preset.Components.RemovePackages.Count);
        page.RestoreCommand.Execute(null);
        Assert.Empty(image.Session.Preset.Components.RemovePackages);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
    });
}
