using System.Runtime.CompilerServices;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Desktop;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Security;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Linux;

public class LinuxNetworkViewModelTests
{
    private static Preset Empty() => new() { System = PresetSystem.Linux };

    private static async Task<(DesktopBench Bench, LinuxNetworkViewModel Page)> OpenAsync(Preset? preset = null)
    {
        var bench = new DesktopBench(preset ?? Empty());
        bench.Session.LinuxImage = new LinuxImageInfo { Kind = LinuxImageKind.Casper, Family = LinuxFamily.Debian, Distribution = "ubuntu", Version = "26.04.1", Architecture = "amd64" };
        return (bench, await bench.OpenAsync<LinuxNetworkViewModel>());
    }

    private static void Check(DesktopBench bench, Action edit, Func<LinuxOptions, bool> written, [CallerArgumentExpression(nameof(edit))] string? what = null)
    {
        bench.TakeDirty();
        edit();
        Assert.True(written(bench.Preset.Linux), what);
        Assert.True(bench.TakeDirty(), what + " : preset non marqué");
    }

    private static T Add<T>(AdditionListViewModel list, int action = 0)
        where T : AdditionRowViewModel
    {
        list.Actions[action].Command.Execute(null);
        return Assert.IsType<T>(list.Selected);
    }

    [Fact]
    public void Chaque_reglage_du_reseau_est_ecrit() => UiThread.Run(async () =>
    {
        var (bench, page) = await OpenAsync();
        using var _ = bench;
        Assert.False(bench.Session.IsDirty);

        Check(bench, () => page.Renderer = LinuxNetworkRenderer.NetworkManager, l => l.Network.Renderer == LinuxNetworkRenderer.NetworkManager);
        Check(bench, () => page.DisableIpv6 = true, l => l.Network.DisableIpv6);
        Check(bench, () => page.DnsServers.AddRange(["192.168.1.2", "2001:db8::1"]), l => l.Network.DnsServers.Count == 2);
        Check(bench, () => page.SearchDomains.AddRange(["contoso.com"]), l => l.Network.SearchDomains is ["contoso.com"]);
        Check(bench, () => page.Hosts.AddRange(["192.168.1.5 nas"]), l => l.Network.Hosts is ["192.168.1.5 nas"]);
        Check(bench, () => page.Connections.AddRange([@"C:\Presets\agence.conf"]), l => l.Network.Connections.Count == 1);
        Check(bench, () => page.ProxyUrl.Text = "http://proxy:3128", l => l.Network.Proxy.Url == "http://proxy:3128");
        Check(bench, () => page.ProxyScript.Text = "http://proxy/proxy.pac", l => l.Network.Proxy.AutoConfigUrl == "http://proxy/proxy.pac");
        Check(bench, () => page.ProxyExceptions.AddRange(["localhost"]), l => l.Network.Proxy.Exceptions is ["localhost"]);

        page.Renderer = LinuxNetworkRenderer.NetworkManager;
        Assert.False(bench.TakeDirty());
    });

    [Fact]
    public void Chaque_reglage_d_une_carte_est_ecrit() => UiThread.Run(async () =>
    {
        var (bench, page) = await OpenAsync();
        using var _ = bench;
        var card = Add<LinuxInterfaceViewModel>(page.Interfaces);

        Check(bench, () => card.Match.Text = "enp*", l => l.Network.Interfaces[0].Match == "enp*");
        Check(bench, () => card.Dhcp = !card.Dhcp, l => !l.Network.Interfaces[0].Dhcp);
        Check(bench, () => card.Addresses.Text = "192.168.1.10/24 ; 2001:db8::10/64", l => l.Network.Interfaces[0].Addresses.Count == 2);
        Check(bench, () => card.Gateways.Text = "192.168.1.1", l => l.Network.Interfaces[0].Gateways is ["192.168.1.1"]);
        Check(bench, () => card.DnsServers.Text = "192.168.1.2", l => l.Network.Interfaces[0].DnsServers is ["192.168.1.2"]);
        Check(bench, () => card.SearchDomains.Text = "contoso.com", l => l.Network.Interfaces[0].SearchDomains is ["contoso.com"]);
        Check(bench, () => card.Mtu.Text = "9000", l => l.Network.Interfaces[0].Mtu == 9000);
        Check(bench, () => card.Vlan.Text = "20", l => l.Network.Interfaces[0].Vlan == 20);
        Check(bench, () => card.WakeOnLan = true, l => l.Network.Interfaces[0].WakeOnLan);
        Check(bench, () => card.Vlan.Text = string.Empty, l => l.Network.Interfaces[0].Vlan is null);
        await page.Inspection;
        Assert.Null(card.Attention);

        // Une valeur refusée se signale et laisse la dernière bonne.
        card.Mtu.Text = "beaucoup";
        Assert.Equal(IssueSeverity.Error, card.Mtu.Issue?.Severity);
        Assert.Equal(9000, bench.Preset.Linux.Network.Interfaces[0].Mtu);
    });

    [Fact]
    public void Chaque_reglage_du_Wi_Fi_est_ecrit_et_la_cle_reste_chiffree() => UiThread.Run(async () =>
    {
        var (bench, page) = await OpenAsync();
        using var _ = bench;
        var wifi = Add<LinuxWifiViewModel>(page.Wifi);

        Check(bench, () => wifi.Ssid.Text = "Atelier", l => l.Network.Wifi[0].Ssid == "Atelier");
        Check(bench, () => wifi.Security = LinuxWifiSecurity.Wpa3, l => l.Network.Wifi[0].Security == LinuxWifiSecurity.Wpa3);
        Assert.Equal("Clé", wifi.Key.Label);
        Check(bench, () => wifi.Key.Text = "cle-tres-secrete", l => l.Network.Wifi[0].Key is { Storage: SecretStorage.Protected });
        Assert.DoesNotContain("cle-tres-secrete", PresetSerializer.Save(bench.Preset), StringComparison.Ordinal);
        Check(bench, () => wifi.Hidden = true, l => l.Network.Wifi[0].Hidden);
        Check(bench, () => wifi.AutoConnect = !wifi.AutoConnect, l => !l.Network.Wifi[0].AutoConnect);

        Check(bench, () => wifi.Security = LinuxWifiSecurity.EnterpriseCertificate, l => l.Network.Wifi[0].Security == LinuxWifiSecurity.EnterpriseCertificate);
        Assert.Equal("Mot de passe", wifi.Key.Label);
        Check(bench, () => wifi.Identity.Text = "poste@contoso.com", l => l.Network.Wifi[0].Identity == "poste@contoso.com");
        bench.Inputs.AddBytes(@"C:\Presets\radius.crt", [1]).AddBytes(@"C:\Presets\poste.p12", [1]);
        bench.Files.Enqueue(@"C:\Presets\radius.crt");
        Check(bench, () => wifi.AuthorityFile.ActionCommand!.Execute(null), l => l.Network.Wifi[0].AuthorityFile?.EndsWith("radius.crt", StringComparison.Ordinal) == true);
        bench.Files.Enqueue(@"C:\Presets\poste.p12");
        Check(bench, () => wifi.CertificateFile.ActionCommand!.Execute(null), l => l.Network.Wifi[0].CertificateFile?.EndsWith("poste.p12", StringComparison.Ordinal) == true);
        await page.Inspection;
        Assert.Null(wifi.Attention);

        wifi.CertificateFile.Text = "absent.p12";
        await page.Inspection;
        Assert.Equal(IssueSeverity.Warning, wifi.Attention?.Severity);
    });

    [Fact]
    public void Chaque_reglage_de_securite_est_ecrit() => UiThread.Run(async () =>
    {
        var (bench, page) = await OpenAsync();
        using var _ = bench;

        Check(bench, () => page.FirewallState = page.FirewallStates.Single(s => s.Value == true), l => l.Security.Firewall.Enabled == true);
        Check(bench, () => page.BlockIncoming = !page.BlockIncoming, l => !l.Security.Firewall.BlockIncoming);
        var rule = Add<LinuxFirewallRuleViewModel>(page.Firewall);
        Check(bench, () => rule.Port.Text = "8000-8010", l => l.Security.Firewall.Rules[0].Port == "8000-8010");
        Check(bench, () => rule.Protocol = rule.Protocols.Single(p => p.Value == "tcp"), l => l.Security.Firewall.Rules[0].Protocol == "tcp");
        Check(bench, () => rule.Source.Text = "192.168.1.0/24", l => l.Security.Firewall.Rules[0].Source == "192.168.1.0/24");
        Check(bench, () => rule.Block = true, l => l.Security.Firewall.Rules[0].Block);
        Check(bench, () => rule.Direction = LinuxFirewallDirection.Outgoing, l => l.Security.Firewall.Rules[0].Direction == LinuxFirewallDirection.Outgoing);
        Check(bench, () => rule.Destination.Text = "198.51.100.0/24", l => l.Security.Firewall.Rules[0].Destination == "198.51.100.0/24");
        Check(bench, () => rule.Port.Text = string.Empty, l => l.Security.Firewall.Rules[0].Port.Length == 0);
        Assert.Equal(("Tous", "Bloquer en sortie", "TCP, 192.168.1.0/24 → 198.51.100.0/24"), (rule.Name, rule.Kind, rule.Extra));
        Check(bench, () => page.BlockOutgoing = true, l => l.Security.Firewall.BlockOutgoing);

        Check(bench, () => page.BootPassword.Text = "mot-du-menu", l => l.Boot.Password is { Storage: SecretStorage.Protected });
        Assert.DoesNotContain("mot-du-menu", PresetSerializer.Save(bench.Preset), StringComparison.Ordinal);

        Check(bench, () => page.SshState = page.SshStates.Single(s => s.Value == true), l => l.Security.Ssh.Enabled == true);
        Check(bench, () => page.SshPort.Text = "2222", l => l.Security.Ssh.Port == 2222);
        Check(bench, () => page.SshPasswords = page.Acceptances.Single(s => s.Value == false), l => l.Security.Ssh.PasswordAuthentication == false);
        Check(bench, () => page.SshRoot = page.Acceptances.Single(s => s.Value == false), l => l.Security.Ssh.RootLogin == false);
        Check(bench, () => page.SshAllow.AddRange(["@techniciens"]), l => l.Security.Ssh.Allow is ["@techniciens"]);
        Check(bench, () => page.Authorities.AddRange([@"C:\Presets\racine.crt"]), l => l.Security.Authorities.Count == 1);
        Check(bench, () => page.AccessControl = LinuxAccessControl.Permissive, l => l.Security.AccessControl == LinuxAccessControl.Permissive);
        await page.Inspection;
        Assert.Equal(IssueSeverity.Warning, page.AuthoritiesIssue.Issue?.Severity);

        Check(bench, () => page.SshState = page.SshStates.Single(s => s.Value is null), l => l.Security.Ssh.Enabled is null);
    });

    [Fact]
    public void Une_valeur_libre_est_gardee_et_signalee_a_sa_place() => UiThread.Run(async () =>
    {
        var preset = Empty();
        preset.Linux.Network.DnsServers.Add("dns.contoso.com");
        preset.Linux.Security.Firewall.Enabled = true;
        preset.Linux.Security.Firewall.Rules.Add(new() { Port = "99999", Protocol = "sctp" });
        var (bench, page) = await OpenAsync(preset);
        using var _ = bench;

        Assert.Equal(IssueSeverity.Error, page.DnsIssue.Issue?.Severity);
        Assert.Null(page.DomainsIssue.Issue);
        var rule = Assert.IsType<LinuxFirewallRuleViewModel>(page.Firewall.Rows[0]);
        Assert.Equal("sctp", rule.Protocol.Value);
        Assert.Equal(IssueSeverity.Error, rule.Port.Issue?.Severity);
        Assert.Null(page.RulesIssue.Issue);
        Assert.False(bench.Session.IsDirty);

        page.DnsServers.ReplaceAll(["192.168.1.2"]);
        rule.Port.Text = "443";
        rule.Protocol = rule.Protocols[0];
        await page.Inspection;
        Assert.Null(page.DnsIssue.Issue);
        Assert.Null(rule.Attention);
    });

    [Fact]
    public void Les_modeles_de_sortie_et_ce_qu_ils_ferment() => UiThread.Run(async () =>
    {
        var preset = Empty();
        preset.Linux.Security.Firewall.Enabled = true;
        preset.Linux.Identity.TimeServers.Add("192.0.2.1");
        var (bench, page) = await OpenAsync(preset);
        using var _ = bench;
        page.BlockOutgoing = true;
        await page.Inspection;
        Assert.Equal("Fermé en sortie\u00A0: heure", page.BlockOutgoingIssue.Issue?.Message);

        page.Firewall.AddTemplateCommand.Execute(page.Firewall.Templates.Single(t => t.Label == "Sortie : heure (NTP)"));
        await page.Inspection;
        Assert.Null(page.BlockOutgoingIssue.Issue);

        page.Firewall.AddTemplateCommand.Execute(page.Firewall.Templates.Single(t => t.Label == "Sortie : bloquer un réseau"));
        await page.Inspection;
        var rule = Assert.IsType<LinuxFirewallRuleViewModel>(page.Firewall.Selected);
        Assert.Equal(IssueSeverity.Error, rule.Port.Issue?.Severity);
        rule.Destination.Text = "198.51.100.0/24";
        await page.Inspection;
        Assert.Null(rule.Attention);
    });

    [Fact]
    public void Un_autre_preset_remplace_tout() => UiThread.Run(async () =>
    {
        var (bench, page) = await OpenAsync();
        using var _ = bench;
        Add<LinuxInterfaceViewModel>(page.Interfaces).Match.Text = "enp1s0";
        page.ProxyUrl.Text = "http://proxy:3128";
        page.DnsServers.AddRange(["192.168.1.2"]);

        var other = Empty();
        other.Linux.Network.Renderer = LinuxNetworkRenderer.Networkd;
        other.Linux.Network.SearchDomains.Add("contoso.com");
        other.Linux.Network.Wifi.Add(new() { Ssid = "Invités", Security = LinuxWifiSecurity.Open });
        other.Linux.Security.Ssh.Port = 2222;
        other.Linux.Boot.Password = SecretValue.PromptAtBuild();
        bench.Session.LoadPreset(other, null);
        await page.Inspection;

        Assert.Empty(page.Interfaces.Rows);
        Assert.Empty(page.DnsServers.Items);
        Assert.Equal(string.Empty, page.ProxyUrl.Text);
        Assert.Equal((LinuxNetworkRenderer.Networkd, "2222"), (page.Renderer, page.SshPort.Text));
        Assert.Equal(["contoso.com"], page.SearchDomains.Items);
        Assert.Equal(SecretKeeping.Prompt, page.BootPassword.Keeping);
        Assert.Equal("Invités", Assert.Single(page.Wifi.Rows).Name);
        Assert.False(bench.Session.IsDirty);
    });

    [Fact]
    public void Une_carte_se_deplace_se_duplique_et_se_retire() => UiThread.Run(async () =>
    {
        var preset = Empty();
        preset.Linux.Network.Interfaces.AddRange([new() { Match = "a" }, new() { Match = "b" }]);
        var (bench, page) = await OpenAsync(preset);
        using var _ = bench;
        var names = () => bench.Preset.Linux.Network.Interfaces.Select(i => i.Match);

        page.Interfaces.Selected = page.Interfaces.Rows[0];
        page.Interfaces.MoveDownCommand.Execute(null);
        Assert.Equal(["b", "a"], names());
        page.Interfaces.DuplicateCommand.Execute(null);
        Assert.Equal(["b", "a", "a"], names());
        page.Interfaces.RemoveCommand.Execute(null);
        Assert.Equal(2, bench.Preset.Linux.Network.Interfaces.Count);
        Assert.False(page.Interfaces.CanDisable);
    });
}
