using Ntlike.Core.Tests.Platform;

namespace Ntlike.Core.Tests.Linux.Network;

/// <summary>Fichiers écrits par <c>network.sh</c> pour chaque service.</summary>
public sealed class LinuxNetworkScriptTests
{
    private static readonly string Cards = string.Join('\n',
        "ntl_network_interface 'match=eno1' 'dhcp=0' 'address=10.0.20.5/24' 'vlan=20'",
        "ntl_network_interface 'match=eno1' 'dhcp=0' 'address=10.0.0.5/24' 'gateway=10.0.0.1'",
        "ntl_network_interface 'match=eno1' 'dhcp=1' 'vlan=30'",
        "ntl_network_interface 'match=eno2' 'dhcp=1' 'vlan=40'",
        "ntl_network_end");

    private static string Tools(string service) => $"systemctl() {{ :; }}\nntl_network_has() {{ [ \"$1\" = {service} ]; }}";

    /// <summary>Une carte garde ses adresses et porte tous ses VLAN, quel que soit l'ordre des lignes.</summary>
    [NonWindowsFact]
    public void A_card_keeps_its_addresses_and_all_its_vlans()
    {
        using (var trial = new LinuxStepTrial())
        {
            trial.InRoot(Tools("netplan"), "ntl_network_begin '' 1\n" + Cards);
            var text = trial.Read("/etc/netplan/90-ntlike.yaml");
            Assert.Single(text.Split('\n'), l => l == "    'eno1':");
            Assert.Contains("    'eno1':\n      dhcp4: false\n      dhcp6: false\n      addresses:\n        - '10.0.0.5/24'\n", text, StringComparison.Ordinal);
            Assert.Contains("    'eno2':\n      dhcp4: false\n      dhcp6: false\n  vlans:\n", text, StringComparison.Ordinal);
            Assert.All(["'eno1.20'", "'eno1.30'", "'eno2.40'"], n => Assert.Contains(n, text, StringComparison.Ordinal));
        }

        using (var trial = new LinuxStepTrial())
        {
            trial.InRoot(Tools("networkd"), "ntl_network_begin '' 1\n" + Cards);
            Assert.EndsWith("Address=10.0.0.5/24\nGateway=10.0.0.1\nVLAN=eno1.20\nVLAN=eno1.30\n", trial.Read("/etc/systemd/network/05-ntlike-1.network"), StringComparison.Ordinal);
            Assert.EndsWith("LinkLocalAddressing=no\nVLAN=eno2.40\n", trial.Read("/etc/systemd/network/05-ntlike-4.network"), StringComparison.Ordinal);
            Assert.Contains("Address=10.0.20.5/24", trial.Read("/etc/systemd/network/05-ntlike-1-vlan20.network"), StringComparison.Ordinal);
        }

        using (var trial = new LinuxStepTrial())
        {
            trial.InRoot(Tools("networkManager"), "ntl_network_begin '' 1\n" + Cards);
            Assert.Equal(
                ["ntlike-1-vlan20", "ntlike-1-vlan30", "ntlike-1", "ntlike-4-vlan40", "ntlike-4"],
                Directory.GetFiles(trial.In("/etc/NetworkManager/system-connections")).Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal).OrderBy(n => n![7]).ThenBy(n => n!.Length == 8 ? 1 : 0));
            Assert.Contains("address1=10.0.0.5/24,10.0.0.1\n", trial.Read("/etc/NetworkManager/system-connections/ntlike-1.nmconnection"), StringComparison.Ordinal);
        }

        using (var trial = new LinuxStepTrial())
        {
            trial.WithFile("/etc/network/interfaces", "auto lo eno1\niface lo inet loopback\niface eno1 inet dhcp\n");
            trial.InRoot(Tools("ifupdown"), "ntl_network_begin '' 1\n" + Cards);
            var text = trial.Read("/etc/network/interfaces.d/ntlike");
            Assert.Single(text.Split('\n'), l => l.StartsWith("iface eno1 ", StringComparison.Ordinal));
            Assert.Contains("iface eno1 inet static\n    address 10.0.0.5/24\n", text, StringComparison.Ordinal);
            Assert.Contains("iface eno2 inet manual\n", text, StringComparison.Ordinal);
            Assert.StartsWith("auto lo\niface lo inet loopback\nsource ", trial.Read("/etc/network/interfaces"), StringComparison.Ordinal);
        }

        using (var trial = new LinuxStepTrial())
        {
            trial.InRoot(Tools("wicked"), "ntl_network_begin '' 1\n" + Cards);
            Assert.Contains("BOOTPROTO='static'\nMTU=''\nIPADDR='10.0.0.5/24'\n", trial.Read("/etc/sysconfig/network/ifcfg-eno1"), StringComparison.Ordinal);
            Assert.Contains("BOOTPROTO='none'\n", trial.Read("/etc/sysconfig/network/ifcfg-eno2"), StringComparison.Ordinal);
            Assert.Equal("default 10.0.0.1 - eno1\n", trial.Read("/etc/sysconfig/network/ifroute-eno1"));
        }
    }

    /// <summary>Changer seulement de service laisse cloud-init faire son travail, et aucun poste sans réseau.</summary>
    [NonWindowsFact]
    public void A_service_alone_leaves_the_computer_connected()
    {
        const string cloud = "/etc/cloud/cloud.cfg.d/99-ntlike-network.cfg";
        const string alone = "ntl_network_begin networkd 1\nntl_network_end";
        using (var trial = new LinuxStepTrial().WithFile("/etc/cloud/cloud.cfg.d/05_logging.cfg"))
        {
            trial.InRoot(Tools("netplan"), alone);
            Assert.False(File.Exists(trial.In(cloud)));
            Assert.Contains("renderer: networkd\n  ethernets:\n    zz-ntlike-en:\n", trial.Read("/etc/netplan/90-ntlike.yaml"), StringComparison.Ordinal);

            trial.WithFile("/etc/netplan/50-cloud-init.yaml", "network:\n  ethernets:\n    ens3: {dhcp4: true}\n");
            trial.InRoot(Tools("netplan"), alone);
            Assert.DoesNotContain("ethernets", trial.Read("/etc/netplan/90-ntlike.yaml"), StringComparison.Ordinal);

            trial.InRoot(Tools("netplan"), "ntl_network_begin '' 1\n" + Cards);
            Assert.True(File.Exists(trial.In(cloud)));
        }

        using (var trial = new LinuxStepTrial())
        {
            trial.InRoot(Tools("networkd"), alone);
            Assert.Contains("Name=en* eth*\n", trial.Read("/etc/systemd/network/89-ntlike.network"), StringComparison.Ordinal);
        }
    }

    /// <summary>Avant sa version 1.44, NetworkManager ignore [global-dns] sans serveur.</summary>
    [NonWindowsFact]
    public void Search_domains_alone_reach_every_version_of_network_manager()
    {
        const string dns = "/etc/NetworkManager/conf.d/90-ntlike-dns.conf";
        static string Version(string version) => $"systemctl() {{ return 1; }}\nntl_network_has() {{ [ \"$1\" = networkManager ]; }}\nNetworkManager() {{ echo {version}; }}";
        using var trial = new LinuxStepTrial();
        trial.InRoot(Version("1.42.4"), "ntl_network_dns '' 'exemple.fr lab.exemple.fr'");
        Assert.False(File.Exists(trial.In(dns)));
        Assert.Contains("for domain in exemple.fr lab.exemple.fr; do\n", trial.Read("/etc/NetworkManager/dispatcher.d/90-ntlike-search"), StringComparison.Ordinal);

        trial.InRoot(Version("1.44.0"), "ntl_network_dns '' 'exemple.fr lab.exemple.fr'");
        Assert.Equal("[global-dns]\nsearches=exemple.fr,lab.exemple.fr\n", trial.Read(dns));

        trial.InRoot(Version("1.42.4"), "ntl_network_dns '192.0.2.1 192.0.2.2' ''");
        Assert.Equal("[global-dns]\n\n[global-dns-domain-*]\nservers=192.0.2.1,192.0.2.2\n", trial.Read(dns));
    }

    /// <summary>netplan absent d'ici est imité : les cartes que le preset ne nomme pas restent à l'installeur.</summary>
    [NonWindowsFact]
    public void Cards_of_the_installer_that_are_not_named_stay()
    {
        const string plans = """
            ntl_network_planned() { case $1 in */ours) printf 'eno1\nntlike-2 52:54:00:aa:bb:01\nzz-ntlike-en en*\n' ;; *) printf 'eno1\neno2\nlan0 52:54:00:AA:BB:01\n' ;; esac; }
            netplan() { echo "$*" | sed 's|.*--origin-hint|hint|' >&2; }
            """;
        using var trial = new LinuxStepTrial().WithFile("/etc/netplan/90-ntlike.yaml", "x").WithFile("/etc/netplan/50-cloud-init.yaml", "network:\n  ethernets:\n    eno2: {}\n");
        Assert.Equal("hint 50-cloud-init ethernets.eno1=null\nhint 50-cloud-init ethernets.lan0=null\n", trial.InRoot(plans, "ntl_network_unplan 50-cloud-init"));
        Assert.True(File.Exists(trial.In("/etc/netplan/50-cloud-init.yaml")));
    }
}
