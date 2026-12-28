using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Registration;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Security;

/// <summary>Connexion que le preset demande au poste d'ouvrir.</summary>
/// <param name="Name">Ce qui en a besoin.</param>
/// <param name="Host">Serveur ; null s'il n'est connu que du poste.</param>
/// <param name="Port">Port du serveur.</param>
/// <param name="Protocol"><c>tcp</c> ou <c>udp</c>.</param>
internal sealed record LinuxFirewallNeed(string Name, string? Host, int Port, string Protocol = "tcp")
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Name} : {(Host is null ? string.Empty : Host + ", ")}{Port}/{Protocol}");
}

/// <summary>Connexions sortantes du preset, comparées aux règles du pare-feu.</summary>
internal static partial class LinuxFirewallNeeds
{
    /// <summary>Ports des services courants, sous les noms de <c>/etc/services</c>, d'ufw et de firewalld.</summary>
    private static readonly Dictionary<string, int[]> Services = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ssh"] = [22], ["openssh"] = [22], ["smtp"] = [25], ["domain"] = [53], ["dns"] = [53], ["http"] = [80], ["www"] = [80], ["kerberos"] = [88], ["ntp"] = [123],
        ["ldap"] = [389], ["https"] = [443], ["microsoft-ds"] = [445], ["smb"] = [445], ["samba"] = [139, 445], ["samba-client"] = [], ["kpasswd"] = [464], ["printer"] = [515],
        ["ipp"] = [631], ["ipp-client"] = [], ["cups"] = [631], ["ldaps"] = [636], ["nfs"] = [2049], ["freeipa-4"] = [80, 88, 389, 443, 464, 636],
    };

    /// <summary>Ce que les règles empêchent, dans l'ordre du preset.</summary>
    public static IReadOnlyList<LinuxFirewallNeed> Closed(Preset preset, LinuxImageInfo? image)
    {
        var firewall = preset.Linux.Security.Firewall;
        var needs = All(preset, image).Where(n => n.Host is null || !IsLocal(n.Host)).Distinct().ToList();
        return needs.Where(n => !IsOpen(n, firewall)).ToList();
    }

    /// <summary>Vrai si les règles laissent sortir la connexion, ou si rien ne permet d'en juger.</summary>
    internal static bool IsOpen(LinuxFirewallNeed need, LinuxFirewallOptions firewall)
    {
        var rules = firewall.Rules.Where(r => r.Direction == LinuxFirewallDirection.Outgoing).ToList();
        if (rules.Any(r => r.Block && Matches(r, need) == true))
        {
            return false;
        }

        return firewall is not { Enabled: true, BlockOutgoing: true } || rules.Any(r => !r.Block && Matches(r, need) != false);
    }

    /// <summary>Vrai si la règle vise la connexion ; null si l'adresse ou le service ne se comparent pas.</summary>
    private static bool? Matches(LinuxFirewallRule rule, LinuxFirewallNeed need)
    {
        if (rule.Protocol?.Trim() is { Length: > 0 } protocol && !protocol.Equals(need.Protocol, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var isSure = string.IsNullOrWhiteSpace(rule.Source);
        if (rule.Port.Trim() is { Length: > 0 } port)
        {
            if (LinuxSecurityModule.PortRange(port) is { } range)
            {
                if (need.Port < range.First || need.Port > range.Last)
                {
                    return false;
                }
            }
            else if (Services.TryGetValue(port, out var ports) && ports.Length > 0)
            {
                if (!ports.Contains(need.Port))
                {
                    return false;
                }
            }
            else
            {
                isSure = false;
            }
        }

        if (rule.Destination?.Trim() is { Length: > 0 } destination)
        {
            if (need.Host is null || !IPAddress.TryParse(need.Host, out var address))
            {
                return null;
            }

            if (!Contains(destination, address))
            {
                return false;
            }
        }

        return isSure ? true : null;
    }

    internal static bool Contains(string prefix, IPAddress address)
    {
        var parts = prefix.Split('/');
        if (!IPAddress.TryParse(parts[0], out var network) || network.AddressFamily != address.AddressFamily)
        {
            return false;
        }

        var (left, right) = (network.GetAddressBytes(), address.GetAddressBytes());
        var length = parts.Length > 1 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var given) ? Math.Min(given, left.Length * 8) : left.Length * 8;
        return Enumerable.Range(0, length).All(i => ((left[i / 8] ^ right[i / 8]) & (0x80 >> (i % 8))) == 0);
    }

    private static bool IsLocal(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));

    private static IEnumerable<LinuxFirewallNeed> All(Preset preset, LinuxImageInfo? image)
    {
        var needs = Named(preset, image).ToList();
        var linux = preset.Linux;
        var servers = linux.Network.DnsServers.Concat(linux.Network.Interfaces.SelectMany(i => i.DnsServers)).Concat(linux.Domain.Enabled ? linux.Domain.DnsServers : [])
            .Select(s => s.Split('#')[0].Trim()).Where(s => IPAddress.TryParse(s, out _)).ToList();
        if (needs.Any(n => n.Host is not null && !IPAddress.TryParse(n.Host, out _)) || servers.Count > 0)
        {
            foreach (var server in servers.Count > 0 ? servers : [null!])
            {
                yield return new LinuxFirewallNeed("DNS", server, 53, "udp");
            }
        }

        foreach (var need in needs)
        {
            yield return need;
        }
    }

    private static IEnumerable<LinuxFirewallNeed> Named(Preset preset, LinuxImageInfo? image)
    {
        var linux = preset.Linux;
        foreach (var server in linux.Identity.TimeServers.Select(s => s.Trim()).Where(s => s.Length > 0))
        {
            yield return new("heure", server, 123, "udp");
        }

        foreach (var need in Directory(linux))
        {
            yield return need;
        }

        foreach (var need in Web(linux, image))
        {
            yield return need;
        }

        var fog = preset.Deployment.Fog;
        if (fog is { Enabled: true, InstallClient: true } && FogServerAddress.TryParse(fog.ServerUrl, out var server_, string.IsNullOrWhiteSpace(fog.ClientServerAddress) ? null : fog.ClientServerAddress.Trim()))
        {
            yield return new("FOG", server_.WebRootUri.IdnHost, server_.WebRootUri.Port);
        }

        foreach (var share in linux.Shares.Select(s => LinuxShareSource.Parse(s.Source)).OfType<LinuxShareSource>().Where(s => s.Kind != LinuxShareKind.Other))
        {
            var isSmb = share.Kind == LinuxShareKind.Smb;
            var host = isSmb ? share.Device.TrimStart('/').Split('/')[0] : Export().Match(share.Device).Groups[1].Value;
            if (host.Length > 0)
            {
                yield return new("partages", host.Trim('[', ']'), share.Port ?? (isSmb ? 445 : 2049));
            }
        }

        foreach (var printer in linux.Printers)
        {
            if (Uri.TryCreate(LinuxPrinterAddress.Complete(printer.Address, isAutomatic: string.IsNullOrWhiteSpace(printer.Model) && string.IsNullOrWhiteSpace(printer.PpdFile)), UriKind.Absolute, out var address)
                && address.IdnHost.Length > 0 && PrinterPort(address) is { } port)
            {
                yield return new("imprimantes", address.IdnHost, port);
            }
        }
    }

    /// <summary>Active Directory, FreeIPA ou serveurs LDAP.</summary>
    private static IEnumerable<LinuxFirewallNeed> Directory(LinuxOptions linux)
    {
        var options = linux.Domain;
        if (!options.Enabled)
        {
            yield break;
        }

        if (options.Directory == LinuxDirectory.Ldap)
        {
            foreach (var server in LinuxLdapDirectory.Servers(options))
            {
                yield return new("annuaire", server.Host, server.Port);
            }

            var kerberos = string.IsNullOrWhiteSpace(options.Ldap.KerberosServer) ? options.DnsDomain : options.Ldap.KerberosServer;
            if (options.HasKerberos && Host(kerberos) is { } center)
            {
                yield return new("Kerberos", center.Name, center.Port ?? 88);
            }

            yield break;
        }

        if ((string.IsNullOrWhiteSpace(options.Server) ? options.Domain : options.Server).Trim() is not { Length: > 0 } domain)
        {
            yield break;
        }

        // FreeIPA sert aussi son interface web, que la jonction appelle ; les stratégies de groupe et Winbind passent par SMB.
        IEnumerable<int> ports = options.Directory == LinuxDirectory.FreeIpa ? [88, 389, 443, 464]
            : options.GroupPolicyAccess || options.Client == LinuxDomainClient.Winbind ? [88, 389, 445, 464] : [88, 389, 464];
        foreach (var port in ports)
        {
            yield return new("domaine", domain, port);
        }

        if (options.TimeFromDomain && linux.Identity.TimeServers.All(string.IsNullOrWhiteSpace))
        {
            yield return new("heure", domain, 123, "udp");
        }
    }

    /// <summary>« serveur » ou « serveur:port ».</summary>
    private static (string Name, int? Port)? Host(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        var colon = value.IndexOf(':', StringComparison.Ordinal);
        return value.Length == 0 ? null
            : colon > 0 && colon == value.LastIndexOf(':') && int.TryParse(value[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? (value[..colon], port) : (value.Trim('[', ']'), null);
    }

    /// <summary>Serveur de l'éditeur, ou celui du site.</summary>
    private static LinuxFirewallNeed? Registration(LinuxOptions linux, LinuxImageInfo? image)
    {
        if (!LinuxRegistration.IsRequested(image, linux.Registration))
        {
            return null;
        }

        var publisher = LinuxRegistration.Of(image, linux.Registration);
        return publisher != LinuxPublisher.Ubuntu && LinuxRegistration.Server(linux.Registration.Server) is { } server ? new("abonnement", server.IdnHost, server.Port)
            : new("abonnement", publisher switch { LinuxPublisher.Ubuntu => "contracts.canonical.com", LinuxPublisher.RedHat => "subscription.rhsm.redhat.com", _ => "scc.suse.com" }, 443);
    }

    /// <summary>Téléchargements du poste ; un proxy les prend tous.</summary>
    private static IEnumerable<LinuxFirewallNeed> Web(LinuxOptions linux, LinuxImageInfo? image)
    {
        if (Address("proxy", linux.Network.Proxy.Url) is { } proxy)
        {
            yield return proxy;
            yield break;
        }

        if (Registration(linux, image) is { } registration)
        {
            yield return registration;
        }

        var repositories = linux.Repositories.Add.Where(r => r is { Enabled: true, BuildOnly: false })
            .Select(r => r.Url.TrimStart().StartsWith("ppa:", StringComparison.OrdinalIgnoreCase) ? "https://ppa.launchpadcontent.net" : r.Url);
        IEnumerable<string?> mirrors = linux.Repositories.MirrorBuildOnly ? [] : [linux.Repositories.Mirror, linux.Repositories.SecurityMirror];
        var remotes = linux.Flatpaks.Remotes.Select(r => r.Url);
        var software = linux.Software.Items.Where(i => i.Moment != LinuxMoment.Image && !i.Embed).Select(i => i.Source);
        foreach (var need in repositories.Concat(mirrors).Select(u => Address("dépôts", u)).Concat(remotes.Select(u => Address("Flatpak", u))).Concat(software.Select(u => Address("logiciels", u))))
        {
            if (need is not null)
            {
                yield return need;
            }
        }

        if (linux.Packages.AutomaticUpdates is LinuxAutomaticUpdates.Security or LinuxAutomaticUpdates.All && string.IsNullOrWhiteSpace(linux.Repositories.Mirror) && image is not null)
        {
            yield return new("mises à jour", null, image.Family == LinuxFamily.Debian ? 80 : 443);
        }
    }

    private static LinuxFirewallNeed? Address(string name, string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var address) && address is { Scheme: "http" or "https", Port: > 0 } && address.IdnHost.Length > 0
            ? new(name, address.IdnHost, address.Port) : null;

    private static int? PrinterPort(Uri address) => address.Port > 0 ? address.Port : address.Scheme switch
    {
        "ipp" or "ipps" => 631,
        "socket" => 9100,
        "lpd" => 515,
        "smb" => 445,
        _ => null,
    };

    [GeneratedRegex(@"^(\[[^\]]+\]|[^:/]+):")]
    private static partial Regex Export();
}
