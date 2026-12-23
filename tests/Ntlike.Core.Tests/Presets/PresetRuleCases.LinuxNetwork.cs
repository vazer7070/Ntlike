using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Security;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles du réseau.</summary>
internal sealed class LinuxNetworkRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LNET-101 sans nom"] = LinuxRuleCase.Of("NTL-LNET-101", Error, "network.interfaces[0].match", l => Card(l, "")),
        ["LNET-102 nom"] = LinuxRuleCase.Of("NTL-LNET-102", Error, "network.interfaces[0].match", l => Card(l, "carte 1")),
        ["LNET-103 deux fois"] = LinuxRuleCase.Of("NTL-LNET-103", Warning, "network.interfaces[1].match", l => { Card(l, "eth0"); Card(l, "eth0"); }),
        ["LNET-104 préfixe"] = LinuxRuleCase.Of("NTL-LNET-104", Error, "network.interfaces[0].addresses[0]", l => Card(l, "eth0").Addresses.Add("192.168.1.10")),
        ["LNET-105 IPv6"] = LinuxRuleCase.Of("NTL-LNET-105", Warning, "network.interfaces[0].addresses[0]", l => { l.Network.DisableIpv6 = true; Card(l, "eth0").Addresses.Add("2001:db8::1/64"); }),
        ["LNET-106 aucune adresse"] = LinuxRuleCase.Of("NTL-LNET-106", Warning, "network.interfaces[0].addresses", l => Card(l, "eth0").Dhcp = false),
        ["LNET-107 passerelle"] = LinuxRuleCase.Of("NTL-LNET-107", Error, "network.interfaces[0].gateways[0]", l => Card(l, "eth0").Gateways.Add("192.168.1")),
        ["LNET-108 DNS"] = LinuxRuleCase.Of("NTL-LNET-108", Error, "network.dnsServers[0]", l => l.Network.DnsServers.Add("dns.exemple.fr")),
        ["LNET-109 domaine"] = LinuxRuleCase.Of("NTL-LNET-109", Error, "network.searchDomains[0]", l => l.Network.SearchDomains.Add("exemple fr")),
        ["LNET-110 VLAN"] = LinuxRuleCase.Of("NTL-LNET-110", Error, "network.interfaces[0].vlan", l => Card(l, "eth0").Vlan = 5000),
        ["LNET-111 MTU"] = LinuxRuleCase.Of("NTL-LNET-111", Error, "network.interfaces[0].mtu", l => Card(l, "eth0").Mtu = 10),
        ["LNET-112 SSID"] = LinuxRuleCase.Of("NTL-LNET-112", Error, "network.wifi[0].ssid", l => Wifi(l, new string('é', 17), LinuxWifiSecurity.Open)),
        ["LNET-113 clé"] = LinuxRuleCase.Of("NTL-LNET-113", Warning, "network.wifi[0].key", l => Wifi(l, "Bureau", LinuxWifiSecurity.Wpa2)),
        ["LNET-114 identifiant"] = LinuxRuleCase.Of("NTL-LNET-114", Warning, "network.wifi[0].identity", l => Wifi(l, "Bureau", LinuxWifiSecurity.Enterprise).AuthorityFile = "ca.pem"),
        ["LNET-115 autorité"] = LinuxRuleCase.Of("NTL-LNET-115", Warning, "network.wifi[0].authorityFile", l => Wifi(l, "Bureau", LinuxWifiSecurity.Enterprise).Identity = "poste"),
        ["LNET-116 certificat"] = LinuxRuleCase.Of("NTL-LNET-116", Error, "network.wifi[0].certificateFile", l => Wifi(l, "Bureau", LinuxWifiSecurity.EnterpriseCertificate).Identity = "poste"),
        ["LNET-120 connexion"] = LinuxRuleCase.Of("NTL-LNET-120", Error, "network.connections[0]", l => l.Network.Connections.Add("reseau.txt")),
        ["LNET-130 hosts"] = LinuxRuleCase.Of("NTL-LNET-130", Warning, "network.hosts[0]", l => l.Network.Hosts.Add("serveur 192.168.1.5")),
        ["LNET-140 proxy"] = LinuxRuleCase.Of("NTL-LNET-140", Error, "network.proxy.url", l => l.Network.Proxy.Url = "http://pro xy"),
        ["LNET-141 mot de passe"] = LinuxRuleCase.Of("NTL-LNET-141", Warning, "network.proxy.url", l => l.Network.Proxy.Url = "http://a:b@proxy:3128"),
        ["LNET-142 script"] = LinuxRuleCase.Of("NTL-LNET-142", Error, "network.proxy.autoConfigUrl", l => l.Network.Proxy.AutoConfigUrl = "proxy.pac"),
        ["LNET-143 exception"] = LinuxRuleCase.Of("NTL-LNET-143", Error, "network.proxy.exceptions[0]", l => l.Network.Proxy.Exceptions.Add("a, b")),
    };

    private static LinuxInterface Card(LinuxOptions options, string match)
    {
        var card = new LinuxInterface { Match = match };
        options.Network.Interfaces.Add(card);
        return card;
    }

    private static LinuxWifi Wifi(LinuxOptions options, string ssid, LinuxWifiSecurity security)
    {
        var wifi = new LinuxWifi { Ssid = ssid, Security = security, Key = security == LinuxWifiSecurity.Wpa2 ? null : SecretValue.FromPlain("motdepasse") };
        options.Network.Wifi.Add(wifi);
        return wifi;
    }
}
