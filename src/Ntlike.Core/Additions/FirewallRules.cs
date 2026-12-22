using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Additions;

/// <summary>
/// Règles du pare-feu au format du registre (<c>v2.x|Action=…|</c>), grammaire décrite par [MS-GPFAS] 2.2.2.
/// </summary>
internal static class FirewallRules
{
    public const string Key = @"HKLM\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";

    /// <summary>Plages de ports et mots clés étendus d'adresses compris : présent depuis Windows 8.1.</summary>
    private const string Version = "v2.20";

    private static readonly Dictionary<string, string> AddressKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LocalSubnet"] = "LocalSubnet",
        ["DNS"] = "DNS",
        ["DHCP"] = "DHCP",
        ["WINS"] = "WINS",
        ["DefaultGateway"] = "DefaultGateway",
    };

    private static readonly Dictionary<string, string> ExtendedAddressKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Internet"] = "IntErnet",
        ["Intranet"] = "IntrAnet",
    };

    /// <summary>Valeur du registre. Le nom de la valeur est un GUID calculé d'après la règle : la même règle n'est écrite qu'une fois.</summary>
    public static RegistryOperation ToOperation(FirewallRuleAddition rule)
    {
        var data = ToRegistryValue(rule);
        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(data)).AsSpan(0, 16));
        return RegistryOperation.SetString(Key, id.ToString("B").ToUpperInvariant(), data);
    }

    public static string ToRegistryValue(FirewallRuleAddition rule)
    {
        var text = new StringBuilder(Version).Append('|');
        void Field(string name, string value) => text.Append(name).Append('=').Append(value).Append('|');

        Field("Action", rule.Action == FirewallAction.Block ? "Block" : "Allow");
        Field("Active", "TRUE");
        Field("Dir", rule.Direction == FirewallDirection.Outbound ? "Out" : "In");
        var protocol = rule.Protocol switch
        {
            FirewallProtocol.Tcp => "6",
            FirewallProtocol.Udp => "17",
            FirewallProtocol.IcmpV4 => "1",
            FirewallProtocol.IcmpV6 => "58",
            _ => null,
        };
        if (protocol is not null)
        {
            Field("Protocol", protocol);
        }

        if ((rule.Profiles & FirewallProfiles.All) != FirewallProfiles.All)
        {
            foreach (var profile in new[] { FirewallProfiles.Domain, FirewallProfiles.Private, FirewallProfiles.Public }.Where(p => rule.Profiles.HasFlag(p)))
            {
                Field("Profile", profile.ToString());
            }
        }

        foreach (var (ports, prefix, local) in new[] { (rule.LocalPorts, "LPort", true), (rule.RemotePorts, "RPort", false) })
        {
            foreach (var part in Split(ports))
            {
                var port = Port(rule, part, local) ?? throw new ArgumentException($"Port invalide : {part}", nameof(rule));
                Field(port.Extended ? prefix + "2_10" : prefix, port.Value);
            }
        }

        foreach (var part in Split(rule.RemoteAddresses))
        {
            foreach (var (name, value) in Address(part) ?? throw new ArgumentException($"Adresse invalide : {part}", nameof(rule)))
            {
                Field(name, value);
            }
        }

        if (!string.IsNullOrWhiteSpace(rule.Program))
        {
            Field("App", rule.Program.Trim().Trim('"'));
        }

        if (!string.IsNullOrWhiteSpace(rule.Service))
        {
            Field("Svc", rule.Service.Trim());
        }

        Field("Name", rule.Name.Trim());
        return text.ToString();
    }

    /// <summary>Premier port invalide de la liste, ou null.</summary>
    public static string? InvalidPort(FirewallRuleAddition rule, string ports, bool local) =>
        Split(ports).DefaultIfEmpty(string.Empty).FirstOrDefault(p => Port(rule, p, local) is null);

    /// <summary>Première adresse invalide de la liste, ou null.</summary>
    public static string? InvalidAddress(string addresses) => Split(addresses).DefaultIfEmpty(string.Empty).FirstOrDefault(a => Address(a) is null);

    private static string[] Split(string? list) => (list ?? string.Empty).Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static (bool Extended, string Value)? Port(FirewallRuleAddition rule, string text, bool local)
    {
        if (text.Equals("RPC", StringComparison.OrdinalIgnoreCase) && local && rule is { Direction: FirewallDirection.Inbound, Protocol: FirewallProtocol.Tcp })
        {
            return (false, "RPC");
        }

        if (text.Equals("RPCEPMap", StringComparison.OrdinalIgnoreCase) && local && rule is { Direction: FirewallDirection.Inbound, Protocol: FirewallProtocol.Tcp })
        {
            return (false, "RPC-EPMap");
        }

        var bounds = text.Split('-');
        var numbers = bounds.Select(b => ushort.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1).ToList();
        if (numbers.Count > 2 || numbers.Contains(-1) || (numbers.Count == 2 && numbers[0] > numbers[1]))
        {
            return null;
        }

        var value = string.Join('-', numbers.Distinct().Select(n => n.ToString(CultureInfo.InvariantCulture)));
        return (value.Contains('-', StringComparison.Ordinal), value);
    }

    private static IReadOnlyList<(string Name, string Value)>? Address(string text)
    {
        if (AddressKeywords.TryGetValue(text, out var keyword))
        {
            return [("RA4", keyword), ("RA6", keyword)];
        }

        if (ExtendedAddressKeywords.TryGetValue(text, out keyword))
        {
            return [("RA42", keyword), ("RA62", keyword)];
        }

        if (text.Split('-') is [var first, var last])
        {
            return Parse(first) is { } low && Parse(last) is { } high && low.AddressFamily == high.AddressFamily
                && low.GetAddressBytes().AsSpan().SequenceCompareTo(high.GetAddressBytes()) <= 0
                    ? [(Name(low), $"{low}-{high}")]
                    : null;
        }

        var parts = text.Split('/');
        if (parts.Length > 2 || Parse(parts[0]) is not { } address)
        {
            return null;
        }

        if (parts.Length == 1)
        {
            return [(Name(address), address.ToString())];
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return byte.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var length) && length <= 128
                ? [("RA6", $"{address}/{length.ToString(CultureInfo.InvariantCulture)}")]
                : null;
        }

        // Le registre écrit le masque en notation pointée.
        uint mask;
        if (byte.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prefix) && prefix <= 32)
        {
            mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
        }
        else if (Parse(parts[1]) is { AddressFamily: AddressFamily.InterNetwork } dotted)
        {
            mask = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(dotted.GetAddressBytes());
            if ((~mask & (~mask + 1)) != 0)
            {
                return null;
            }
        }
        else
        {
            return null;
        }

        var bytes = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, mask);
        return [("RA4", $"{address}/{new IPAddress(bytes)}")];
    }

    private static string Name(IPAddress address) => address.AddressFamily == AddressFamily.InterNetwork ? "RA4" : "RA6";

    private static IPAddress? Parse(string text) => HostsFile.IsAddress(text) && !text.Contains('%', StringComparison.Ordinal) ? IPAddress.Parse(text.Trim()) : null;
}
