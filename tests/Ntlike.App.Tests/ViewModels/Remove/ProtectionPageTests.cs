using Ntlike.App.Services.Remove;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Remove;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using static Ntlike.App.Tests.ViewModels.Remove.RemoveTestImage;

namespace Ntlike.App.Tests.ViewModels.Remove;

/// <summary>Fonctions protégées, niveaux et liens entre éléments, tels que les pages les montrent.</summary>
public class ProtectionPageTests
{
    private const string PrintDialog = "Windows.PrintDialog_cw5n1h2txyewy";
    private const string Recorder = "App.StepsRecorder~~~~0.0.1.0";
    private const string RecorderPackage = "Microsoft-Windows-StepsRecorder-Package~31bf3856ad364e35~amd64~~10.0.26100.1";
    private const string Store = "Microsoft.WindowsStore";

    private static RemoveTestImage CreateImage()
    {
        var image = new RemoveTestImage();
        image.Dism.Appx.AddRange([Appx(Store), Appx("Microsoft.VCLibs.140.00"), Appx("Contoso.Poste")]);
        image.Dism.Capabilities.Add(Capability(Recorder));
        image.Dism.Features.Add(Feature("Printing-Foundation-Features"));
        image.Inventory.SystemApps.Add(new ImageSystemAppInfo(PrintDialog) { SizeBytes = 300 });
        image.Inventory.Packages.Add(new ImageCbsPackageInfo(RecorderPackage) { State = 112 });
        image.Inventory.Services.AddRange(
        [
            new ImageServiceInfo("RpcSs") { DisplayName = "Appel de procédure distante", StartMode = ServiceStartMode.Automatic },
            new ImageServiceInfo("Spooler") { DisplayName = "Spouleur d'impression", StartMode = ServiceStartMode.Automatic, Dependencies = ["RpcSs"] },
            new ImageServiceInfo("Fax") { DisplayName = "Télécopie", StartMode = ServiceStartMode.Manual, Dependencies = ["Spooler"] },
            new ImageServiceInfo("PrintNotify") { DisplayName = "Notifications d'impression", StartMode = ServiceStartMode.Manual, Dependencies = ["RpcSs"] },
        ]);
        image.Inventory.Dependencies = new ImageDependencyFacts
        {
            Apps =
            [
                new ImageAppManifest("Microsoft.VCLibs.140.00", @"Program Files\WindowsApps\Microsoft.VCLibs.140.00_14.0.0.0_x64__8wekyb3d8bbwe") { IsFramework = true, Version = new Version(14, 0) },
                new ImageAppManifest("Contoso.Poste", @"Program Files\WindowsApps\Contoso.Poste_1.0.0.0_x64__8wekyb3d8bbwe") { Dependencies = [("Microsoft.VCLibs.140.00", new Version(14, 0))] },
            ],
            Packages = [new ImagePackageManifest(RecorderPackage) { SizeBytes = 4096, Capabilities = [Recorder] }],
        };
        return image;
    }

    private static async Task<ComponentsViewModel> OpenAsync(RemoveTestImage image)
    {
        var page = image.Host.Get<ComponentsViewModel>();
        await page.OnActivatedAsync();
        return page;
    }

    private static async Task<ServicesViewModel> OpenServicesAsync(RemoveTestImage image)
    {
        var page = image.Host.Get<ServicesViewModel>();
        await page.OnActivatedAsync();
        await page.Reading;
        return page;
    }

    private static ComponentRow Row(ComponentsViewModel page, string identity) =>
        page.AllRows.First(r => r.IsInImage && (r.Identity == identity || r.Identities.Any(i => i.StartsWith(identity, StringComparison.OrdinalIgnoreCase))));

    [Fact]
    public void Une_fonction_protegee_garde_ce_qu_il_lui_faut_et_le_dit() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        var row = Row(page, PrintDialog);
        page.Selection = [row];
        page.RemoveCommand.Execute(null);
        Assert.Equal(RemovalState.Removed, row.State);

        var printing = page.Protections.Rows.Single(r => r.Id == "printing");
        printing.IsProtected = true;
        Assert.Equal(["printing"], image.Session.Preset.Components.Protect);
        Assert.Equal(RemovalState.Kept, row.State);
        Assert.Equal("Conservé pour l'impression", row.Choice);
        Assert.StartsWith("Conservé : Windows.PrintDialog", printing.Effect, StringComparison.Ordinal);
        Assert.Equal("1 fonction protégée, 1 élément conservé", page.Protections.Summary);
        Assert.Equal("0 élément retiré", page.Summary);

        // La demande est toujours dans le preset : décocher la fonction suffit à la rétablir.
        Assert.NotEmpty(image.Session.Preset.Components.RemoveSystemApps);
        printing.IsProtected = false;
        Assert.Empty(image.Session.Preset.Components.Protect);
        Assert.Equal(RemovalState.Removed, row.State);
        Assert.Null(printing.Effect);
    });

    [Fact]
    public void La_case_d_une_ligne_conservee_annule_la_demande() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        image.Session.Preset.Components.Protect.Add("printing");
        var page = await OpenAsync(image);
        var row = Row(page, PrintDialog);
        row.IsRemoved = true;
        Assert.Equal("Conservé pour l'impression", row.Choice);
        Assert.NotEmpty(image.Session.Preset.Components.RemoveSystemApps);
        row.IsRemoved = true;
        Assert.Empty(image.Session.Preset.Components.RemoveSystemApps);
        Assert.Null(row.Choice);
    });

    [Fact]
    public void Une_option_ecartee_par_une_fonction_protegee_le_dit() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        page.TrimComponentStore = true;
        Assert.Null(page.TrimNote);
        var updates = page.Protections.Rows.Single(r => r.Id == "windows-update");
        updates.IsProtected = true;
        Assert.Equal("Conservé pour Windows Update", page.TrimNote);
        Assert.Null(page.UnhideNote);
        Assert.True(page.TrimComponentStore);
        updates.IsProtected = false;
        Assert.Null(page.TrimNote);
    });

    [Fact]
    public void Une_fonction_en_entraine_d_autres_et_montre_ses_sources() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        var domain = page.Protections.Rows.Single(r => r.Id == "domain");
        domain.IsProtected = true;
        var network = page.Protections.Rows.Single(r => r.Id == "network");
        Assert.False(network.IsProtected);
        Assert.Equal($"Nécessaire à : {domain.Name}", network.Effect);

        domain.IsExpanded = true;
        Assert.Contains(domain.Contents, c => c.Type == "Services" && c.Items.Contains("Netlogon", StringComparison.Ordinal) && c.Source is { Length: > 0 });
        page.Protections.SearchText = "spooler";
        Assert.Contains(page.Protections.Rows, r => r.Id == "printing");
        Assert.DoesNotContain(page.Protections.Rows, r => r.Id == "domain");
        page.Protections.Selection = page.Protections.Rows.ToList();
        page.Protections.ToggleSelectionCommand.Execute(null);
        Assert.Contains("printing", image.Session.Preset.Components.Protect);
    });

    [Fact]
    public void Un_ensemble_dit_ce_qu_une_fonction_protegee_lui_retire() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        image.Host.Get<RemovalCatalogs>().Bundles = new BundleCatalog(
        [
            new RemovalBundle { Id = "impression", Name = "Impression", RemoveSystemApps = ["Windows.PrintDialog_*"], RemovePaths = [@"Windows\Contoso"], DisableServices = ["Spooler"] },
        ]);
        image.Session.Preset.Components.RemoveBundles.Add("impression");
        image.Session.Preset.Components.Protect.Add("printing");
        var page = await OpenAsync(image);
        var bundle = page.AllRows.Single(r => r.IsBundle);
        bundle.IsExpanded = true;
        Assert.Equal("Conservé pour l'impression", bundle.Parts.Single(p => p.Type == "Application système").Note);
        Assert.Equal("Conservé pour l'impression", bundle.Parts.Single(p => p.Type == "Service désactivé").Note);
        Assert.Null(bundle.Parts.Single(p => p.Type == "Fichier").Note);

        var services = await OpenServicesAsync(image);
        var spooler = services.AllRows.Single(r => r.Name == "Spooler");
        Assert.Null(spooler.PlannedMode);
        Assert.Equal("Conservé pour l'impression", spooler.Choice);
        page.Protections.Rows.Single(r => r.Id == "printing").IsProtected = false;
        await services.OnActivatedAsync();
        Assert.Equal("Désactivé : Impression", spooler.Choice);
    });

    [Fact]
    public void Natif_ne_montre_ni_les_valeurs_ni_les_services_desactives_d_un_ensemble_ampute() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        RegistryOperation[] values = [new() { Kind = RegistryOperationKind.SetValue, Key = @"HKLM\SOFTWARE\Contoso", Name = "Mode", Data = "1" }];
        image.Host.Get<RemovalCatalogs>().Bundles = new BundleCatalog(
        [
            new RemovalBundle { Id = "lot", Name = "Lot", RemoveAppx = [Store], RemovePaths = [@"Windows\Contoso"], DisableServices = ["Spooler"], Registry = [.. values] },
            new RemovalBundle { Id = "applis", Name = "Applis", RemoveAppx = [Store], DisableServices = ["Fax"], Registry = [.. values] },
        ]);
        var page = await OpenAsync(image);
        page.Level = RemovalLevel.Native;
        foreach (var bundle in page.AllRows.Where(r => r.IsBundle))
        {
            bundle.IsExpanded = true;
        }

        Assert.Equal(["Application"], page.AllRows.Single(r => r.IsBundle && r.Name == "Lot").Parts.Select(p => p.Type));
        Assert.Equal(3, page.AllRows.Single(r => r.IsBundle && r.Name == "Applis").Parts.Count);
    });

    /// <summary>Un ensemble dont rien ne part n'est pas compté, ni la taille de ses fichiers.</summary>
    [Fact]
    public void Un_ensemble_laisse_en_place_n_est_pas_compte() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        image.Host.Get<RemovalCatalogs>().Bundles = new BundleCatalog(
        [
            new RemovalBundle { Id = "fichiers", Name = "Fichiers", RemovePaths = [@"Windows\Web", @"Windows\WinSxS\Backup"], DisableServices = ["Fax"] },
            new RemovalBundle { Id = "maj", Name = "Mises à jour", RemoveServices = ["wuauserv"], RemoveTasks = [@"\Microsoft\Windows\WindowsUpdate\*"], Registry = [new() { Kind = RegistryOperationKind.SetValue, Key = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", Name = "NoAutoUpdate", Data = "1" }] },
        ]);
        image.Inventory.AddFile(@"Windows\Web\a.jpg", 10).AddFile(@"Windows\WinSxS\Backup\b", 1000);
        image.Session.Preset.Components.RemoveBundles.AddRange(["fichiers", "maj"]);
        var page = await OpenAsync(image);
        var files = page.AllRows.Single(r => r.IsBundle && r.Name == "Fichiers");
        var updates = page.AllRows.Single(r => r.IsBundle && r.Name == "Mises à jour");
        Assert.Equal((RemovalState.Removed, RemovalState.Removed, 1010L), (files.State, updates.State, page.RemovedSize));

        page.Level = RemovalLevel.KeepUpdates;
        Assert.Equal((RemovalState.Partial, 10L), (files.State, page.RemovedSize));
        Assert.Equal((RemovalState.None, "Exclu : mises à jour conservées"), (updates.State, updates.Choice));
        Assert.StartsWith("1 ensemble, ", page.Summary, StringComparison.Ordinal);
        updates.IsExpanded = true;
        Assert.All(updates.Parts, p => Assert.Equal("Exclu : mises à jour conservées", p.Note));

        page.Level = RemovalLevel.Native;
        Assert.Equal((RemovalState.None, "Exclu : natif"), (files.State, files.Choice));
        Assert.Equal("0 élément retiré", page.Summary);
        Assert.Null(page.RemovedSize);

        page.Level = RemovalLevel.Unlimited;
        page.Protections.Rows.Single(r => r.Id == "windows-update").IsProtected = true;
        Assert.Equal((RemovalState.Kept, "Conservé pour Windows Update"), (updates.State, updates.Choice));

        // La case annule la demande.
        updates.IsRemoved = true;
        Assert.Equal(["fichiers"], image.Session.Preset.Components.RemoveBundles);
    });

    [Fact]
    public void Un_niveau_masque_ce_qu_il_exclut_et_compte_les_retraits_ecartes() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        page.Selection = [Row(page, PrintDialog), Row(page, "Microsoft-Windows-StepsRecorder-Package"), Row(page, Recorder)];
        page.RemoveCommand.Execute(null);
        image.Session.Preset.Components.TrimComponentStore = true;
        image.Session.Preset.Components.CleanApps = true;
        Assert.False(image.Session.Preset.Components.BlockAppsReturn);
        page.BlockAppsReturn = true;
        Assert.True(image.Session.Preset.Components.BlockAppsReturn);
        Assert.Null(page.LevelNote);
        Assert.True(page.AllowsOldApps);

        page.SelectedTab = page.Tabs.Single(t => t.Group == ComponentGroup.Package);
        page.Level = RemovalLevel.Native;
        Assert.Equal(RemovalLevel.Native, image.Session.Preset.Components.Level);
        Assert.Equal("4 retraits dépassent ce niveau : ils ne sont pas faits.", page.LevelNote);
        Assert.False(page.AllowsOldApps);
        Assert.DoesNotContain(page.Tabs, t => t.Group is ComponentGroup.Package or ComponentGroup.SystemApp);
        Assert.Contains(page.Tabs, t => t.Group == ComponentGroup.Capability);
        Assert.Null(page.SelectedTab.Group);
        Assert.False(page.AllowsPackages);
        Assert.DoesNotContain(page.Rows, r => r.Group is ComponentGroup.Package or ComponentGroup.SystemApp);
        Assert.Equal("1 élément retiré", page.Summary);
        Assert.Equal(4, EffectiveRemovals.Of(image.Session.Preset).Excluded.Count);

        page.Level = RemovalLevel.KeepUpdates;
        Assert.Contains(page.Tabs, t => t.Group == ComponentGroup.SystemApp);
        Assert.DoesNotContain(page.Tabs, t => t.Group == ComponentGroup.Package);
        Assert.Equal("2 retraits dépassent ce niveau : ils ne sont pas faits.", page.LevelNote);

        page.Level = RemovalLevel.Unlimited;
        Assert.Null(page.LevelNote);
        Assert.Equal(["Tout", "Ensembles", "Applications", "Système", "Capacités", "Fonctionnalités", "Paquets", "Motifs", "Protections"], page.Tabs.Select(t => t.Label));
        Assert.Equal("3 éléments retirés", page.Summary);
    });

    [Fact]
    public void Le_niveau_natif_n_offre_pas_de_supprimer_un_service() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        image.Session.Preset.Services.Remove.Add("Fax");
        var page = await OpenServicesAsync(image);
        var fax = page.AllRows.Single(r => r.Name == "Fax");
        page.Selection = [fax];
        Assert.True(fax.IsRemoved);
        Assert.True(page.RemoveCommand.CanExecute(null));

        image.Session.Preset.Components.Level = RemovalLevel.Native;
        await page.OnActivatedAsync();
        Assert.False(page.AllowsRemoval);
        Assert.False(page.RemoveCommand.CanExecute(null));
        Assert.False(fax.IsRemoved);
        Assert.Equal("Exclu : natif", fax.Choice);
    });

    /// <summary>Un service, ou son fichier, dont dépend un service protégé n'est pas annoncé comme retiré.</summary>
    [Fact]
    public void Ce_dont_depend_un_service_protege_est_montre_conserve() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var services = image.Inventory.Services;
        services[services.FindIndex(s => s.Name == "RpcSs")] = new ImageServiceInfo("RpcSs") { Dependencies = ["Chaine"] };
        services.Add(new ImageServiceInfo("Chaine") { ServiceDll = @"%SystemRoot%\system32\chaine.dll" });
        image.Inventory.Dependencies = new ImageDependencyFacts { Services = services };
        image.Inventory.AddFile(@"Windows\System32\chaine.dll", 5).AddFile(@"Windows\System32\autre.dll", 5);
        image.Session.Preset.Services.Remove.AddRange(["Chaine", "Fax"]);
        image.Session.Preset.Components.RemovePaths.AddRange([@"Windows\System32\chaine.dll", @"Windows\System32\autre.dll"]);
        image.Session.Preset.Components.Protect.Add("printing");

        var page = await OpenServicesAsync(image);
        Assert.Equal("Conservé pour l'impression", page.AllRows.Single(r => r.Name == "Chaine").Choice);
        Assert.True(page.AllRows.Single(r => r.Name == "Fax").IsRemoved);

        var files = image.Host.Get<FilesViewModel>();
        await files.OnActivatedAsync();
        foreach (var folder in new[] { "Windows", @"Windows\System32" })
        {
            files.Explorer.Rows.Single(r => r.Path == folder).IsExpanded = true;
            await files.Explorer.Loading;
        }

        Assert.Equal(RemovalState.Kept, files.Explorer.Rows.Single(r => r.Name == "chaine.dll").State);
        Assert.Equal(RemovalState.Removed, files.Explorer.Rows.Single(r => r.Name == "autre.dll").State);
    });

    [Fact]
    public void Les_liens_de_la_ligne_choisie_sont_montres_et_recherches() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        page.Selection = [Row(page, "Microsoft.VCLibs.140.00")];
        Assert.Contains("Contoso.Poste", page.Links.RequiredBy, StringComparison.Ordinal);
        Assert.False(page.Links.HasWarning);
        page.Selection = [Row(page, "Contoso.Poste")];
        Assert.Contains("VCLibs", page.Links.DependsOn, StringComparison.Ordinal);

        page.SearchText = "dépend de : vclibs";
        Assert.Contains(page.Rows, r => r.Identities.Any(i => i.StartsWith("Contoso.Poste", StringComparison.Ordinal)));
        page.SearchText = "nécessaire à: contoso.poste";
        Assert.All(page.Rows, r => Assert.Contains("VCLibs", r.Identities[0], StringComparison.Ordinal));
        Assert.NotEmpty(page.Rows);
        page.SearchText = string.Empty;
        Assert.True(page.Rows.Count > 3);
    });

    [Fact]
    public void Un_retrait_dont_un_autre_element_a_besoin_propose_les_deux_suites() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        var library = Row(page, "Microsoft.VCLibs.140.00");
        page.Selection = [library];
        page.RemoveCommand.Execute(null);
        Assert.Contains("Contoso.Poste", page.Links.Warning, StringComparison.Ordinal);
        Assert.True(page.Links.CanRemoveToo);

        page.Links.RemoveTooCommand.Execute(null);
        Assert.Equal(RemovalState.Removed, Row(page, "Contoso.Poste").State);
        Assert.DoesNotContain("Contoso.Poste", page.Links.Warning ?? string.Empty, StringComparison.Ordinal);

        page.Selection = [Row(page, "Contoso.Poste")];
        page.RestoreCommand.Execute(null);
        page.Selection = [library];
        Assert.True(page.Links.HasWarning);
        page.Links.KeepCommand.Execute(null);
        Assert.Equal(RemovalState.None, library.State);
        Assert.Empty(image.Session.Preset.Components.RemoveAppx);
        Assert.False(page.Links.HasWarning);
    });

    [Fact]
    public void Garder_un_element_d_un_ensemble_laisse_partir_le_reste() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        image.Host.Get<RemovalCatalogs>().Bundles = new BundleCatalog([new RemovalBundle { Id = "lot", Name = "Lot", RemoveAppx = ["Microsoft.VCLibs.*", Store] }]);
        var page = await OpenAsync(image);
        var bundle = page.AllRows.Single(r => r.IsBundle);
        bundle.IsRemoved = true;
        Assert.Contains("Contoso.Poste", page.Links.Warning, StringComparison.Ordinal);
        page.Links.KeepCommand.Execute(null);
        Assert.Equal(["lot"], image.Session.Preset.Components.RemoveBundles);
        Assert.Equal(RemovalState.Kept, Row(page, "Microsoft.VCLibs.140.00").State);
        Assert.Equal(RemovalState.Removed, Row(page, Store).State);
        Assert.DoesNotContain("Contoso.Poste", page.Links.Warning ?? string.Empty, StringComparison.Ordinal);
    });

    [Fact]
    public void Un_service_demarre_sans_celui_qui_part_si_l_utilisateur_retire_la_dependance() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenServicesAsync(image);
        page.Selection = [page.AllRows.Single(r => r.Name == "Spooler")];
        Assert.False(page.Links.CanCut);
        page.RemoveCommand.Execute(null);
        Assert.Contains("Télécopie", page.Links.Warning, StringComparison.Ordinal);
        Assert.True(page.Links.CanCut);
        Assert.Empty(image.Session.Preset.Services.RemoveDependencies);

        page.Links.CutCommand.Execute(null);
        var removal = Assert.Single(image.Session.Preset.Services.RemoveDependencies);
        Assert.Equal("Fax", removal.Name);
        Assert.Equal(["Spooler"], removal.Dependencies);
        Assert.DoesNotContain("Télécopie", page.Links.Warning ?? string.Empty, StringComparison.Ordinal);
        Assert.False(page.Links.CanCut);
        Assert.Null(page.AllRows.Single(r => r.Name == "Spooler").Warning);

        var fax = page.AllRows.Single(r => r.Name == "Fax");
        Assert.True(fax.IsChosen);
        Assert.Equal("Sans dépendre de Spooler", fax.Choice);
        page.Selection = [fax];
        page.ResetCommand.Execute(null);
        Assert.Empty(image.Session.Preset.Services.RemoveDependencies);
        Assert.NotNull(page.AllRows.Single(r => r.Name == "Spooler").Warning);
    });

    [Fact]
    public void Les_services_montrent_leurs_liens_et_les_suites_d_un_retrait() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenServicesAsync(image);
        var spooler = page.AllRows.Single(r => r.Name == "Spooler");
        page.Selection = [spooler];
        Assert.Contains("Télécopie", page.Links.RequiredBy, StringComparison.Ordinal);
        Assert.Equal("Appel de procédure distante", page.Links.DependsOn);

        page.DisableCommand.Execute(null);
        Assert.Contains("Télécopie", page.Links.Warning, StringComparison.Ordinal);
        page.Links.KeepCommand.Execute(null);
        Assert.Empty(image.Session.Preset.Services.Changes);
        Assert.False(page.Links.HasWarning);

        page.RemoveCommand.Execute(null);
        page.Links.RemoveTooCommand.Execute(null);
        Assert.Contains("Fax", image.Session.Preset.Services.Remove);

        page.SearchText = "dépend de : rpcss";
        Assert.Contains(page.Rows, r => r.Name == "PrintNotify");
        Assert.DoesNotContain(page.Rows, r => r.Name == "RpcSs");
    });

    [Fact]
    public void Les_manifestes_donnent_la_taille_des_capacites_et_des_paquets() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        var page = await OpenAsync(image);
        var capability = Row(page, Recorder);
        var package = Row(page, "Microsoft-Windows-StepsRecorder-Package");
        Assert.Equal(4096, capability.Size);
        Assert.Equal(4096, package.Size);
        page.Selection = [capability, Row(page, PrintDialog)];
        Assert.Equal("2 sélectionnés", page.SelectionSummary);
        Assert.Equal(4396, page.SelectionSize);
        page.Selection = [capability];
        Assert.Null(page.SelectionSummary);

        // Lus une seule fois par image, pour les deux pages.
        await OpenServicesAsync(image);
        Assert.Single(image.Inventory.Calls, c => c.StartsWith("ReadDependencies", StringComparison.Ordinal));
    });

    [Fact]
    public void Sans_image_les_liens_du_catalogue_restent_disponibles() => UiThread.Run(async () =>
    {
        using var image = new RemoveTestImage(mounted: false);
        var page = await OpenAsync(image);
        page.SearchText = "nécessaire à : impression";
        page.Selection = [Assert.Single(page.Rows, r => r.Identity == PrintDialog)];
        Assert.Contains("Impression", page.Links.RequiredBy, StringComparison.Ordinal);
    });

    [Fact]
    public void Les_taches_et_les_fichiers_suivent_les_memes_retraits() => UiThread.Run(async () =>
    {
        using var image = CreateImage();
        const string job = @"\Microsoft\Windows\Printing\EduPrintProv";
        image.Inventory.Tasks.Add(new ImageTaskInfo(job));
        image.Inventory.AddFile(@"Windows\System32\spool\drivers\x.dll", 10).AddFile(@"Windows\Web\a.jpg", 10);
        var components = image.Session.Preset.Components;
        components.RemoveTasks.Add(job);
        components.RemovePaths.AddRange([@"Windows\System32\spool", @"Windows\Web"]);
        components.Protect.Add("printing");

        var tasks = image.Host.Get<TasksViewModel>();
        await tasks.OnActivatedAsync();
        Assert.Contains(tasks.Rows, r => r.Choice == "Conservée pour l'impression");

        var files = image.Host.Get<FilesViewModel>();
        await files.OnActivatedAsync();
        files.Explorer.Rows.First(r => r.Path == "Windows").IsExpanded = true;
        await files.Explorer.Loading;
        Assert.Equal(RemovalState.Removed, files.Explorer.Rows.First(r => r.Path == @"Windows\Web").State);
        files.Explorer.Rows.First(r => r.Path == @"Windows\System32").IsExpanded = true;
        await files.Explorer.Loading;
        var spool = files.Explorer.Rows.First(r => r.Path == @"Windows\System32\spool");
        Assert.Equal("Conservé pour l'impression", spool.Choice);
    });
}
