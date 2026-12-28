using System.Text;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Desktop;

public class NetworkViewModelTests
{
    private const string Folder = DesktopBench.Folder + @"\";

    private static T Selected<T>(AdditionListViewModel list)
        where T : AdditionRowViewModel => Assert.IsType<T>(list.Selected);

    private static void Click(AdditionListViewModel list, int action = 0) => list.Actions[action].Command.Execute(null);

    [Fact]
    public void Le_sujet_l_expiration_et_le_magasin_viennent_du_certificat() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        bench.Inputs
            .AddBytes(Folder + "racine.cer", DesktopSamples.Certificate(isAuthority: true))
            .AddBytes(Folder + "emettrice.cer", DesktopSamples.Certificate("Contoso Issuing", from: 2015, until: 2020, isAuthority: true, authority: "Contoso Root CA"))
            .AddBytes(Folder + "invalide.cer", "bonjour"u8.ToArray());
        var page = await bench.OpenAsync<NetworkViewModel>();
        page.Certificates.AddPaths!([Folder + "racine.cer", Folder + "emettrice.cer", Folder + "invalide.cer"]);
        await page.AddingCertificates;
        await page.Inspection;

        Assert.Equal(["Contoso Root CA", "Contoso Issuing", "invalide.cer"], page.Certificates.Rows.Select(r => r.Name));
        Assert.Equal([CertificateStoreKind.Root, CertificateStoreKind.IntermediateAuthority, CertificateStoreKind.Root], bench.Preset.Additions.Certificates.Select(c => c.Store));
        var root = (CertificateViewModel)page.Certificates.Rows[0];
        Assert.Equal(("Contoso Root CA", 2044), (root.Certificates[0].Issuer, root.Certificates[0].ValidUntil.Year));
        Assert.Null(root.Attention);
        Assert.False(root.Password.IsVisible);
        Assert.Contains("2044", root.Extra, StringComparison.Ordinal);

        var expired = page.Certificates.Rows[1];
        Assert.Equal(IssueSeverity.Warning, expired.Attention?.Severity);
        Assert.StartsWith("Expiré le", expired.Attention?.Message, StringComparison.Ordinal);
        Assert.Equal(IssueSeverity.Error, page.Certificates.Rows[2].Attention?.Severity);

        expired.IsEnabled = false;
        await page.Inspection;
        Assert.Null(expired.Attention);
        Assert.False(bench.Preset.Additions.Certificates[1].Enabled);
    });

    [Fact]
    public void Le_mot_de_passe_d_un_pfx_est_chiffre_et_essaye() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        bench.Inputs.AddBytes(Folder + "poste.pfx", DesktopSamples.Certificate("poste.contoso.com", "secret"));
        var page = await bench.OpenAsync<NetworkViewModel>();
        bench.Files.Enqueue(Folder + "poste.pfx");
        Click(page.Certificates, 1);
        await page.Inspection;
        var row = Selected<CertificateViewModel>(page.Certificates);
        Assert.Equal(CertificateStoreKind.Personal, row.Store);
        Assert.True(row.Password.IsVisible);
        Assert.False(row.HasCertificates);

        row.Password.Text = "faux";
        await page.Inspection;
        Assert.NotNull(row.Password.Issue);
        row.Password.Text = "secret";
        await page.Inspection;
        Assert.Null(row.Attention);
        Assert.Equal("poste.contoso.com", row.Name);
        Assert.True(row.Certificates[0].HasPrivateKey);

        var password = bench.Preset.Additions.Certificates[0].Password!;
        Assert.Equal((SecretStorage.Protected, "test"), (password.Storage, password.Protector));
        Assert.DoesNotContain("\"secret\"", NtlikeJson.Serialize(bench.Preset), StringComparison.Ordinal);
    });

    [Fact]
    public void Un_secret_ne_devient_clair_que_par_choix() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench(canProtect: false);
        var page = await bench.OpenAsync<NetworkViewModel>();
        Click(page.Wifi);
        var key = Selected<WifiProfileViewModel>(page.Wifi).Key;
        Assert.False(key.ShowText);
        Assert.DoesNotContain(key.Keepings, k => k.Value == SecretKeeping.Protected);

        key.Keeping = SecretKeeping.Prompt;
        Assert.Equal(SecretStorage.Prompt, bench.Preset.Additions.WifiProfiles[0].Key?.Storage);
        key.Keeping = SecretKeeping.Environment;
        key.Variable = "WIFI_KEY";
        Assert.Equal((SecretStorage.Environment, "WIFI_KEY"), (bench.Preset.Additions.WifiProfiles[0].Key!.Storage, bench.Preset.Additions.WifiProfiles[0].Key!.Data));
        key.Keeping = SecretKeeping.Plain;
        Assert.True(key.ShowText);
        key.Text = "motdepasse";
        Assert.Equal(SecretStorage.Plain, bench.Preset.Additions.WifiProfiles[0].Key?.Storage);
        key.Keeping = SecretKeeping.None;
        Assert.Null(bench.Preset.Additions.WifiProfiles[0].Key);
    });

    [Fact]
    public void Un_secret_enregistre_n_est_pas_montre() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench(new Preset { Additions = { WifiProfiles = { new WifiProfileAddition { Ssid = "A", Key = SecretValue.FromProtected("test", "eérte"), } } } });
        var page = await bench.OpenAsync<NetworkViewModel>();
        var key = Selected<WifiProfileViewModel>(page.Wifi).Key;
        Assert.True(key.IsStored);
        Assert.Empty(key.Text);
        Assert.Equal(SecretKeeping.Protected, key.Keeping);
        Assert.False(bench.TakeDirty());
    });

    [Fact]
    public void Un_reseau_se_saisit_ou_vient_d_un_fichier() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        bench.Inputs.AddText(Folder + "invites.xml", DesktopSamples.WifiProfile);
        var page = await bench.OpenAsync<NetworkViewModel>();
        Click(page.Wifi);
        var row = Selected<WifiProfileViewModel>(page.Wifi);
        row.Ssid.Text = " Contoso ";
        row.Security = WifiSecurity.Open;
        row.Hidden = true;
        row.AutoConnect = false;
        var item = bench.Preset.Additions.WifiProfiles[0];
        Assert.Equal((" Contoso ", WifiSecurity.Open, true, false), (item.Ssid, item.Security, item.Hidden, item.AutoConnect));
        Assert.False(row.Key.IsVisible);
        row.Security = WifiSecurity.Wpa3Personal;
        row.Key.Text = "court";
        await page.Inspection;
        Assert.NotNull(row.Key.Issue);
        row.Key.Text = "assez-longue";
        await page.Inspection;
        Assert.Null(row.Attention);

        row.UseFile = true;
        Assert.False(row.Ssid.IsVisible);
        await page.Inspection;
        Assert.NotNull(row.Attention);
        bench.Files.Enqueue(Folder + "invites.xml");
        row.File.ActionCommand!.Execute(null);
        await page.Inspection;
        Assert.Equal(@"{preset}\invites.xml", item.ProfileFile);
        Assert.Equal(("Contoso-Invités", "WPA2 personnel"), (row.Name, row.Kind));
        Assert.Null(row.Attention);

        bench.Inputs.AddText(Folder + "chiffre.xml", DesktopSamples.WifiProfile.Replace("<protected>false", "<protected>true", StringComparison.Ordinal));
        bench.Files.Enqueue(Folder + "chiffre.xml");
        row.File.ActionCommand!.Execute(null);
        await page.Inspection;
        Assert.Equal("Clé illisible sur un autre poste.", row.Attention?.Message);

        row.UseForm = true;
        Assert.Null(item.ProfileFile);
        Assert.True(bench.TakeDirty());
    });

    [Fact]
    public void Tous_les_champs_d_une_regle_s_ecrivent() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        var page = await bench.OpenAsync<NetworkViewModel>();
        Click(page.Firewall);
        var row = Selected<FirewallRuleViewModel>(page.Firewall);
        row.RuleName.Text = "Règle";
        row.Direction = FirewallDirection.Outbound;
        row.Action = FirewallAction.Block;
        row.Protocol = FirewallProtocol.Udp;
        row.LocalPorts.Text = "53";
        row.RemotePorts.Text = "5000-5010";
        row.RemoteAddresses.Text = "LocalSubnet";
        row.Program.Text = @"C:\a.exe";
        row.Service.Text = "Dnscache";
        row.OnPublic = false;
        row.IsEnabled = false;
        var item = bench.Preset.Additions.FirewallRules[0];
        Assert.Equal(("Règle", FirewallDirection.Outbound, FirewallAction.Block, FirewallProtocol.Udp), (item.Name, item.Direction, item.Action, item.Protocol));
        Assert.Equal(("53", "5000-5010", "LocalSubnet", @"C:\a.exe", "Dnscache"), (item.LocalPorts, item.RemotePorts, item.RemoteAddresses, item.Program, item.Service));
        Assert.Equal((FirewallProfiles.Domain | FirewallProfiles.Private, false), (item.Profiles, item.Enabled));

        row.IsEnabled = true;
        row.OnDomain = false;
        row.OnPrivate = false;
        await page.Inspection;
        Assert.NotNull(row.ProfilesIssue.Issue);
        row.OnDomain = true;
        row.LocalPorts.Text = "99999";
        await page.Inspection;
        Assert.NotNull(row.LocalPorts.Issue);

        // Des ports déjà écrits restent visibles : ils gênent la règle.
        row.Protocol = FirewallProtocol.IcmpV4;
        Assert.True(row.LocalPorts.IsVisible);
        row.LocalPorts.Text = string.Empty;
        Assert.False(row.LocalPorts.IsVisible);
        Assert.True(bench.TakeDirty());
    });

    [Fact]
    public void Chaque_regle_courante_est_valable() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        var page = await bench.OpenAsync<NetworkViewModel>();
        foreach (var template in page.Firewall.Templates)
        {
            page.Firewall.AddTemplateCommand.Execute(template);
        }

        await page.Inspection;
        Assert.Equal(FirewallRuleViewModel.Templates.Count, bench.Preset.Additions.FirewallRules.Count);

        // La dernière attend son programme : le moteur prévient qu'elle bloquerait tout.
        Assert.All(page.Firewall.Rows.SkipLast(1), r => Assert.Null(r.Attention));
    });

    [Fact]
    public void Hosts_se_saisit_et_s_importe() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        bench.Inputs.AddText(Folder + "hosts", "# commentaire\r\n127.0.0.1 localhost # local\r\nfd00::5\tsrv srv.contoso.com\r\nligne sans adresse\r\n");
        var page = await bench.OpenAsync<NetworkViewModel>();
        bench.Files.Enqueue(Folder + "hosts");
        Click(page.Hosts, 1);
        await page.ImportHostsCommand.ExecutionTask!;
        Assert.Equal(["127.0.0.1 localhost", "fd00::5 srv srv.contoso.com"], bench.Preset.Additions.Hosts.Select(h => h.Address + " " + string.Join(' ', h.Names)));

        var row = Selected<HostsEntryViewModel>(page.Hosts);
        row.Names.Text = "a, b;c  d";
        row.Address.Text = "10.0.0.999";
        await page.Inspection;
        Assert.Equal(["a", "b", "c", "d"], bench.Preset.Additions.Hosts[0].Names);
        Assert.NotNull(row.Address.Issue);

        bench.Inputs.AddText(Folder + "vide.txt", "rien");
        page.Hosts.AddPaths!([Folder + "vide.txt", Folder + "absent"]);
        await page.ImportingHosts;
        Assert.Equal(2, bench.Host.Dialogs.Messages.Count(m => m.Kind == "error"));
        Assert.Equal(2, bench.Preset.Additions.Hosts.Count);
    });

    [Fact]
    public void Une_variable_se_definit_se_complete_ou_se_supprime() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        var page = await bench.OpenAsync<NetworkViewModel>();
        Click(page.Variables);
        var row = Selected<EnvironmentVariableViewModel>(page.Variables);
        row.VariableName.Text = "Path";
        row.Mode = EnvironmentVariableMode.Append;
        row.Value.Text = @"C:\Outils";
        await page.Inspection;
        var item = bench.Preset.Additions.EnvironmentVariables[0];
        Assert.Equal(("Path", EnvironmentVariableMode.Append, @"C:\Outils"), (item.Name, item.Mode, item.Value));
        Assert.Null(row.Attention);
        row.Mode = EnvironmentVariableMode.Remove;
        Assert.False(row.Value.IsVisible);
        Assert.Empty(row.Extra);
    });

    [Fact]
    public void Le_pilote_d_une_imprimante_est_lu_dans_son_inf() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        bench.Inputs.AddText(Folder + "laser.inf", DesktopSamples.PrinterInf);
        var page = await bench.OpenAsync<NetworkViewModel>();
        bench.Files.Enqueue(Folder + "laser.inf");
        Click(page.Printers, 1);
        await page.Inspection;
        var row = Selected<PrinterViewModel>(page.Printers);
        Assert.Equal(["Contoso Laser 4000 PCL6", "Contoso Laser 4000 PS"], row.Drivers);
        Assert.True(row.HasDrivers);
        row.Driver = "Contoso Laser 4000 PS";
        row.PrinterName.Text = "Accueil";
        row.Host.Text = "10.0.0.20";
        await page.Inspection;
        var item = bench.Preset.Additions.Printers[0];
        Assert.Equal(("Accueil", "10.0.0.20", "Contoso Laser 4000 PS", @"{preset}\laser.inf"), (item.Name, item.Host, item.DriverName, item.DriverInf));
        Assert.Null(row.Attention);

        // Une imprimante partagée n'a besoin de rien d'autre.
        Click(page.Printers);
        row = Selected<PrinterViewModel>(page.Printers);
        row.PrinterName.Text = @"\\serveur\compta";
        await page.Inspection;
        Assert.Null(row.Attention);
        Assert.True(row.IsShared);
        Assert.False(row.Host.IsVisible || row.DriverName.IsVisible || row.DriverInf.IsVisible || row.HasDrivers);
    });

    [Fact]
    public void Le_seul_pilote_d_un_inf_est_choisi() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        bench.Inputs.AddText(Folder + "un.inf", DesktopSamples.PrinterInf.Replace("\"Contoso Laser 4000 PS\"=INSTALL,USBPRINT\\Contoso4000PS", string.Empty, StringComparison.Ordinal));
        var page = await bench.OpenAsync<NetworkViewModel>();
        page.Printers.AddPaths!([Folder + "un.inf"]);
        await page.Inspection;
        Assert.Equal("Contoso Laser 4000 PCL6", bench.Preset.Additions.Printers[0].DriverName);
    });

    [Fact]
    public void Le_contenu_d_une_strategie_est_lu_sans_montrer_les_secrets() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        bench.Inputs.AddBytes(Folder + "Registry.pol", DesktopSamples.Policy((@"Software\Policies\Contoso", "Actif", 4, 1), (@"Software\Policies\Contoso", "Password", 1, "azerty")));
        var page = await bench.OpenAsync<NetworkViewModel>();
        bench.Files.Enqueue(Folder + "Registry.pol");
        Click(page.Policies, 1);
        await page.Inspection;
        var row = Selected<GroupPolicyViewModel>(page.Policies);
        Assert.True(row.IsFile);
        Assert.Equal("2 valeurs", row.Extra);
        Assert.Equal((@"HKLM\SOFTWARE\Policies\Contoso", "Actif", "1"), (row.Content!.Values[0].Key.Replace("Software", "SOFTWARE", StringComparison.Ordinal), row.Content.Values[0].Name, row.Content.Values[0].Data));
        Assert.Equal("***", row.Content.Values[1].Data);
        row.Scope = GroupPolicyScope.User;
        await page.Inspection;
        Assert.Equal(GroupPolicyScope.User, bench.Preset.Additions.Policies[0].Scope);
        Assert.StartsWith("HKCU", row.Content.Values[0].Key, StringComparison.Ordinal);
        Assert.Null(row.Attention);
    });

    [Fact]
    public void Une_sauvegarde_de_gpo_montre_son_nom_et_ses_deux_parties() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        const string backup = Folder + @"gpo\{6A1D2F5E-3C14-4F0B-9C3B-2B7A6E3C9D11}";
        bench.Inputs
            .AddText(backup + @"\bkupInfo.xml", "<BackupInst xmlns=\"http://www.microsoft.com/GroupPolicy/GPOOperations/Manifest\"><GPODisplayName><![CDATA[Postes]]></GPODisplayName></BackupInst>")
            .AddBytes(backup + @"\DomainSysvol\GPO\Machine\registry.pol", DesktopSamples.Policy((@"Software\A", "M", 4, 1)))
            .AddBytes(backup + @"\DomainSysvol\GPO\User\registry.pol", DesktopSamples.Policy((@"Software\A", "U", 4, 1)));
        var page = await bench.OpenAsync<NetworkViewModel>();
        bench.Folders.Enqueue(backup);
        Click(page.Policies, 2);
        await page.Inspection;
        var row = Selected<GroupPolicyViewModel>(page.Policies);
        Assert.Equal(("Postes", "Dossier", "2 valeurs"), (row.Name, row.Kind, row.Extra));
        Assert.False(row.IsFile);
        Assert.Equal(@"{preset}\gpo\{6A1D2F5E-3C14-4F0B-9C3B-2B7A6E3C9D11}", bench.Preset.Additions.Policies[0].Path);
    });

    [Fact]
    public void Chaque_liste_accepte_un_element_libre_et_compte_les_siens() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        var page = await bench.OpenAsync<NetworkViewModel>();
        AdditionListViewModel[] lists = [page.Drives, page.Certificates, page.Wifi, page.Firewall, page.Hosts, page.Variables, page.Printers, page.Policies];
        foreach (var list in lists)
        {
            Assert.Equal(list.Title, list.Header);
            Click(list);
            Assert.Equal(list.Title + " (1)", list.Header);
            Assert.Equal("Sans nom", list.Selected?.Name);
        }

        await page.Inspection;
        Assert.All(lists, l => Assert.NotNull(l.Selected?.Attention));
        Selected<CertificateViewModel>(page.Certificates).File.Text = @"\\serveur\pki\racine.cer";
        Assert.Equal(@"\\serveur\pki\racine.cer", bench.Preset.Additions.Certificates[0].Path);
    });

    [Fact]
    public void Annuler_un_choix_n_ajoute_rien() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        var page = await bench.OpenAsync<NetworkViewModel>();
        foreach (var action in new[] { page.Certificates, page.Wifi, page.Hosts, page.Printers, page.Policies }.SelectMany(l => l.Actions.Skip(1)))
        {
            action.Command.Execute(null);
        }

        Assert.Equal(0, page.Certificates.Count + page.Wifi.Count + page.Hosts.Count + page.Printers.Count + page.Policies.Count);
        Assert.False(bench.TakeDirty());
    });

    [Fact]
    public void Un_autre_preset_remplace_les_listes() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench(new Preset { Additions = { Hosts = { new HostsEntry { Address = "10.0.0.1", Names = { "a" } } } } });
        var page = await bench.OpenAsync<NetworkViewModel>();
        var old = Selected<HostsEntryViewModel>(page.Hosts);
        bench.Session.LoadPreset(new Preset { Additions = { Printers = { new PrinterAddition { Name = @"\\a\b" } } } }, null);
        await page.Inspection;
        Assert.Empty(page.Hosts.Rows);
        Assert.Equal("Imprimantes (1)", page.Printers.Header);
        Assert.False(bench.TakeDirty());
        Assert.NotSame(old, page.Hosts.Selected);
    });

    [Fact]
    public void Le_fichier_hosts_garde_les_lignes_valables() =>
        Assert.Equal(["10.0.0.1"], HostsText.Parse("\uFEFF#x\n10.0.0.1 a\n10.0.0.2\nnom 10.0.0.3\n").Select(h => h.Address));
}
