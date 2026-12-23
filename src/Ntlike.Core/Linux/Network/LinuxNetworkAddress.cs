using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Ntlike.Core.Linux.Network;

/// <summary>Formes des adresses acceptées dans les réglages Linux.</summary>
public static class LinuxNetworkAddress
{
    public static bool IsIp(string? text) => IPAddress.TryParse(text, out var address)
        && (address.AddressFamily == AddressFamily.InterNetworkV6 ? !text!.Contains('%', StringComparison.Ordinal) : text!.Count(c => c == '.') == 3);

    /// <summary>Adresse avec son préfixe (<c>192.168.1.10/24</c>).</summary>
    public static bool IsPrefix(string? text)
    {
        var parts = (text ?? string.Empty).Split('/');
        return parts.Length == 2 && IsIp(parts[0]) && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var length)
            && length <= (IsIpv6(parts[0]) ? 128 : 32);
    }

    public static bool IsIpv6(string? text) => text?.Contains(':', StringComparison.Ordinal) == true;
}
