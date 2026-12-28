using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Additions;

/// <summary>Cartes nommées par les fragments du fichier de réponses : ce que l'utilisateur y a écrit l'emporte.</summary>
/// <param name="Addresses">Cartes de <c>Microsoft-Windows-TCPIP</c>.</param>
/// <param name="Dns">Cartes de <c>Microsoft-Windows-DNS-Client</c>.</param>
/// <param name="NetBios">Cartes de <c>Microsoft-Windows-NetBT</c>.</param>
internal sealed record AnsweredAdapters(IReadOnlyList<string> Addresses, IReadOnlyList<string> Dns, IReadOnlyList<string> NetBios);

/// <summary>
/// Cartes réseau (<c>additions.networkAdapters</c>). Un script gardé sur le poste les règle pendant la passe specialize, quand NTLike
/// écrit le fichier de réponses, puis au début de la post-installation. Une jonction faite par le fichier de réponses passe avant ce
/// script : seul ce cas reçoit aussi les composants <c>Microsoft-Windows-TCPIP</c> et <c>Microsoft-Windows-DNS-Client</c>.
/// </summary>
internal static partial class NetworkAdapters
{
    /// <summary>Sous-dossier de la charge utile, gardé sur le poste : cartes et lecteurs réseau.</summary>
    public const string Folder = "Network";

    public const string ScriptName = "Adapters.ps1";

    public const string TcpIpComponent = "Microsoft-Windows-TCPIP";
    public const string DnsComponent = "Microsoft-Windows-DNS-Client";
    public const string NetBiosComponent = "Microsoft-Windows-NetBT";

    /// <summary>
    /// Commande de la passe specialize. Le script est absent d'une image qui n'a pas été faite avec ces réglages : la commande est
    /// alors sans effet.
    /// </summary>
    public static readonly string Command =
        $@"cmd.exe /c if exist ""{ScriptPath}"" powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""{ScriptPath}"" -Setup";

    private const string ScriptPath = PayloadConventions.RootCmdExpression + @"\" + Folder + @"\" + ScriptName;

    /// <summary>Adresse MAC sous la forme <c>00-11-22-33-44-55</c>, ou null.</summary>
    public static string? Mac(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        return MacAddress().IsMatch(value)
            ? string.Join('-', Digits(value).Chunk(2).Select(p => new string(p))).ToUpperInvariant()
            : null;

        static string Digits(string value) => value.Replace(":", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>Vrai pour un texte qui ressemble à une adresse MAC sans en être une.</summary>
    public static bool IsBadMac(string? text) => LikeMac().IsMatch(text?.Trim() ?? string.Empty) && Mac(text) is null;

    public static bool IsPattern(string text) => text.IndexOfAny(['*', '?']) >= 0;

    /// <summary>Adresse et longueur de préfixe d'un texte vérifié par <see cref="LinuxNetworkAddress.IsPrefix"/>.</summary>
    public static (IPAddress Address, int Length) Split(string prefix)
    {
        var parts = prefix.Trim().Split('/');
        return (IPAddress.Parse(parts[0]), int.Parse(parts[1], CultureInfo.InvariantCulture));
    }

    public static bool IsIpv4(IPAddress address) => address.AddressFamily == AddressFamily.InterNetwork;

    /// <summary>Masque IPv4 d'une longueur de préfixe.</summary>
    public static string Mask(int length)
    {
        var bits = length == 0 ? 0u : uint.MaxValue << (32 - length);
        return string.Create(CultureInfo.InvariantCulture, $"{bits >> 24}.{(bits >> 16) & 255}.{(bits >> 8) & 255}.{bits & 255}");
    }

    /// <summary>Vrai si <paramref name="address"/> appartient au sous-réseau.</summary>
    public static bool Contains((IPAddress Address, int Length) subnet, IPAddress address)
    {
        var left = subnet.Address.GetAddressBytes();
        var right = address.GetAddressBytes();
        if (left.Length != right.Length)
        {
            return false;
        }

        for (var bit = 0; bit < subnet.Length; bit++)
        {
            var mask = 0x80 >> (bit % 8);
            if ((left[bit / 8] & mask) != (right[bit / 8] & mask))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Nom ou adresse MAC utilisable dans <c>Identifier</c>, ou null si seul le script sait trouver la carte : première carte, motif
    /// ou carte réservée à certains postes.
    /// </summary>
    public static string? Identifier(NetworkAdapterAddition item)
    {
        var match = item.Match?.Trim() ?? string.Empty;
        return match.Length == 0 || IsPattern(match) || item.Computers is { Count: > 0 } ? null : Mac(match) ?? match;
    }

    /// <summary>Adresses qui servent : celles d'IPv6 sont laissées de côté quand il est désactivé sur la carte.</summary>
    private static List<string> Usable(NetworkAdapterAddition item, IEnumerable<string>? values) =>
        [.. (values ?? []).Select(v => v.Trim()).Where(v => !item.DisableIpv6 || !LinuxNetworkAddress.IsIpv6(v))];

    /// <summary>La carte reçoit une adresse, une passerelle ou un serveur DNS dont une jonction peut dépendre.</summary>
    public static bool ChangesAddress(NetworkAdapterAddition item) =>
        !item.Dhcp || item.Addresses is { Count: > 0 } || item.Gateways is { Count: > 0 } || item.DnsServers is { Count: > 0 };

    /// <summary>La jonction est faite par le fichier de réponses, donc avant toute commande de la passe specialize.</summary>
    public static bool JoinsBeforeScripts(DomainJoinOptions? domain) => domain?.Mode == DomainJoinMode.Unattend;

    /// <summary>Cartes nommées dans la passe specialize des fragments activés.</summary>
    public static AnsweredAdapters Answered(UnattendOptions? options)
    {
        var components = (options is { Enabled: true } && string.IsNullOrWhiteSpace(options.CustomAnswerFile) ? options.Fragments ?? [] : [])
            .Where(f => f is { Enabled: true })
            .SelectMany(f => UnattendFragments.Parse(f, out _, out _) ?? [])
            .Where(c => c.Pass == "specialize")
            .ToList();
        List<string> Of(string name) => components
            .Where(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            .SelectMany(c => c.Element.Descendants(UnattendXml.Ns + "Identifier"))
            .Where(e => e.Parent?.Name.LocalName == "Interface")
            .Select(e => Mac(e.Value) ?? e.Value.Trim())
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new AnsweredAdapters(Of(TcpIpComponent), Of(DnsComponent), Of(NetBiosComponent));
    }

    /// <summary>Script <c>Network\Adapters.ps1</c> : cartes du preset, puis traitement.</summary>
    public static string Script(IReadOnlyList<NetworkAdapterAddition> items, AnsweredAdapters answered, string logDirectory, string template)
    {
        var variables = new (string Name, object? Value)[]
        {
            ("NtlAdapters", items.Select(i => (object?)Describe(i)).ToList()),
            ("NtlAnswered", new PsObject(("Addresses", answered.Addresses), ("Dns", answered.Dns), ("NetBios", answered.NetBios))),
            ("NtlLogDirectory", logDirectory),
        };
        return MediaScripts.ToCrLf(
            "param([switch]$Setup)\n"
            + string.Concat(variables.Select(v => $"${v.Name} = {MediaScripts.Value(v.Value)}\n"))
            + template.ReplaceLineEndings("\n").TrimEnd() + "\n");
    }

    private static PsObject Describe(NetworkAdapterAddition item)
    {
        var match = item.Match?.Trim() ?? string.Empty;
        var addresses = Usable(item, item.Addresses).Select(Split).ToList();
        var gateways = Usable(item, item.Gateways).Select(IPAddress.Parse).ToList();
        var servers = Usable(item, item.DnsServers).Select(IPAddress.Parse).ToList();
        static List<object?> Texts(IEnumerable<IPAddress> values, bool ipv4) => values.Where(v => IsIpv4(v) == ipv4).Select(v => (object?)v.ToString()).ToList();
        return new PsObject(
            ("Mac", Mac(match)),
            ("Match", match.Length == 0 || Mac(match) is not null ? null : match),
            ("Computers", (item.Computers ?? []).Select(c => (object?)(Mac(c) ?? c.Trim())).ToList()),
            ("Dhcp", item.Dhcp),
            ("Ipv4", addresses.Where(a => IsIpv4(a.Address)).Select(a => (object?)$"{a.Address} {Mask(a.Length)}").ToList()),
            ("Ipv6", addresses.Where(a => !IsIpv4(a.Address)).Select(a => (object?)$"{a.Address}/{a.Length.ToString(CultureInfo.InvariantCulture)}").ToList()),
            ("Gateways4", Texts(gateways, ipv4: true)),
            ("Gateways6", Texts(gateways, ipv4: false)),
            ("Dns4", Texts(servers, ipv4: true)),
            ("Dns6", Texts(servers, ipv4: false)),
            ("Suffix", Trimmed(item.DnsSuffix)),
            ("Metric", item.Metric),
            ("Mtu", item.Mtu),
            ("Vlan", item.Vlan),
            ("NewName", Trimmed(item.NewName)),
            ("Category", item.Category == NetworkCategoryKind.Keep ? null : item.Category.ToString()),
            ("DisableIpv6", item.DisableIpv6),
            ("DisableNetBios", item.DisableNetBios),
            ("WakeOnLan", item.WakeOnLan));
    }

    private static string? Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Carte de <c>Microsoft-Windows-TCPIP</c>, ou null si elle garde une adresse automatique seule.</summary>
    public static XElement? TcpIpInterface(NetworkAdapterAddition item, string identifier)
    {
        var addresses = Usable(item, item.Addresses);
        var gateways = Usable(item, item.Gateways);
        if (item.Dhcp && addresses.Count == 0 && gateways.Count == 0)
        {
            return null;
        }

        return UnattendXml.Add(
            "Interface",
            null,
            UnattendXml.El("Ipv4Settings", UnattendXml.Bool("DhcpEnabled", item.Dhcp), item.Metric is { } metric ? UnattendXml.Int("Metric", metric) : null),
            UnattendXml.Text("Identifier", identifier),
            addresses.Count == 0 ? null : UnattendXml.El("UnicastIpAddresses", addresses.Select((a, i) => UnattendXml.Add("IpAddress", Key(i), a))),
            gateways.Count == 0 ? null : UnattendXml.El("Routes", gateways.Select((g, i) => UnattendXml.Add(
                "Route",
                null,
                UnattendXml.Text("Identifier", Key(i)),
                UnattendXml.Text("NextHopAddress", g),
                UnattendXml.Text("Prefix", LinuxNetworkAddress.IsIpv6(g) ? "::/0" : "0.0.0.0/0")))));
    }

    /// <summary>Carte de <c>Microsoft-Windows-DNS-Client</c>, ou null si elle garde ses serveurs et son suffixe.</summary>
    public static XElement? DnsInterface(NetworkAdapterAddition item, string identifier)
    {
        var servers = Usable(item, item.DnsServers);
        return servers.Count == 0 && Trimmed(item.DnsSuffix) is null
            ? null
            : UnattendXml.Add(
                "Interface",
                null,
                Trimmed(item.DnsSuffix) is { } suffix ? UnattendXml.Text("DNSDomain", suffix) : null,
                servers.Count == 0 ? null : UnattendXml.El("DNSServerSearchOrder", servers.Select((d, i) => UnattendXml.Add("IpAddress", Key(i), d))),
                UnattendXml.Text("Identifier", identifier));
    }

    private static string Key(int index) => (index + 1).ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^([0-9A-Fa-f]{12}|[0-9A-Fa-f]{2}(:[0-9A-Fa-f]{2}){5}|[0-9A-Fa-f]{2}(-[0-9A-Fa-f]{2}){5}|[0-9A-Fa-f]{4}(\.[0-9A-Fa-f]{4}){2})$", RegexOptions.CultureInvariant)]
    private static partial Regex MacAddress();

    [GeneratedRegex(@"^[0-9A-Fa-f]{1,2}([:-][0-9A-Fa-f]{1,2}){3,}$", RegexOptions.CultureInvariant)]
    private static partial Regex LikeMac();
}
