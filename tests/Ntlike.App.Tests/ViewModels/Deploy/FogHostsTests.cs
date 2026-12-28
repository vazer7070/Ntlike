using System.Net;
using System.Text;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.ViewModels.Deploy;

/// <summary>Postes et tâches de la page « FOG ».</summary>
public class FogHostsTests
{
    private const int HostsTab = 2;
    private const int TasksTab = 3;

    // ----- Liste -----

    [Fact]
    public void List_IsReadOnceVisible_AndCanBeSearched() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var image = host.Site.AddImage("Windows 11");
        var group = host.Site.AddGroup("Salles");
        var first = host.Site.AddHost("PC-SALLE-01", "0a:1b:2c:00:00:01", "OptiPlex 7020", image, group);
        host.Site.Add("macaddressassociation", new() { ["hostID"] = first, ["mac"] = "0a:1b:2c:00:00:f1", ["primary"] = false });
        host.Site.Named("host", "PC-SALLE-01")["lastping"] = "2026-12-22 08:14:00";
        host.Site.Named("host", "PC-SALLE-01")["pingstatuscode"] = "111";
        host.Site.AddHost("PC-ACCUEIL", "0a:1b:2c:00:00:02", "Latitude 5450");
        host.Site.AddHost("inconnu", "0a:1b:2c:00:00:03");
        host.Site.Named("host", "inconnu")["pending"] = true;
        var page = await host.ConnectAsync();
        await page.OnActivatedAsync();
        Assert.DoesNotContain("host", host.Site.Reads);

        page.SelectedTab = HostsTab;
        await FogHost.WaitAsync(() => page.Hosts.IsLoaded);

        Assert.Equal(["inconnu", "PC-ACCUEIL", "PC-SALLE-01"], page.Hosts.Hosts.Select(h => h.Name));
        var row = page.Hosts.Hosts[2];
        Assert.Equal(("0a:1b:2c:00:00:01 +1", "OptiPlex 7020", "Windows 11", "Salles", "En ligne"), (row.Mac, row.Model, row.Image, row.Groups, row.State));
        Assert.Equal(("À approuver", "Jamais"), (page.Hosts.Hosts[0].State, page.Hosts.Hosts[0].LastContactText));

        page.Hosts.Search = "00:F1";
        Assert.Equal(["PC-SALLE-01"], page.Hosts.Hosts.Select(h => h.Name));
        Assert.Equal("1 sur 3 postes", page.Hosts.CountText);
        page.Hosts.Search = "latitude";
        Assert.Equal(["PC-ACCUEIL"], page.Hosts.Hosts.Select(h => h.Name));
    });

    /// <summary>La règle du preset ne vaut que pour les postes de ses groupes ; l'inventaire de FOG ne nomme qu'un disque.</summary>
    [Fact]
    public void Disk_IsTheOneFogWillErase_WithTheRuleOfThePreset() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var group = host.Site.AddGroup("Salles");
        host.Site.AddHost("PC-1", "0a:1b:2c:00:00:01", "OptiPlex 7020", null, group);
        host.Site.AddHost("PC-2", "0a:1b:2c:00:00:02", "OptiPlex 7020");
        foreach (var inventory in host.Site.All("inventory"))
        {
            inventory["hdmodel"] = "Samsung SSD 980";
            inventory["hdserial"] = "S64D";
        }

        var page = await host.ConnectAsync();
        await page.Hosts.RefreshAsync();
        Assert.Equal(["Samsung SSD 980", "Samsung SSD 980"], page.Hosts.Hosts.Select(h => h.Disk.Text));

        page.Image.PublishNow.Groups.Text = "salles";
        page.Image.PublishNow.TargetDisk.Choice = TargetDiskChoice.Largest;
        page.Hosts.OnVisibleChanged(true);
        Assert.Equal(["Le plus grand", "Samsung SSD 980"], page.Hosts.Hosts.Select(h => h.Disk.Text));
        Assert.Equal("Disque inventorié : Samsung SSD 980", page.Hosts.Hosts[0].Disk.Detail);
    });

    [Fact]
    public void Targets_AreTheCheckedHosts_OtherwiseTheSelectedOne() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var page = await LoadAsync(host, 3);
        Assert.False(page.Hosts.EditCommand.CanExecute(null));
        Assert.Equal(false, page.Hosts.AllChecked);

        page.Hosts.SelectedHost = page.Hosts.Hosts[0];
        Assert.Equal("PC-01", page.Hosts.TargetText);
        page.Hosts.Hosts[1].IsChecked = true;
        Assert.Equal("PC-02", page.Hosts.TargetText);
        Assert.Null(page.Hosts.AllChecked);
        page.Hosts.AllChecked = true;
        Assert.Equal("3 postes choisis", page.Hosts.TargetText);

        // La relecture garde les cases.
        await page.Hosts.RefreshAsync();
        Assert.Equal(3, page.Hosts.Targets.Count);
    });

    [Fact]
    public void Hosts_AreDeletedAfterOneQuestion() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var page = await LoadAsync(host, 3);
        page.Hosts.Hosts[0].IsChecked = true;
        page.Hosts.Hosts[1].IsChecked = true;

        host.Dialogs.ConfirmAnswer = false;
        await page.Hosts.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(3, host.Site.All("host").Count);

        host.Dialogs.ConfirmAnswer = true;
        await page.Hosts.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(["PC-03"], page.Hosts.Hosts.Select(h => h.Name));
        Assert.Equal(["Supprimer 2 postes de FOG ?", "Supprimer 2 postes de FOG ?"], host.Dialogs.Messages.Select(m => m.Message));
    });

    [Fact]
    public void OneRefusedHost_DoesNotStopTheOthers() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var page = await LoadAsync(host, 3);
        page.Hosts.AllChecked = true;
        var refused = host.Site.Named("host", "PC-02")["id"];
        host.Site.Intercept = (method, route) => method == HttpMethod.Delete && route == "host/" + refused
            ? FakeFogSite.Problem(HttpStatusCode.Forbidden, "auth.scope_insufficient", "Forbidden")
            : null;

        await page.Hosts.DeleteCommand.ExecuteAsync(null);

        Assert.Equal(["PC-02"], page.Hosts.Hosts.Select(h => h.Name));
        Assert.Equal("PC-02 : Ce compte FOG n'a pas ce droit.", page.Hosts.Operation.Error);
    });

    [Fact]
    public void PendingHosts_AreApproved() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var page = await LoadAsync(host, 2);
        Assert.False(page.Hosts.HasPending);
        host.Site.Named("host", "PC-02")["pending"] = true;
        await page.Hosts.RefreshAsync();
        page.Hosts.AllChecked = true;

        await page.Hosts.ApproveCommand.ExecuteAsync(null);

        Assert.StartsWith("PUT host/", Assert.Single(host.Site.Writes), StringComparison.Ordinal);
        Assert.Equal("0", host.Site.Named("host", "PC-02")["pending"]!.ToString());
    });

    // ----- Formulaire -----

    [Fact]
    public void NewHost_IsCreatedWithItsImageGroupsSnapinsAndDomain() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var image = host.Site.AddImage("Windows 11");
        host.Site.AddSnapin("7-Zip");
        var preset = host.Host.Session.Preset;
        preset.Domain.Domain = "exemple.fr";
        preset.Domain.Username = "svc-jonction";
        preset.Domain.OrganizationalUnit = "OU=Postes,DC=exemple,DC=fr";
        preset.Domain.Password = SecretValue.FromPlain("Azerty-1234!");
        var page = await LoadAsync(host, 0);
        page.Hosts.AddCommand.Execute(null);
        var form = Assert.IsType<FogHostFormViewModel>(page.Hosts.Panel);
        Assert.False(page.Hosts.IsListVisible);
        Assert.Equal((true, false, "Nouveau poste"), (form.IsNew, form.IsBulk, form.Title));

        form.Name = "PC-NEUF";
        form.Macs = "pas une adresse";
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Adresse MAC invalide : « pas ».", form.Operation.Error);

        form.Macs = "0A-1B-2C-00-00-09\r\n0a:1b:2c:00:00:0a";
        form.Image.Text = "Windows 11";
        form.Groups.Text = "Salles";
        form.Snapins.Text = "7-Zip";
        await form.UsePresetDomainCommand.ExecuteAsync(null);
        await form.SaveCommand.ExecuteAsync(null);

        Assert.Null(form.Operation.Error);
        Assert.Null(page.Hosts.Panel);
        var created = host.Site.Named("host", "PC-NEUF");
        Assert.Equal((image.ToString(), "exemple.fr", "svc-jonction"), (created["imageID"]!.ToString(), created["ADDomain"]!.ToString(), created["ADUser"]!.ToString()));
        Assert.Contains("0a:1b:2c:00:00:0a", page.Hosts.Hosts[0].Macs);
        Assert.Equal("Salles", page.Hosts.Hosts[0].Groups);
        Assert.Contains("Salles", host.Connection.Lists.Groups.Select(g => g.Name));
        Assert.DoesNotContain("Azerty", host.Log, StringComparison.Ordinal);
        Assert.False(host.Host.Session.IsDirty);
    });

    [Fact]
    public void EditedHost_ShowsItsValues_AndLeavesOrJoinsGroups() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var image = host.Site.AddImage("Windows 11");
        var rooms = host.Site.AddGroup("Salles");
        host.Site.AddGroup("Accueil");
        var snapin = host.Site.AddSnapin("7-Zip");
        var id = host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01", null, image, rooms);
        host.Site.Add("snapinassociation", new() { ["hostID"] = id, ["snapinID"] = snapin });
        var record = host.Site.Named("host", "PC-01");
        (record["useAD"], record["ADDomain"], record["description"]) = ("1", "exemple.fr", "Salle 1");
        var page = await LoadAsync(host, 0);
        page.Hosts.SelectedHost = page.Hosts.Hosts[0];
        await page.Hosts.EditCommand.ExecuteAsync(null);
        var form = Assert.IsType<FogHostFormViewModel>(page.Hosts.Panel);

        Assert.Equal(("PC-01", "Salle 1", "Windows 11", "Salles", "7-Zip"), (form.Name, form.Description, form.Image.Text, form.Groups.Text, form.Snapins.Text));
        Assert.Equal((true, "exemple.fr"), (form.JoinsDomain, form.Domain));

        form.Name = "PC-SALLE-01";
        form.Groups.Text = "Accueil";
        form.Snapins.Text = string.Empty;
        form.Image.Text = string.Empty;
        await form.SaveCommand.ExecuteAsync(null);

        Assert.Null(form.Operation.Error);
        var row = Assert.Single(page.Hosts.Hosts);
        Assert.Equal(("PC-SALLE-01", "Accueil", string.Empty), (row.Name, row.Groups, row.Image));
        Assert.Empty(host.Site.All("snapinassociation"));
    });

    [Fact]
    public void SeveralHosts_ChangeOnlyWhatIsFilledIn() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var image = host.Site.AddImage("Windows 11");
        host.Site.AddSnapin("7-Zip");
        var rooms = host.Site.AddGroup("Salles");
        host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01", null, null, rooms);
        host.Site.AddHost("PC-02", "0a:1b:2c:00:00:02", null, null, rooms);
        host.Site.Named("host", "PC-01")["description"] = "À garder";
        var page = await LoadAsync(host, 0);
        page.Hosts.AllChecked = true;
        await page.Hosts.EditCommand.ExecuteAsync(null);
        var form = Assert.IsType<FogHostFormViewModel>(page.Hosts.Panel);
        Assert.Equal((true, "2 postes", "Inchangée", null), (form.IsBulk, form.Title, form.Image.Placeholder, form.JoinsDomain));

        form.Image.Text = "Windows 11";
        form.Groups.Text = "Accueil";
        form.RemovedGroups.Text = "Salles";
        form.Snapins.Text = "7-Zip";
        await form.SaveCommand.ExecuteAsync(null);

        Assert.Null(form.Operation.Error);
        Assert.All(page.Hosts.Hosts, h => Assert.Equal(("Windows 11", "Accueil"), (h.Image, h.Groups)));
        Assert.Equal(2, host.Site.All("snapinassociation").Count);
        Assert.Equal("À garder", host.Site.Named("host", "PC-01")["description"]!.ToString());
        Assert.Equal(image.ToString(), host.Site.Named("host", "PC-02")["imageID"]!.ToString());
        Assert.Equal("0", host.Site.Named("host", "PC-02")["useAD"]!.ToString());
    });

    /// <summary>Un snapin affecté dans l'interface web depuis la connexion reste affecté, et se montre.</summary>
    [Fact]
    public void EditedHost_KeepsASnapinCreatedSinceTheConnection() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var old = host.Site.AddSnapin("Ancien");
        var id = host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01");
        host.Site.Add("snapinassociation", new() { ["hostID"] = id, ["snapinID"] = old });
        var page = await LoadAsync(host, 0);
        host.Site.Add("snapinassociation", new() { ["hostID"] = id, ["snapinID"] = host.Site.AddSnapin("Nouveau") });
        host.Site.Named("host", "PC-01")["imageID"] = host.Site.AddImage("Image récente");

        page.Hosts.SelectedHost = page.Hosts.Hosts[0];
        await page.Hosts.EditCommand.ExecuteAsync(null);
        var form = Assert.IsType<FogHostFormViewModel>(page.Hosts.Panel);
        Assert.Equal(("Ancien; Nouveau", "Image récente"), (form.Snapins.Text, form.Image.Text));

        host.Site.Writes.Clear();
        form.Description = "bureau 12";
        await form.SaveCommand.ExecuteAsync(null);

        Assert.Null(form.Operation.Error);
        Assert.Equal(2, host.Site.All("snapinassociation").Count);
        Assert.Contains("bureau 12", Assert.Single(host.Site.Writes), StringComparison.Ordinal);
    });

    /// <summary>Liste des snapins illisible : ceux du poste sont montrés par leur numéro, et seul celui qu'on efface est retiré.</summary>
    [Fact]
    public void EditedHost_ShowsAnUnknownSnapinByItsNumber_AndRemovesOnlyTheErasedOne() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var (first, second) = (host.Site.AddSnapin("7-Zip"), host.Site.AddSnapin("VLC"));
        var id = host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01");
        host.Site.Add("snapinassociation", new() { ["hostID"] = id, ["snapinID"] = first });
        host.Site.Add("snapinassociation", new() { ["hostID"] = id, ["snapinID"] = second });
        host.Site.Intercept = (method, path) => method == HttpMethod.Get && System.Text.RegularExpressions.Regex.IsMatch(path, @"(^|/)snapin(\?|$)")
            ? FakeFogSite.Problem(System.Net.HttpStatusCode.InternalServerError, "error", "Panne")
            : null;
        var page = await LoadAsync(host, 0);
        page.Hosts.SelectedHost = page.Hosts.Hosts[0];
        await page.Hosts.EditCommand.ExecuteAsync(null);
        var form = Assert.IsType<FogHostFormViewModel>(page.Hosts.Panel);
        Assert.Equal($"{first}; {second}", form.Snapins.Text);

        form.Snapins.Text = $"{second}";
        await form.SaveCommand.ExecuteAsync(null);

        Assert.Null(form.Operation.Error);
        Assert.Equal(second.ToString(System.Globalization.CultureInfo.InvariantCulture), Assert.Single(host.Site.All("snapinassociation"))["snapinID"]!.ToString());
    });

    /// <summary>Une valeur changée ailleurs entre l'ouverture et l'enregistrement n'est pas remise à son ancien état.</summary>
    [Fact]
    public void EditedHost_SendsOnlyWhatChanged() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01");
        var page = await LoadAsync(host, 0);
        page.Hosts.SelectedHost = page.Hosts.Hosts[0];
        await page.Hosts.EditCommand.ExecuteAsync(null);
        var form = Assert.IsType<FogHostFormViewModel>(page.Hosts.Panel);
        host.Site.Named("host", "PC-01")["description"] = "Écrite ailleurs";

        host.Site.Writes.Clear();
        form.JoinsDomain = true;
        form.Domain = "exemple.fr";
        await form.SaveCommand.ExecuteAsync(null);

        Assert.Null(form.Operation.Error);
        var record = host.Site.Named("host", "PC-01");
        Assert.Equal(("Écrite ailleurs", "1", "exemple.fr"), (record["description"]!.ToString(), record["useAD"]!.ToString(), record["ADDomain"]!.ToString()));
        var write = Assert.Single(host.Site.Writes);
        Assert.DoesNotContain("macs", write, StringComparison.Ordinal);
        Assert.DoesNotContain("\"name\"", write, StringComparison.Ordinal);

        host.Site.Writes.Clear();
        page.Hosts.SelectedHost = page.Hosts.Hosts[0];
        await page.Hosts.EditCommand.ExecuteAsync(null);
        await ((FogHostFormViewModel)page.Hosts.Panel!).SaveCommand.ExecuteAsync(null);
        Assert.Empty(host.Site.Writes);
    });

    [Fact]
    public void ReadingTheHostsAgain_AlsoReadsTheLists() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var page = await LoadAsync(host, 0);
        host.Site.AddSnapin("Nouveau");
        await page.Hosts.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Nouveau", Assert.Single(host.Connection.Lists.Snapins).Name);
    });

    /// <summary>Un dock se marque et se rétablit depuis la fiche ; il reste à l'hôte.</summary>
    [Fact]
    public void DockOfAHost_IsIgnoredThenUsedAgain() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var id = host.Site.AddHost("PC-01", "00:50:b6:00:00:01");
        host.Site.Add("macaddressassociation", new() { ["hostID"] = id, ["mac"] = "a4:00:00:00:00:01", ["primary"] = false });
        var page = await LoadAsync(host, 0);

        var form = await EditAsync();
        Assert.Contains("00:50:b6:00:00:01", form.Docks.Suggestions);
        form.Docks.Text = "00:50:B6";
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Null(form.Operation.Error);
        var (dock, own) = (host.Site.All("macaddressassociation")[0], host.Site.All("macaddressassociation")[1]);
        Assert.Equal(("1", "1", "0", "1"), (dock["imageIgnore"]!.ToString(), dock["clientIgnore"]!.ToString(), dock["primary"]!.ToString(), own["primary"]!.ToString()));

        form = await EditAsync();
        Assert.Equal("00:50:b6:00:00:01", form.Docks.Text);
        form.Docks.Text = string.Empty;
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Equal(("0", "0"), (dock["imageIgnore"]!.ToString(), dock["clientIgnore"]!.ToString()));

        form = await EditAsync();
        form.Docks.Text = "00:50";
        await form.SaveCommand.ExecuteAsync(null);
        Assert.Contains("Adresse de dock invalide", form.Operation.Error, StringComparison.Ordinal);

        async Task<FogHostFormViewModel> EditAsync()
        {
            page.Hosts.SelectedHost = page.Hosts.Hosts[0];
            await page.Hosts.EditCommand.ExecuteAsync(null);
            return Assert.IsType<FogHostFormViewModel>(page.Hosts.Panel);
        }
    });

    /// <summary>Un poste que l'extension n'a pas pu nommer se voit en tête de liste, avec sa raison.</summary>
    [Fact]
    public void HostWithoutItsName_IsShownFirst() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Site.AddHost("a40000000009", "a4:00:00:00:00:09");
        host.Site.Named("host", "a40000000009")["description"] = "[NTLike] a renommer : nom UCA40000000009 deja pris. ";
        var page = await LoadAsync(host, 2);
        var first = page.Hosts.Hosts[0];
        Assert.Equal(("a40000000009", "À renommer", true), (first.Name, first.State, first.NeedsAction));
        Assert.Contains("deja pris", first.StateDetail, StringComparison.Ordinal);
        Assert.Null(page.Hosts.Hosts[1].StateDetail);
    });

    // ----- Appliquer aux postes -----

    [Fact]
    public void PresetIsAppliedToTheHostsOfItsGroups_AfterTheirDifferencesAreShown() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var (image, old) = (host.Site.AddImage("Win11"), host.Site.AddImage("Ancienne"));
        var rooms = host.Site.AddGroup("Salles");
        host.Site.AddHost("PC-01", "a4:00:00:00:00:01", null, old, rooms);
        host.Site.AddHost("PC-02", "a4:00:00:00:00:02", null, image, rooms);
        host.Site.AddHost("PC-03", "a4:00:00:00:00:03", null, old, rooms);
        host.Site.AddHost("AILLEURS", "a4:00:00:00:00:04", null, old);
        var page = await LoadAsync(host, 0);
        Assert.False(page.Hosts.ApplyPresetCommand.CanExecute(null));

        host.Host.Session.Preset.Name = "Win11";
        page.Image.PublishNow.Groups.Text = "Salles";
        page.Hosts.OnVisibleChanged(true);
        await page.Hosts.ApplyPresetCommand.ExecuteAsync(null);
        var panel = Assert.IsType<FogHostSyncViewModel>(page.Hosts.Panel);
        Assert.Null(panel.Operation.Error);
        Assert.Equal(["PC-01", "PC-03"], panel.Rows.Select(r => r.Name));
        Assert.StartsWith("Image : ", panel.Rows[0].Changes, StringComparison.Ordinal);
        Assert.Equal("2 à corriger, 1 conforme(s)", panel.Summary);
        Assert.False(panel.CanRename);
        Assert.Empty(host.Site.Writes);

        // Seuls les hôtes cochés sont corrigés.
        panel.Rows[1].IsChecked = false;
        await panel.ApplyCommand.ExecuteAsync(null);
        Assert.Equal((image.ToString(), old.ToString()), (host.Site.Named("host", "PC-01")["imageID"]!.ToString(), host.Site.Named("host", "PC-03")["imageID"]!.ToString()));
        Assert.Equal(old.ToString(), host.Site.Named("host", "AILLEURS")["imageID"]!.ToString());
        Assert.Equal(["Corrigé", "À corriger"], panel.Rows.Select(r => r.State));
        Assert.Same(panel, page.Hosts.Panel);

        // Un choix changé demande une nouvelle vérification.
        panel.SendPassword = true;
        Assert.Null(panel.Summary);
        Assert.False(panel.ApplyCommand.CanExecute(null));
    });

    [Fact]
    public void A_group_that_is_not_on_the_server_is_said() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Site.AddHost("PC-01", "a4:00:00:00:00:01", null, host.Site.AddImage("Win11"), host.Site.AddGroup("Salles"));
        var page = await LoadAsync(host, 0);
        host.Host.Session.Preset.Name = "Win11";
        host.Host.Session.Preset.Deployment.Fog.Publish.Groups.AddRange(["Salles", "Salle 9"]);
        page.Hosts.OnVisibleChanged(true);

        await page.Hosts.ApplyPresetCommand.ExecuteAsync(null);

        Assert.Equal("1 conforme(s), groupe absent du serveur : Salle 9", Assert.IsType<FogHostSyncViewModel>(page.Hosts.Panel).Summary);
    });

    // ----- Importation -----

    [Fact]
    public void Import_ChangingThePrefixRequiresANewCheck() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var page = await LoadAsync(host, 0);
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "MAC\na4:bb:cc:01:02:03\n");
            page.Hosts.ImportCommand.Execute(null);
            var import = Assert.IsType<FogHostImportViewModel>(page.Hosts.Panel);
            await import.LoadAsync(file);
            Assert.Equal("a4bbcc010203", Assert.Single(import.Rows).Name);
            import.MacNamePrefix = "-A";
            Assert.False(import.CheckCommand.CanExecute(null));
            Assert.Empty(import.Rows);
            import.MacNamePrefix = "UC";
            Assert.False(import.ImportCommand.CanExecute(null));
            await import.CheckCommand.ExecuteAsync(null);
            Assert.Equal("UCA4BBCC010203", Assert.Single(import.Rows).Name);
            Assert.True(import.ImportCommand.CanExecute(null));
            Assert.Empty(host.Site.Writes);
        }
        finally
        {
            File.Delete(file);
        }
    });

    [Fact]
    public void Import_ShowsThatAHostChangesItsName() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01");
        var page = await LoadAsync(host, 0);
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "MAC\n0a:1b:2c:00:00:01\n");
            page.Hosts.ImportCommand.Execute(null);
            var import = Assert.IsType<FogHostImportViewModel>(page.Hosts.Panel);
            await import.LoadAsync(file);
            import.MacNamePrefix = "UC";
            await import.CheckCommand.ExecuteAsync(null);
            Assert.Equal("Déjà inscrit : PC-01", Assert.Single(import.Rows).State);

            import.UpdateExisting = true;
            await import.CheckCommand.ExecuteAsync(null);
            Assert.Equal("À renommer : PC-01 → UC0A1B2C000001", Assert.Single(import.Rows).State);
            await import.ImportCommand.ExecuteAsync(null);
        }
        finally
        {
            File.Delete(file);
        }

        Assert.Equal("UC0A1B2C000001", Assert.Single(page.Hosts.Hosts).Name);
    });

    [Fact]
    public void CsvFile_IsMappedCheckedThenImported() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Site.AddImage("Windows 11");
        host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01");
        var page = await LoadAsync(host, 0);
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(file, Encoding.Latin1.GetBytes("Machine;Adresse;Salle;Étage\nPC-01;0A1B2C000001;;\nPC-02;0A:1B:2C:00:00:02;Équipe;2\nPC-03;0A:1B;;\n"));
            page.Hosts.ImportCommand.Execute(null);
            var import = Assert.IsType<FogHostImportViewModel>(page.Hosts.Panel);
            Assert.False(import.ImportCommand.CanExecute(null));
            host.Dialogs.FilesToOpen.Enqueue(file);
            await import.BrowseCommand.ExecuteAsync(null);

            Map(import, FogHostField.Name, 0);
            Map(import, FogHostField.Macs, 1);
            Map(import, FogHostField.Groups, 2);
            import.Image.Text = "Windows 11";
            Assert.Empty(import.Rows);
            Assert.False(import.ImportCommand.CanExecute(null));

            await import.CheckCommand.ExecuteAsync(null);
            Assert.Equal(["Déjà inscrit", "À créer"], import.Rows.Take(2).Select(r => r.State));
            Assert.True(import.Rows[2].IsProblem);
            Assert.Equal("1 à créer, 1 déjà inscrits, 1 invalides", import.Summary);
            Assert.Equal("Non repris : Étage.", import.Ignored);
            Assert.Empty(host.Site.Writes);

            await import.ImportCommand.ExecuteAsync(null);
        }
        finally
        {
            File.Delete(file);
        }

        Assert.Null(page.Hosts.Panel);
        var created = page.Hosts.Hosts.Single(h => h.Name == "PC-02");
        Assert.Equal(("Équipe", "Windows 11"), (created.Groups, created.Image));

        static void Map(FogHostImportViewModel import, FogHostField field, int column) =>
            import.Columns.Concat(import.OtherColumns).Single(c => c.Field == field).Column = column;
    });

    // ----- Lancement -----

    [Fact]
    public void Task_IsLaunchedOnEachHost_ThenTheTasksAreShown() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var image = host.Site.AddImage("Windows 11");
        host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01", null, image);
        host.Site.AddHost("PC-02", "0a:1b:2c:00:00:02", null, image);
        var page = await LoadAsync(host, 0);
        page.Hosts.AllChecked = true;
        page.Hosts.LaunchCommand.Execute(null);
        var form = Assert.IsType<FogHostTaskViewModel>(page.Hosts.Panel);
        Assert.Equal("2 postes", form.TargetText);

        await form.StartCommand.ExecuteAsync(null);

        Assert.Null(form.Operation.Error);
        Assert.Equal("Déploiement : effacer le disque de 2 postes ?", Assert.Single(host.Dialogs.Messages).Message);
        Assert.Equal(2, host.Site.All("task").Count);
        Assert.Equal((TasksTab, FogTaskView.Active), (page.SelectedTab, page.Tasks.View));
        Assert.Null(page.Hosts.Panel);
    });

    /// <summary>FOG ignore l'image d'une tâche de poste : elle devient celle du poste, et la question le dit.</summary>
    [Fact]
    public void ChosenImage_BecomesTheOneOfEachHost_AfterOneQuestion() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var old = host.Site.AddImage("Windows 10");
        var image = host.Site.AddImage("Windows 11");
        host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01", null, old);
        host.Site.AddHost("PC-02", "0a:1b:2c:00:00:02", null, old);
        host.Site.AddHost("PC-03", "0a:1b:2c:00:00:03");
        host.Site.AddHost("PC-04", "0a:1b:2c:00:00:04", null, image);
        var page = await LoadAsync(host, 0);
        page.Hosts.AllChecked = true;
        page.Hosts.LaunchCommand.Execute(null);
        var form = Assert.IsType<FogHostTaskViewModel>(page.Hosts.Panel);
        form.Image.Text = "Windows 11";

        await form.StartCommand.ExecuteAsync(null);

        Assert.Null(form.Operation.Error);
        Assert.Equal(
            [
                "Déploiement : effacer le disque de 4 postes ?",
                "Image de 2 postes : « Windows 11 » au lieu de « Windows 10 ».",
                "Image de PC-03 : « Windows 11 », jusqu'ici sans image.",
            ],
            Assert.Single(host.Dialogs.Messages).Message.Split(Environment.NewLine));
        Assert.Equal(3, host.Site.Writes.Count(w => w.StartsWith("PUT host/", StringComparison.Ordinal)));
        Assert.All(host.Site.All("task"), t => Assert.Equal(image, (int)t["imageID"]!));
        Assert.All(page.Hosts.Hosts, h => Assert.Equal("Windows 11", h.Image));
    });

    [Fact]
    public void Capture_NamesEveryImageItReplaces() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01", null, host.Site.AddImage("Windows 10"));
        host.Site.AddHost("PC-02", "0a:1b:2c:00:00:02", null, host.Site.AddImage("Windows 11"));
        var page = await LoadAsync(host, 0);
        page.Hosts.AllChecked = true;
        page.Hosts.LaunchCommand.Execute(null);
        var form = Assert.IsType<FogHostTaskViewModel>(page.Hosts.Panel);
        form.TaskType = FogTaskTypes.Capture;
        host.Dialogs.ConfirmAnswer = false;

        await form.StartCommand.ExecuteAsync(null);

        Assert.Equal("Capture : remplacer les images « Windows 10 », « Windows 11 » du serveur ?", Assert.Single(host.Dialogs.Messages).Message);
        Assert.Empty(host.Site.Writes);
    });

    [Fact]
    public void ErasingTask_AsksOnce_AndDoesNothingWhenRefused() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var page = await LoadAsync(host, 1);
        page.Hosts.SelectedHost = page.Hosts.Hosts[0];
        page.Hosts.LaunchCommand.Execute(null);
        var form = Assert.IsType<FogHostTaskViewModel>(page.Hosts.Panel);
        form.TaskType = FogTaskTypes.FastWipe;
        host.Dialogs.ConfirmAnswer = false;

        await form.StartCommand.ExecuteAsync(null);

        Assert.True(form.IsErasing);
        Assert.Contains("effacer le disque de PC-01", Assert.Single(host.Dialogs.Messages).Message, StringComparison.Ordinal);
        Assert.Empty(host.Site.Writes);
    });

    [Fact]
    public void Multicast_NeedsAGroup_CreatedFromTheChosenHosts() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var image = host.Site.AddImage("Windows 11");
        host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01", null, image);
        var page = await LoadAsync(host, 0);
        page.Hosts.AllChecked = true;
        page.Hosts.LaunchCommand.Execute(null);
        var form = Assert.IsType<FogHostTaskViewModel>(page.Hosts.Panel);
        form.TaskType = FogTaskTypes.Multicast;
        await form.StartCommand.ExecuteAsync(null);
        Assert.Equal("Un déploiement multicast vise un groupe : donnez son nom.", form.Operation.Error);

        form.Group.Text = "Salle neuve";
        await form.StartCommand.ExecuteAsync(null);

        Assert.Null(form.Operation.Error);
        Assert.Equal("Déploiement multicast : effacer le disque de PC-01 et y mettre « Windows 11 » ?", Assert.Single(host.Dialogs.Messages).Message);
        Assert.Single(host.Site.All("groupassociation"));
        Assert.Contains("Salle neuve", host.Connection.Lists.Groups.Select(g => g.Name));
        Assert.Contains(host.Site.Writes, w => w.StartsWith("POST group/", StringComparison.Ordinal) && w.Contains("/task", StringComparison.Ordinal));
    });

    /// <summary>FOG répond par une erreur 500 muette quand un poste du groupe n'a pas d'image : l'application le dit avant.</summary>
    [Fact]
    public void GroupTask_NamesTheHostWithoutImage_AndAcceptsOneForTheTask() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var image = host.Site.AddImage("Windows 11");
        var rooms = host.Site.AddGroup("Salles");
        host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01", null, image, rooms);
        host.Site.AddHost("PC-02", "0a:1b:2c:00:00:02", null, null, rooms);
        var page = await LoadAsync(host, 0);
        page.Hosts.SelectedHost = page.Hosts.Hosts[0];
        page.Hosts.LaunchCommand.Execute(null);
        var form = Assert.IsType<FogHostTaskViewModel>(page.Hosts.Panel);
        form.TaskType = FogTaskTypes.Multicast;
        form.Group.Text = "Salles";
        await form.StartCommand.ExecuteAsync(null);
        Assert.Equal("PC-02 sans image : choisissez celle de la tâche.", form.Operation.Error);
        Assert.Empty(host.Dialogs.Messages);
        Assert.Empty(host.Site.Writes);

        form.Image.Text = "Windows 11";
        await form.StartCommand.ExecuteAsync(null);
        Assert.Null(form.Operation.Error);
        Assert.Contains("le disque du groupe Salles et y mettre « Windows 11 »", Assert.Single(host.Dialogs.Messages).Message, StringComparison.Ordinal);
    });

    [Fact]
    public void Task_CanBeScheduled_OnceOrRepeated() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var page = await LoadAsync(host, 1);
        page.Hosts.AllChecked = true;
        page.Hosts.LaunchCommand.Execute(null);
        var form = Assert.IsType<FogHostTaskViewModel>(page.Hosts.Panel);
        form.TaskType = FogTaskTypes.WakeUp;
        form.When = FogTaskWhen.Once;
        form.Date = DateTime.Today.AddDays(-1);
        await form.StartCommand.ExecuteAsync(null);
        Assert.Equal("Cette date est passée.", form.Operation.Error);
        form.Time = "vingt heures";
        await form.StartCommand.ExecuteAsync(null);
        Assert.Equal("Heure attendue, par exemple 20:00.", form.Operation.Error);

        form.When = FogTaskWhen.Recurring;
        form.Cron = "30 6 * * 1";
        await form.StartCommand.ExecuteAsync(null);

        Assert.Null(form.Operation.Error);
        var planned = Assert.Single(host.Site.All("scheduledtask"));
        Assert.Equal(("30", "6"), (planned["minute"]!.ToString(), planned["hour"]!.ToString()));

        page.Tasks.View = FogTaskView.Scheduled;
        await page.Tasks.RefreshAsync();
        Assert.Equal(("PC-01", "Répétée"), (page.Tasks.Rows[0].Target, page.Tasks.Rows[0].State));
    });

    // ----- Tâches -----

    [Fact]
    public void Tasks_AreReadAgainOnlyWhileVisible() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var image = host.Site.AddImage("Windows 11");
        var id = host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01", null, image);
        host.Site.AddTask(id, FogTaskTypes.Deploy, percent: "10");
        var page = await host.ConnectAsync();
        page.Tasks.Interval = TimeSpan.FromMilliseconds(5);
        page.SelectedTab = TasksTab;
        await page.OnActivatedAsync();
        await FogHost.WaitAsync(() => page.Tasks.Rows.Count == 1);
        var row = page.Tasks.Rows[0];
        Assert.Equal(("PC-01", "Déploiement", "Windows 11", 10.0), (row.Target, row.Type, row.Image, row.Percent));

        // La ligne suit la progression sans être remplacée : la sélection et les cases restent.
        row.IsChecked = true;
        host.Site.All("task")[0]["percent"] = "55";
        await FogHost.WaitAsync(() => row.Percent == 55);
        Assert.Same(row, page.Tasks.Rows[0]);

        var polling = page.Tasks.Polling;
        page.SelectedTab = 0;
        await polling;
        var reads = host.Site.Reads.Count;
        await Task.Delay(60);
        Assert.Equal(reads, host.Site.Reads.Count);

        page.SelectedTab = TasksTab;
        await FogHost.WaitAsync(() => host.Site.Reads.Count > reads + 2);
        page.OnDeactivated();
        await page.Tasks.Polling;
    });

    [Fact]
    public void Tasks_AreCancelled_InEveryList() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var id = host.Site.AddHost("PC-01", "0a:1b:2c:00:00:01");
        host.Site.AddTask(id, FogTaskTypes.AllSnapins);
        host.Site.Add("multicastsession", new() { ["name"] = "Salles", ["stateID"] = 3, ["percent"] = 63, ["clients"] = 24 });
        host.Site.Add("tasklog", new() { ["taskID"] = 9, ["stateID"] = 4, ["hostName"] = "PC-01", ["taskTypeName"] = "Deploy" });
        var page = await host.ConnectAsync();

        await page.Tasks.RefreshAsync();
        Assert.False(page.Tasks.CancelTasksCommand.CanExecute(null));
        page.Tasks.Rows[0].IsChecked = true;
        page.Tasks.Selected = page.Tasks.Rows[0];
        host.Dialogs.ConfirmAnswer = false;
        await page.Tasks.CancelTasksCommand.ExecuteAsync(null);
        Assert.Single(host.Site.All("task"));
        host.Dialogs.ConfirmAnswer = true;
        await page.Tasks.CancelTasksCommand.ExecuteAsync(null);
        Assert.True(page.Tasks.IsEmpty);

        page.Tasks.View = FogTaskView.Multicast;
        await page.Tasks.RefreshAsync();
        Assert.Equal(("Salles", 63.0, "24 postes"), (page.Tasks.Rows[0].Target, page.Tasks.Rows[0].Percent, page.Tasks.Rows[0].Detail));
        page.Tasks.Selected = page.Tasks.Rows[0];
        await page.Tasks.CancelTasksCommand.ExecuteAsync(null);
        Assert.Empty(host.Site.All("multicastsession"));

        page.Tasks.View = FogTaskView.History;
        await page.Tasks.RefreshAsync();
        Assert.Equal(("PC-01", "Déploiement", "Terminée"), (page.Tasks.Rows[0].Target, page.Tasks.Rows[0].Type, page.Tasks.Rows[0].State));
        page.Tasks.Selected = page.Tasks.Rows[0];
        Assert.False(page.Tasks.CancelTasksCommand.CanExecute(null));
    });

    [Fact]
    public void Tasks_HistoryIsReadOnce_AndTheSectionCanBeLeftAndShownAgain() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        host.Site.Add("tasklog", new() { ["taskID"] = 9, ["stateID"] = 4, ["hostName"] = "PC-01", ["taskTypeName"] = "Deploy" });
        var page = await host.ConnectAsync();
        page.Tasks.View = FogTaskView.History;
        page.SelectedTab = TasksTab;
        await page.OnActivatedAsync();
        await page.Tasks.Polling;
        Assert.Single(page.Tasks.Rows);

        page.SelectedTab = 0;
        page.SelectedTab = TasksTab;
        await page.Tasks.Polling;
        page.OnDeactivated();
        Assert.Single(page.Tasks.Rows);
    });

    [Fact]
    public void FailedRead_IsShown_ThenForgottenByTheNextOne() => UiThread.Run(async () =>
    {
        using var host = new FogHost();
        var page = await host.ConnectAsync();
        host.Site.Intercept = static (_, route) => route == "task/current" ? FakeFogSite.Problem(HttpStatusCode.InternalServerError, "server.error", "Oops") : null;
        await page.Tasks.RefreshAsync();
        Assert.Equal("FOG a répondu par une erreur (500).", page.Tasks.ReadError);

        host.Site.Intercept = null;
        await page.Tasks.RefreshAsync();
        Assert.Null(page.Tasks.ReadError);
    });

    /// <summary>Connexion, puis liste lue avec quelques postes.</summary>
    private static async Task<FogViewModel> LoadAsync(FogHost host, int count)
    {
        for (var i = 1; i <= count; i++)
        {
            host.Site.AddHost($"PC-{i:00}", $"0a:1b:2c:00:00:{i:00}");
        }

        var page = await host.ConnectAsync();
        await page.Hosts.RefreshAsync();
        Assert.Null(page.Hosts.Operation.Error);
        return page;
    }
}
