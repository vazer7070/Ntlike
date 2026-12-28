using Ntlike.App.Services;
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

/// <summary>Cartes, proxy et lecteurs réseau de la page « Réseau et sécurité ».</summary>
public class NetworkSettingsTests
{
    private static T Selected<T>(AdditionListViewModel list)
        where T : AdditionRowViewModel => Assert.IsType<T>(list.Selected);

    [Fact]
    public void Tous_les_champs_d_une_carte_s_ecrivent() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        var page = await bench.OpenAsync<NetworkViewModel>();
        page.Adapters.Actions[0].Command.Execute(null);
        await page.Inspection;
        var row = Selected<NetworkAdapterViewModel>(page.Adapters);
        Assert.Null(row.Attention);
        Assert.Equal(("Première carte connectée", "Automatique", "Tous"), (row.Name, row.Kind, row.Extra));

        row.Match.Text = "Intel(R) Ethernet";
        row.Computers.Text = "PC-1*, Numéro de série ; 00-11-22-33-44-55";
        row.Dhcp = false;
        row.Addresses.Text = "192.168.1.10/24 fd00::10/64";
        row.Gateways.Text = "192.168.1.1";
        row.DnsServers.Text = "192.168.1.2, 192.168.1.3;192.168.1.2";
        row.DnsSuffix.Text = "contoso.com";
        row.NewName.Text = "LAN";
        row.Metric.Text = "5";
        row.Mtu.Text = "1400";
        row.Vlan.Text = "20";
        row.Category = NetworkCategoryKind.Private;
        row.DisableIpv6 = row.DisableNetBios = row.WakeOnLan = true;
        var item = bench.Preset.Additions.NetworkAdapters[0];
        Assert.Equal(("Intel(R) Ethernet", false, "contoso.com", "LAN"), (item.Match, item.Dhcp, item.DnsSuffix, item.NewName));
        Assert.Equal(["PC-1*", "Numéro de série", "00-11-22-33-44-55"], item.Computers);
        Assert.Equal(["192.168.1.10/24", "fd00::10/64"], item.Addresses);
        Assert.Equal(["192.168.1.2", "192.168.1.3"], item.DnsServers);
        Assert.Equal((5, 1400, 20, NetworkCategoryKind.Private), (item.Metric, item.Mtu, item.Vlan, item.Category));
        Assert.True(item.DisableIpv6 && item.DisableNetBios && item.WakeOnLan);
        Assert.Equal("192.168.1.10/24, fd00::10/64", row.Kind);

        row.Metric.Text = "beaucoup";
        Assert.NotNull(row.Metric.Issue);
        row.Metric.Text = string.Empty;
        Assert.Null(item.Metric);
        Assert.Null(row.Metric.Issue);
        Assert.True(bench.TakeDirty());
    });

    [Fact]
    public void Les_remarques_d_une_carte_sont_a_cote_de_leur_champ() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        var page = await bench.OpenAsync<NetworkViewModel>();
        page.Adapters.Add([new NetworkAdapterAddition(), new NetworkAdapterAddition { Match = "Ethernet*" }]);
        var row = Selected<NetworkAdapterViewModel>(page.Adapters);
        row.Addresses.Text = "192.168.1.300/24";
        row.Gateways.Text = "passerelle";
        row.DnsServers.Text = "8.8.8";
        row.Vlan.Text = "5000";
        await page.Inspection;
        Assert.All([row.Addresses, row.Gateways, row.DnsServers, row.Vlan], f => Assert.NotNull(f.Issue));
        Assert.All([row.Addresses, row.Vlan], f => Assert.True(f.Issue!.Message.Length <= 120));

        // La jonction faite par le fichier de réponses lit l'adresse dans ce fichier : le motif n'y est pas possible.
        row.Addresses.Text = "192.168.1.30/24";
        row.Gateways.Text = row.DnsServers.Text = row.Vlan.Text = string.Empty;
        await page.Inspection;
        var before = row.Match.Issue ?? row.ItemIssue;
        bench.Preset.Unattend.Enabled = true;
        bench.Preset.Domain.Mode = DomainJoinMode.Unattend;
        bench.Preset.Domain.Domain = "contoso.com";
        row.Match.Text = "Eth*";
        await page.Inspection;
        Assert.Null(before);
        Assert.NotNull(row.Attention);
    });

    [Fact]
    public void Chaque_modele_est_valable() => UiThread.Run(async () =>
    {
        foreach (var index in Enumerable.Range(0, Math.Max(NetworkAdapterViewModel.Templates.Count, NetworkDriveViewModel.Templates.Count)))
        {
            using var bench = new DesktopBench();
            var page = await bench.OpenAsync<NetworkViewModel>();
            foreach (var list in new[] { page.Adapters, page.Drives }.Where(l => index < l.Templates.Count))
            {
                list.AddTemplateCommand.Execute(list.Templates[index]);
                await page.Inspection;

                // L'adresse fixe attend son poste, et le compte commun son mot de passe.
                var expected = list.Selected is NetworkDriveViewModel { Extra: not "Compte de chacun" } or NetworkAdapterViewModel { Dhcp: false };
                Assert.True(expected ? list.Selected!.Attention?.Severity == IssueSeverity.Warning : list.Selected!.Attention is null, list.Templates[index].Label + " : " + list.Selected!.Attention?.Message);
            }
        }
    });

    [Fact]
    public void Les_reglages_de_cet_ordinateur_sont_repris() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        var page = await bench.OpenAsync<NetworkViewModel>();
        page.Adapters.Actions[1].Command.Execute(null);
        page.Drives.Actions[1].Command.Execute(null);
        page.Proxy.UseThisComputerCommand.Execute(null);
        Assert.Equal(3, bench.Host.Dialogs.Messages.Count(m => m.Kind == "error"));
        Assert.False(bench.TakeDirty());

        bench.Computer.Cards.Add(LocalNetwork.Create("Ethernet", [0, 0x11, 0x22, 0x33, 0x44, 0x55], dhcp: false, ["192.168.1.10/24"], ["192.168.1.1"], ["192.168.1.2"], " "));
        bench.Computer.Drives.Add(new NetworkDriveAddition { Letter = "S", Path = @"\\serveur\partage" });
        bench.Computer.Proxy = LocalNetwork.ToProxy("proxy:3128", "*.contoso.com;<local>;", null);
        page.Proxy.Scope = ProxyScope.NewAccounts;
        page.Adapters.Actions[1].Command.Execute(null);
        page.Drives.Actions[1].Command.Execute(null);
        page.Proxy.UseThisComputerCommand.Execute(null);
        await page.Inspection;
        var additions = bench.Preset.Additions;
        Assert.Equal(("00-11-22-33-44-55", false, null), (additions.NetworkAdapters[0].Match, additions.NetworkAdapters[0].Dhcp, additions.NetworkAdapters[0].DnsSuffix));
        Assert.Equal("S:", page.Drives.Selected!.Name);
        Assert.Equal(("proxy:3128", ProxyScope.NewAccounts, "Proxy (1)"), (additions.Proxy.Server, additions.Proxy.Scope, page.Proxy.Header));
        Assert.Equal(["*.contoso.com", "<local>"], page.Proxy.Exceptions.Items);
        Assert.Null(page.Adapters.Selected!.Attention ?? page.Drives.Selected.Attention ?? page.Proxy.Attention);
        Assert.True(bench.TakeDirty());
    });

    [Fact]
    public void Un_tableau_de_postes_s_importe() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        var page = await bench.OpenAsync<NetworkViewModel>();
        bench.Inputs.AddText(@"D:\parc.csv", "Poste;Adresse MAC;Adresse IP;Masque;Passerelle;DNS;Suffixe DNS;VLAN;Salle\r\nCAISSE-01;00:11:22:33:44:55;192.168.1.11;255.255.254.0;192.168.1.1;\"192.168.1.2;192.168.1.3\";contoso.com;20;Accueil\r\nCAISSE-02;;192.168.1.12;24;192.168.1.1;192.168.1.2;;;\r\n;;;;;;;;\r\nCAISSE-03;;;;;;;;\r\n");
        bench.Files.Enqueue(@"D:\parc.csv");
        page.Adapters.Actions[2].Command.Execute(null);
        await page.ImportAdaptersCommand.ExecutionTask!;
        await page.Inspection;
        var cards = bench.Preset.Additions.NetworkAdapters;
        Assert.Equal(["00:11:22:33:44:55|", "|CAISSE-02", "|CAISSE-03"], cards.Select(c => $"{c.Match}|{string.Join(',', c.Computers)}"));
        Assert.Equal(["192.168.1.11/23", "192.168.1.12/24", string.Empty], cards.Select(c => string.Join(',', c.Addresses)));
        Assert.Equal([false, false, true], cards.Select(c => c.Dhcp));
        Assert.Equal((20, "contoso.com", "192.168.1.1"), (cards[0].Vlan, cards[0].DnsSuffix, cards[0].Gateways[0]));
        Assert.Equal(["192.168.1.2", "192.168.1.3"], cards[0].DnsServers);
        Assert.All(page.Adapters.Rows, r => Assert.Null(r.Attention));
        Assert.True(bench.TakeDirty());

        bench.Inputs.AddText(@"D:\autre.csv", "a;b\r\n1;2\r\n");
        page.Adapters.AddPaths!([@"D:\autre.csv", @"D:\absent.csv"]);
        await page.ImportingAdapters;
        Assert.Equal(2, bench.Host.Dialogs.Messages.Count(m => m.Kind == "error"));
        Assert.Equal(3, cards.Count);
    });

    /// <summary>Séparateurs et noms de colonnes d'autres tableurs ; un masque faux reste visible.</summary>
    [Theory]
    [InlineData("Hostname,IP,Prefix\nPC,10.0.0.1,8", "|PC|10.0.0.1/8")]
    [InlineData("\uFEFFNuméro de série\tAdresse\nABC 1\t10.0.0.1/8 fd00::1/64", "|ABC 1|10.0.0.1/8,fd00::1/64")]
    [InlineData("mac;adresse;masque\n001122334455;10.0.0.1;255.0.255.0", "001122334455||10.0.0.1/255.0.255.0")]
    [InlineData("poste;adresse\nPC;10.0.0.1", "|PC|10.0.0.1")]
    [InlineData("poste;adresse", "")]
    [InlineData("adresse;dns\n10.0.0.1;10.0.0.2", "")]
    public void Un_tableau_se_lit(string text, string expected) =>
        Assert.Equal(expected, string.Join('\n', NetworkTable.Parse(text).Select(c => $"{c.Match}|{string.Join(',', c.Computers)}|{string.Join(',', c.Addresses)}")));

    [Fact]
    public void Une_carte_automatique_garde_son_nom()
    {
        var card = LocalNetwork.Create("Wi-Fi", [0, 1, 2, 3, 4, 5], dhcp: true, [], ["192.168.1.1"], [], "maison");
        Assert.Equal(("Wi-Fi", true, "maison"), (card.Match, card.Dhcp, card.DnsSuffix));
        Assert.Empty(card.Gateways);
        Assert.Null(LocalNetwork.ToProxy(" ", "<local>", null));
        Assert.Empty(LocalNetwork.ToProxy(null, "<local>", "http://proxy/proxy.pac")!.Exceptions);
    }

    /// <summary>La lecture réelle ne modifie rien et n'échoue sur aucun système.</summary>
    [Fact]
    public void Cet_ordinateur_se_lit()
    {
        var computer = new LocalNetwork();
        Assert.All(computer.ReadCards(), c => Assert.False(string.IsNullOrWhiteSpace(c.Match)));
        Assert.All(computer.ReadDrives(), d => Assert.Matches("^[A-Z]$", d.Letter));
        _ = computer.ReadProxy();
    }

    [Fact]
    public void Le_proxy_s_ecrit_et_se_verifie() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        var page = await bench.OpenAsync<NetworkViewModel>();
        var proxy = page.Proxy;
        Assert.Equal("Proxy", proxy.Header);
        proxy.Exceptions.NewItem = "10.*;*.contoso.com";
        proxy.Exceptions.AddCommand.Execute(null);
        await page.Inspection;
        Assert.NotNull(proxy.ExceptionsIssue.Issue);
        proxy.Server.Text = "proxy:abc";
        proxy.AutoConfigUrl.Text = "proxy.pac";
        await page.Inspection;
        Assert.NotNull(proxy.Server.Issue);
        Assert.NotNull(proxy.AutoConfigUrl.Issue);
        proxy.Server.Text = "proxy:3128";
        proxy.AutoConfigUrl.Text = string.Empty;
        proxy.BypassLocal = true;
        await page.Inspection;
        Assert.Null(proxy.Attention);
        Assert.Equal(["10.*", "*.contoso.com", "<local>"], bench.Preset.Additions.Proxy.Exceptions);
        Assert.Equal(3, proxy.Exceptions.Count);
        proxy.BypassLocal = false;
        Assert.Equal(["10.*", "*.contoso.com"], bench.Preset.Additions.Proxy.Exceptions);
        Assert.Null(bench.Preset.Additions.Proxy.AutoConfigUrl);

        bench.Session.LoadPreset(new Preset(), null);
        await page.Inspection;
        Assert.Equal(("Proxy", string.Empty, 0), (proxy.Header, proxy.Server.Text, proxy.Exceptions.Count));
        Assert.False(bench.TakeDirty());
    });

    [Fact]
    public void Un_lecteur_garde_son_mot_de_passe_chiffre_et_voit_les_autres() => UiThread.Run(async () =>
    {
        using var bench = new DesktopBench();
        var page = await bench.OpenAsync<NetworkViewModel>();
        page.Drives.Actions[0].Command.Execute(null);
        await page.Inspection;
        var row = Selected<NetworkDriveViewModel>(page.Drives);
        Assert.NotNull(row.Attention);
        Assert.False(row.Password.IsVisible);
        row.Letter.Text = "s:";
        row.Path.Text = @"\\serveur\partage";
        row.Label.Text = "Commun";
        row.Account.Text = @"serveur\lecture";
        Assert.True(row.Password.IsVisible);
        await page.Inspection;
        Assert.NotNull(row.Attention);
        row.Password.Text = "azerty";
        row.Mode = NetworkDriveMode.Once;
        await page.Inspection;
        Assert.NotNull(row.ModeIssue.Issue);
        row.Mode = NetworkDriveMode.EverySession;
        await page.Inspection;
        var item = bench.Preset.Additions.NetworkDrives[0];
        Assert.Equal(("S:", "Commun", @"serveur\lecture", SecretStorage.Protected), (row.Name, item.Label, item.Account, item.Password!.Storage));
        Assert.DoesNotContain("azerty", NtlikeJson.Serialize(bench.Preset), StringComparison.Ordinal);

        // Une lettre déjà prise se voit sur la ligne ajoutée.
        page.Drives.Add([new NetworkDriveAddition { Letter = "S", Path = @"\\autre\partage" }]);
        await page.Inspection;
        Assert.NotNull(page.Drives.Selected!.Attention);
        page.Drives.Selected.IsEnabled = false;
        await page.Inspection;
        Assert.Null(page.Drives.Selected.Attention);
    });
}
