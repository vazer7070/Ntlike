using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Network;

/// <summary>Réseau (<c>linux.network</c>).</summary>
public sealed partial class LinuxNetworkModule : LinuxModule
{
    private static readonly string[] ConnectionExtensions = [".nmconnection", ".yaml", ".yml", ".conf", ".ovpn"];

    public override string Section => "network";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var network = options.Network;
        if (network.Interfaces.Count > 0)
        {
            yield return network.Interfaces.Count == 1 ? $"réseau : {network.Interfaces[0].Match}" : $"{network.Interfaces.Count} cartes réseau";
        }

        if (network.Wifi.Count + network.Connections.Count is > 0 and var count)
        {
            yield return count == 1 ? "1 connexion" : $"{count} connexions";
        }

        if (!string.IsNullOrWhiteSpace(network.Proxy.Url) || !string.IsNullOrWhiteSpace(network.Proxy.AutoConfigUrl))
        {
            yield return "proxy";
        }

        if (network.DisableIpv6)
        {
            yield return "sans IPv6";
        }
    }

    public override string? DescribeSecret(LinuxOptions options, string path)
    {
        ArgumentNullException.ThrowIfNull(options);
        return SecretPath().Match(path) is { Success: true } match
            && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < options.Network.Wifi.Count
            ? $"Clé du réseau Wi-Fi « {options.Network.Wifi[index].Ssid} »"
            : null;
    }

    public override void Check(LinuxCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var network = context.Options.Network;
        for (var i = 0; i < network.Interfaces.Count; i++)
        {
            CheckInterface(context, network, network.Interfaces[i], i);
        }

        for (var i = 0; i < network.Wifi.Count; i++)
        {
            CheckWifi(context, network.Wifi[i], $"linux.network.wifi[{i}]");
        }

        for (var i = 0; i < network.Connections.Count; i++)
        {
            if (!ConnectionExtensions.Contains(WinPath.GetExtension(network.Connections[i].Trim()), StringComparer.OrdinalIgnoreCase))
            {
                context.Error(
                    "NTL-LNET-120", $"linux.network.connections[{i}]", "Format de connexion inconnu.",
                    "Formats lus : .nmconnection, .yaml (netplan), .conf (WireGuard), .ovpn.");
            }
        }

        CheckServers(context, network.DnsServers, "linux.network.dnsServers");
        CheckDomains(context, network.SearchDomains, "linux.network.searchDomains");
        for (var i = 0; i < network.Hosts.Count; i++)
        {
            var fields = network.Hosts[i].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (!network.Hosts[i].TrimStart().StartsWith('#') && (fields.Length < 2 || !LinuxNetworkAddress.IsIp(fields[0])))
            {
                context.Warn("NTL-LNET-130", $"linux.network.hosts[{i}]", "Ligne hosts sans adresse ou sans nom.", "Forme attendue : 192.168.1.5 serveur serveur.exemple.fr");
            }
        }

        CheckProxy(context, network.Proxy);
    }

    public override void PlanMedia(LinuxMediaContent content, LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);
        if (context.Options.Network.DisableIpv6)
        {
            content.InstalledKernelParameters.Add("ipv6.disable=1");
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var network = context.Options.Network;
        var steps = new List<LinuxStep?>
        {
            Interfaces(network),
            Wifi(context, network),
            Connections(context, network),
            Names(network),
            LocalNames(context),
            Settle(context, network),
            Proxy(context, network.Proxy),
        };
        return steps.OfType<LinuxStep>();
    }

    private static string Begin(LinuxNetworkOptions network) => "ntl_network_begin " + LinuxShell.Quote(network.Renderer switch
    {
        LinuxNetworkRenderer.NetworkManager => "networkManager",
        LinuxNetworkRenderer.Networkd => "networkd",
        _ => string.Empty,
    }) + (network.DisableIpv6 ? " 0" : " 1");

    private static LinuxStep? Interfaces(LinuxNetworkOptions network)
    {
        if (network.Interfaces.Count == 0 && network.Renderer == LinuxNetworkRenderer.Automatic)
        {
            return null;
        }

        var body = new StringBuilder(Begin(network)).Append('\n');
        foreach (var item in network.Interfaces)
        {
            IEnumerable<string> arguments =
            [
                "match=" + item.Match.Trim(),
                item.Dhcp ? "dhcp=1" : "dhcp=0",
                .. Values("address", item.Addresses),
                .. Values("gateway", item.Gateways),
                .. Values("dns", item.DnsServers),
                .. Values("search", item.SearchDomains),
                .. item.Mtu is { } mtu ? [FormattableString.Invariant($"mtu={mtu}")] : Array.Empty<string>(),
                .. item.Vlan is { } vlan ? [FormattableString.Invariant($"vlan={vlan}")] : Array.Empty<string>(),
                .. item.WakeOnLan ? ["wol=1"] : Array.Empty<string>(),
            ];
            body.Append("ntl_network_interface ").AppendJoin(' ', arguments.Select(LinuxShell.Quote)).Append('\n');
        }

        return new LinuxStep
        {
            Name = "network",
            Title = "Réseau",
            Stage = LinuxStage.Network,
            Body = body.Append("ntl_network_end").ToString(),
            Lines = network.Interfaces.Select(Describe).ToList(),
        };
    }

    private static string Describe(LinuxInterface item)
    {
        IEnumerable<string> parts = [.. item.Dhcp ? ["adresse automatique"] : Array.Empty<string>(), .. Clean(item.Addresses)];
        return $"{item.Match}{(item.Vlan is { } vlan ? $" (VLAN {vlan})" : string.Empty)} : {string.Join(", ", parts)}";
    }

    private static LinuxStep? Wifi(LinuxPlanContext context, LinuxNetworkOptions network)
    {
        if (network.Wifi.Count == 0)
        {
            return null;
        }

        var body = new StringBuilder(FormattableString.Invariant($"NTL_NET_IPV6={(network.DisableIpv6 ? 0 : 1)}\n"));
        var inputs = new List<LinuxInput>();
        var secrets = new Dictionary<string, string>();
        for (var i = 0; i < network.Wifi.Count; i++)
        {
            var wifi = network.Wifi[i];
            var path = $"linux.network.wifi[{i}]";
            var arguments = new List<string> { "ssid=" + wifi.Ssid, "security=" + Camel(wifi.Security) };
            var isEnterprise = wifi.Security is LinuxWifiSecurity.Enterprise or LinuxWifiSecurity.EnterpriseCertificate;
            if (isEnterprise && !string.IsNullOrWhiteSpace(wifi.Identity))
            {
                arguments.Add("identity=" + wifi.Identity.Trim());
            }

            if (isEnterprise && !string.IsNullOrWhiteSpace(wifi.AuthorityFile))
            {
                arguments.Add("authority=1");
                inputs.Add(new LinuxInput($"wifi-{i + 1}-ca", context.HostPath(wifi.AuthorityFile)));
            }

            if (wifi.Security == LinuxWifiSecurity.EnterpriseCertificate && !string.IsNullOrWhiteSpace(wifi.CertificateFile))
            {
                arguments.Add("certificate=1");
                inputs.Add(new LinuxInput($"wifi-{i + 1}-p12", context.HostPath(wifi.CertificateFile)));
            }

            if (wifi.Hidden)
            {
                arguments.Add("hidden=1");
            }

            if (!wifi.AutoConnect)
            {
                arguments.Add("auto=0");
            }

            var key = wifi.Security == LinuxWifiSecurity.Open || wifi.Key is null ? string.Empty : context.Secret(wifi.Key, $"clé du réseau Wi-Fi « {wifi.Ssid} »", path + ".key") ?? string.Empty;
            if (key.AsSpan().IndexOfAny('\r', '\n') >= 0)
            {
                context.Common.AddIssue(Validation.IssueSeverity.Error, "NTL-LNET-001", $"Clé Wi-Fi « {wifi.Ssid} » sur plusieurs lignes.", path + ".key");
                key = string.Empty;
            }
            else if (wifi.Security == LinuxWifiSecurity.Wpa2 && key.Length > 0 && Encoding.UTF8.GetByteCount(key) is not (>= 8 and <= 63) && !(key.Length == 64 && key.All(char.IsAsciiHexDigit)))
            {
                context.Common.Warn("NTL-LNET-002", $"Clé Wi-Fi « {wifi.Ssid} » : 8 à 63 caractères attendus.", path + ".key");
            }

            // Toujours définie : le script s'arrête sur une variable absente.
            secrets[FormattableString.Invariant($"WIFI_{i + 1}")] = key;
            body.Append(CultureInfo.InvariantCulture, $"ntl_network_wifi {i + 1} ").AppendJoin(' ', arguments.Select(LinuxShell.Quote)).Append('\n');
        }

        return new LinuxStep
        {
            Name = "network-wifi",
            Title = "Réseaux Wi-Fi",
            Stage = LinuxStage.Network,
            Body = body.Append("ntl_network_wifi_end").ToString(),
            Lines = network.Wifi.Select(w => w.Ssid).ToList(),
            Inputs = inputs,
            Secrets = secrets,
        };
    }

    private static LinuxStep? Connections(LinuxPlanContext context, LinuxNetworkOptions network)
    {
        var files = Clean(network.Connections).Select((path, i) => (Input: new LinuxInput($"connexion-{i + 1}", context.HostPath(path)), Name: WinPath.GetFileName(path))).ToList();
        return files.Count == 0 ? null : new LinuxStep
        {
            Name = "network-connections",
            Title = "Connexions importées",
            Stage = LinuxStage.Network,
            Body = string.Join('\n', files.Select(f => $"ntl_network_import {f.Input.Name} {LinuxShell.Quote(f.Name)}")),
            Lines = files.Select(f => f.Name).ToList(),
            Inputs = files.Select(f => f.Input).ToList(),
        };
    }

    /// <summary>DNS, hosts et IPv6 de tout le système.</summary>
    private static LinuxStep? Names(LinuxNetworkOptions network)
    {
        var hosts = Clean(network.Hosts);
        var body = new List<string>();
        var lines = new List<string>();
        if (Clean(network.DnsServers).Count + Clean(network.SearchDomains).Count > 0)
        {
            body.Add("ntl_network_dns " + Dns(network));
            lines.Add("DNS : " + string.Join(", ", [.. Clean(network.DnsServers), .. Clean(network.SearchDomains)]));
        }

        if (hosts.Count > 0)
        {
            body.Add("ntl_network_hosts " + string.Join(' ', hosts.Select(LinuxShell.Quote)));
            lines.AddRange(hosts);
        }

        if (network.DisableIpv6)
        {
            body.Add("ntl_network_ipv6_off");
            lines.Add("IPv6 désactivé");
        }

        return body.Count == 0 ? null : new LinuxStep { Name = "network-names", Title = "DNS et noms", Stage = LinuxStage.Network, Body = string.Join('\n', body), Lines = lines };
    }

    /// <summary>
    /// Vrai si le domaine à joindre est en <c>.local</c> sans qu'aucun serveur DNS soit choisi : systemd-resolved ne le demanderait pas à ceux
    /// que le réseau annonce.
    /// </summary>
    internal static bool IsLocalDomain(LinuxOptions options) =>
        options.Domain.Enabled && IsLocal(options.Domain.DnsDomain) && Clean(options.Domain.DnsServers).Count + Clean(options.Network.DnsServers).Count == 0;

    private static bool IsLocal(string name) => name.Trim().TrimEnd('.') is var text && (text.Equals("local", StringComparison.OrdinalIgnoreCase) || text.EndsWith(".local", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// <c>/etc/resolv.conf</c> de l'image, que la construction remplace le temps des autres étapes : seules celles de
    /// <see cref="LinuxStage.Files"/> le voient.
    /// </summary>
    private static LinuxStep? LocalNames(LinuxPlanContext context)
    {
        var network = context.Options.Network;
        var domains = Clean(network.DnsServers).Count > 0 ? [] : Clean(network.SearchDomains).Where(IsLocal).ToList();
        if (context.Target.Kind == LinuxTargetKind.Installed && IsLocalDomain(context.Options))
        {
            domains.Add(context.Options.Domain.DnsDomain.Trim().TrimEnd('.').ToLowerInvariant());
        }

        return domains.Count == 0
            ? null
            : new LinuxStep
            {
                Name = "network-local",
                Title = "Noms en .local",
                Stage = LinuxStage.Files,
                Body = "ntl_network_local \"$@\"",
                Arguments = domains.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Lines = domains.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            };
    }

    /// <summary>
    /// Premier démarrage : l'installeur a écrit son réseau et <c>/etc/hosts</c> après la construction, et <c>/etc/resolv.conf</c> n'appartient
    /// au système qu'une fois démarré.
    /// </summary>
    private static LinuxStep? Settle(LinuxPlanContext context, LinuxNetworkOptions network)
    {
        var hosts = Clean(network.Hosts);
        var dns = Clean(network.DnsServers).Count + Clean(network.SearchDomains).Count + network.Interfaces.Sum(i => i.DnsServers.Count + i.SearchDomains.Count) > 0;
        if (context.Target.Kind != LinuxTargetKind.Installed || !(dns || (context.Image.Installer != LinuxInstaller.None && network.Interfaces.Count + hosts.Count > 0)))
        {
            return null;
        }

        return new LinuxStep
        {
            Name = "network-settle",
            Title = "Réseau au premier démarrage",
            Moment = LinuxMoment.FirstBoot,
            Stage = LinuxStage.Start,
            Body = $"ntl_network_settle {Dns(network)}{string.Concat(hosts.Select(h => " " + LinuxShell.Quote(h)))}",
        };
    }

    private static string Dns(LinuxNetworkOptions network) =>
        LinuxShell.Quote(string.Join(' ', Clean(network.DnsServers))) + " " + LinuxShell.Quote(string.Join(' ', Clean(network.SearchDomains)));

    private static LinuxStep? Proxy(LinuxPlanContext context, LinuxProxy proxy)
    {
        var url = ProxyUrl(proxy);
        var auto = proxy.AutoConfigUrl?.Trim() ?? string.Empty;
        if (url.Length + auto.Length == 0)
        {
            return null;
        }

        // L'adresse peut contenir un mot de passe : elle passe par l'entrée standard, et l'aperçu ne le montre pas.
        return new LinuxStep
        {
            Name = "network-proxy",
            Title = "Proxy",

            // Après les logiciels : la machine qui construit ne joint pas forcément ce proxy.
            Stage = LinuxStage.Deployment,
            Body = "ntl_network_proxy \"$PROXY\" " + string.Join(' ', new[] { auto }.Concat(Clean(proxy.Exceptions)).Select(LinuxShell.Quote)),
            Secrets = new Dictionary<string, string> { ["PROXY"] = context.SecretUrl(url, "Adresse du proxy", "linux.network.proxy.url") ?? string.Empty },
            Lines = [.. url.Length > 0 ? [HideUser(url)] : Array.Empty<string>(), .. auto.Length > 0 ? [auto] : Array.Empty<string>()],
        };
    }

    /// <summary>Adresse complète : <c>proxy:3128</c> devient <c>http://proxy:3128</c> ; vide sans proxy.</summary>
    internal static string ProxyUrl(LinuxProxy proxy)
    {
        var url = proxy.Url?.Trim() ?? string.Empty;
        return url.Length == 0 || url.Contains("://", StringComparison.Ordinal) ? url : "http://" + url;
    }

    internal static string HideUser(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.UserInfo.Length > 0 ? url.Replace(uri.UserInfo + "@", "•••@", StringComparison.Ordinal) : url;

    private static void CheckInterface(LinuxCheckContext context, LinuxNetworkOptions network, LinuxInterface item, int index)
    {
        var path = $"linux.network.interfaces[{index}]";
        var match = item.Match.Trim();
        if (match.Length == 0)
        {
            context.Error("NTL-LNET-101", path + ".match", "Carte réseau sans nom.", "Nom (enp1s0), motif (en*) ou adresse MAC.");
        }
        else if (match.Any(c => char.IsWhiteSpace(c) || c is '/' or '\'' or '"' or '\\' or ';'))
        {
            context.Error("NTL-LNET-102", path + ".match", $"Nom de carte impossible : {match}");
        }
        else if (network.Interfaces.Take(index).Any(i => string.Equals(i.Match.Trim(), match, StringComparison.Ordinal) && i.Vlan == item.Vlan))
        {
            context.Warn("NTL-LNET-103", path + ".match", $"Carte réglée deux fois : {match}");
        }

        for (var i = 0; i < item.Addresses.Count; i++)
        {
            if (!LinuxNetworkAddress.IsPrefix(item.Addresses[i].Trim()))
            {
                context.Error("NTL-LNET-104", $"{path}.addresses[{i}]", $"Adresse à écrire avec son préfixe : {item.Addresses[i]}", "Exemple : 192.168.1.10/24");
            }
            else if (network.DisableIpv6 && LinuxNetworkAddress.IsIpv6(item.Addresses[i]))
            {
                context.Warn("NTL-LNET-105", $"{path}.addresses[{i}]", "Adresse IPv6 sans effet : IPv6 est désactivé.");
            }
        }

        if (!item.Dhcp && item.Addresses.Count == 0)
        {
            context.Warn("NTL-LNET-106", path + ".addresses", $"Carte {match} sans aucune adresse.");
        }

        for (var i = 0; i < item.Gateways.Count; i++)
        {
            if (!LinuxNetworkAddress.IsIp(item.Gateways[i].Trim()))
            {
                context.Error("NTL-LNET-107", $"{path}.gateways[{i}]", $"Passerelle invalide : {item.Gateways[i]}");
            }
        }

        CheckServers(context, item.DnsServers, path + ".dnsServers");
        CheckDomains(context, item.SearchDomains, path + ".searchDomains");
        if (item.Vlan is < 1 or > 4094)
        {
            context.Error("NTL-LNET-110", path + ".vlan", "Numéro de VLAN hors de 1 à 4094.");
        }

        if (item.Mtu is < 68 or > 65535)
        {
            context.Error("NTL-LNET-111", path + ".mtu", "MTU hors de 68 à 65535.");
        }
    }

    private static void CheckServers(LinuxCheckContext context, List<string> servers, string path)
    {
        for (var i = 0; i < servers.Count; i++)
        {
            if (!LinuxNetworkAddress.IsIp(servers[i].Trim()))
            {
                context.Error("NTL-LNET-108", $"{path}[{i}]", $"Serveur DNS invalide : {servers[i]}", "Une adresse IP est attendue.");
            }
        }
    }

    private static void CheckDomains(LinuxCheckContext context, List<string> domains, string path)
    {
        for (var i = 0; i < domains.Count; i++)
        {
            if (!DomainName().IsMatch(domains[i].Trim()))
            {
                context.Error("NTL-LNET-109", $"{path}[{i}]", $"Domaine de recherche invalide : {domains[i]}");
            }
        }
    }

    private static void CheckWifi(LinuxCheckContext context, LinuxWifi wifi, string path)
    {
        if (Encoding.UTF8.GetByteCount(wifi.Ssid) is 0 or > 32)
        {
            context.Error("NTL-LNET-112", path + ".ssid", "Nom du réseau Wi-Fi absent ou de plus de 32 octets.");
        }

        if (wifi.Security != LinuxWifiSecurity.Open && wifi.Key is null)
        {
            context.Warn("NTL-LNET-113", path + ".key", $"Wi-Fi « {wifi.Ssid} » sans clé.");
        }

        if (wifi.Security is not (LinuxWifiSecurity.Enterprise or LinuxWifiSecurity.EnterpriseCertificate))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(wifi.Identity))
        {
            context.Warn("NTL-LNET-114", path + ".identity", $"Wi-Fi « {wifi.Ssid} » sans identifiant.");
        }

        if (string.IsNullOrWhiteSpace(wifi.AuthorityFile))
        {
            context.Warn("NTL-LNET-115", path + ".authorityFile", $"Wi-Fi « {wifi.Ssid} » : serveur d'authentification non vérifié.", "Un faux point d'accès peut recueillir l'identifiant.");
        }

        if (wifi.Security == LinuxWifiSecurity.EnterpriseCertificate && string.IsNullOrWhiteSpace(wifi.CertificateFile))
        {
            context.Error("NTL-LNET-116", path + ".certificateFile", $"Wi-Fi « {wifi.Ssid} » sans certificat du poste.");
        }
    }

    private static void CheckProxy(LinuxCheckContext context, LinuxProxy proxy)
    {
        var url = ProxyUrl(proxy);
        if (url.Length > 0 && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Host.Length == 0 || url.AsSpan().IndexOfAny(" \t'\"\\$`") >= 0))
        {
            context.Error("NTL-LNET-140", "linux.network.proxy.url", "Adresse de proxy invalide.", "Exemple : http://proxy:3128");
        }
        else if (url.Length > 0 && new Uri(url).UserInfo.Contains(':', StringComparison.Ordinal))
        {
            context.Warn("NTL-LNET-141", "linux.network.proxy.url", "Mot de passe du proxy lisible par tous les utilisateurs du poste.");
        }

        if (proxy.AutoConfigUrl?.Trim() is { Length: > 0 } auto && (!Uri.TryCreate(auto, UriKind.Absolute, out _) || auto.AsSpan().IndexOfAny(" '\"\\") >= 0))
        {
            context.Error("NTL-LNET-142", "linux.network.proxy.autoConfigUrl", "Adresse du script de proxy invalide.");
        }

        for (var i = 0; i < proxy.Exceptions.Count; i++)
        {
            if (proxy.Exceptions[i].Trim().AsSpan().IndexOfAny(" ,;'\"\\$`") >= 0)
            {
                context.Error("NTL-LNET-143", $"linux.network.proxy.exceptions[{i}]", $"Exception de proxy invalide : {proxy.Exceptions[i]}");
            }
        }
    }

    private static List<string> Clean(IEnumerable<string> values) => values.Select(v => v.Trim()).Where(v => v.Length > 0).ToList();

    private static IEnumerable<string> Values(string key, IEnumerable<string> values) => Clean(values).Select(v => $"{key}={v}");

    private static string Camel(Enum value)
    {
        var text = value.ToString();
        return char.ToLowerInvariant(text[0]) + text[1..];
    }

    [GeneratedRegex(@"^linux\.network\.wifi\[(\d+)\]\.key$")]
    private static partial Regex SecretPath();

    [GeneratedRegex(@"^[A-Za-z0-9_]([A-Za-z0-9_.-]*[A-Za-z0-9])?$")]
    private static partial Regex DomainName();
}
