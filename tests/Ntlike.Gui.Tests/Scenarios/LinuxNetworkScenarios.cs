using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Security;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Réseau et sécurité » d'une image Linux, remplie, puis avec des erreurs.</summary>
internal sealed class LinuxNetworkScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxNetworkViewModel)];

    public IEnumerable<GuiScenario> Scenarios =>
    [
        new("linux-reseau", static (host, _) => Open(host, Filled())),
        new("linux-reseau-erreurs", static (host, _) => Open(host, Wrong())),
    ];

    internal static void Open(TestHost host, Preset preset)
    {
        host.Session.LoadPreset(preset, @"C:\Presets\serveurs.ntlike.json");
        host.Session.LinuxImage = new LinuxImageInfo
        {
            Kind = LinuxImageKind.Casper, Family = LinuxFamily.Debian, Distribution = "ubuntu", Version = "26.04.1", Codename = "resolute", Architecture = "amd64", Name = "Ubuntu-Server 26.04.1 LTS",
        };
        host.Session.SourcePath = @"D:\ISO\ubuntu-26.04.1-live-server-amd64.iso";
    }

    private static Preset Filled()
    {
        var preset = new Preset { Name = "Serveurs", System = PresetSystem.Linux };
        var network = preset.Linux.Network;
        network.Renderer = LinuxNetworkRenderer.Networkd;
        network.DnsServers.AddRange(["192.168.1.2", "192.168.1.3"]);
        network.SearchDomains.Add("contoso.com");
        network.Hosts.Add("192.168.1.5 sauvegarde sauvegarde.contoso.com");
        network.Connections.Add(@"C:\Presets\agence.conf");
        network.Proxy.Url = "http://proxy.contoso.com:3128";
        network.Proxy.Exceptions.AddRange(["localhost", ".contoso.com"]);
        network.Interfaces.AddRange(
        [
            new() { Match = "enp1s0", Dhcp = false, Addresses = ["192.168.1.10/24", "2001:db8::10/64"], Gateways = ["192.168.1.1"], DnsServers = ["192.168.1.2"], Mtu = 9000, WakeOnLan = true },
            new() { Match = "enp1s0", Vlan = 20 },
            new() { Match = "00:11:22:33:44:55" },
        ]);
        network.Wifi.AddRange(
        [
            new()
            {
                Ssid = "Contoso", Security = LinuxWifiSecurity.EnterpriseCertificate, Identity = "poste@contoso.com", Key = SecretValue.PromptAtBuild(), AuthorityFile = @"C:\Presets\radius.crt",
                CertificateFile = @"C:\Presets\poste.p12", Hidden = true,
            },
            new() { Ssid = "Atelier", Security = LinuxWifiSecurity.Wpa3, Key = SecretValue.FromProtected("dpapi-user", "AAAA") },
            new() { Ssid = "Invités", Security = LinuxWifiSecurity.Open },
        ]);
        var security = preset.Linux.Security;
        security.Firewall.Enabled = true;
        security.Firewall.Rules.AddRange(
        [
            new() { Port = "22", Protocol = "tcp", Source = "192.168.1.0/24" },
            new() { Port = "443" },
            new() { Port = "5353", Protocol = "udp", Block = true },
            new() { Port = "443", Direction = LinuxFirewallDirection.Outgoing },
            new() { Destination = "192.168.1.0/24", Direction = LinuxFirewallDirection.Outgoing },
            new() { Port = "25", Protocol = "tcp", Direction = LinuxFirewallDirection.Outgoing, Block = true },
        ]);
        security.Firewall.BlockOutgoing = true;
        preset.Linux.Boot.Password = SecretValue.FromProtected("dpapi-user", "AAAA");
        security.Ssh.Enabled = true;
        security.Ssh.PasswordAuthentication = false;
        security.Ssh.RootLogin = false;
        security.Ssh.Allow.AddRange(["admin", "@techniciens"]);
        security.Authorities.Add(@"C:\Presets\contoso-racine.crt");
        security.AccessControl = LinuxAccessControl.Enforcing;
        return preset;
    }

    private static Preset Wrong()
    {
        var preset = new Preset { Name = "Serveurs", System = PresetSystem.Linux };
        var network = preset.Linux.Network;
        network.DnsServers.Add("dns.contoso.com");
        network.SearchDomains.Add("contoso_com/");
        network.Hosts.Add("sauvegarde");
        network.Proxy.Url = "proxy:3128";
        network.Interfaces.Add(new() { Dhcp = false, Addresses = ["192.168.1.10"], Gateways = ["passerelle"], Vlan = 5000 });
        network.Wifi.Add(new() { Ssid = "Contoso", Security = LinuxWifiSecurity.EnterpriseCertificate });
        preset.Linux.Security.Firewall.Enabled = true;
        preset.Linux.Security.Firewall.BlockOutgoing = true;
        preset.Linux.Security.Firewall.Rules.Add(new() { Port = "99999", Protocol = "icmp", Source = "partout", Destination = "ailleurs", Direction = LinuxFirewallDirection.Outgoing });
        preset.Linux.Boot.Password = SecretValue.FromPlain(string.Empty);
        preset.Linux.Security.Ssh = new LinuxSshOptions { Enabled = true, Port = 70000, PasswordAuthentication = false, Allow = ["Jean Dupont"] };
        return preset;
    }
}
