using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Devices;

/// <summary>Adresse d'une imprimante, telle que CUPS l'attend.</summary>
public static partial class LinuxPrinterAddress
{
    /// <summary>Protocoles des distributions courantes, et de HPLIP.</summary>
    internal static readonly string[] KnownSchemes =
        ["ipp", "ipps", "http", "https", "socket", "lpd", "smb", "usb", "dnssd", "mdns", "hp", "hpfax", "parallel", "serial", "beh", "file"];

    /// <summary>Complète une adresse : <c>192.168.1.20</c> → <c>ipp://192.168.1.20/ipp/print</c>, <c>\\srv\hall</c> → <c>smb://srv/hall</c> ; null si elle est impossible.</summary>
    /// <param name="address">Texte saisi.</param>
    /// <param name="isAutomatic">L'imprimante donne elle-même son pilote ; sinon, un nom seul désigne le port 9100.</param>
    public static string? Complete(string? address, bool isAutomatic)
    {
        var text = address?.Trim() ?? string.Empty;
        if (text.Length == 0 || text.Any(char.IsControl))
        {
            return null;
        }

        if (text.StartsWith(@"\\", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal))
        {
            var parts = text.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            return parts.Length is 2 or 3 ? "smb://" + string.Join('/', parts.Select(Uri.EscapeDataString)) : null;
        }

        if (Scheme(text) is not { } scheme)
        {
            return !Host().IsMatch(text) ? null
                : isAutomatic ? $"ipp://{text}/ipp/print"
                : HasPort().IsMatch(text) ? "socket://" + text : $"socket://{text}:9100";
        }

        text = scheme + text[scheme.Length..].Replace(" ", "%20", StringComparison.Ordinal);
        if (text.IndexOf("://", StringComparison.Ordinal) is not (> 0 and var separator))
        {
            return text;
        }

        var rest = text[(separator + 3)..];
        if (rest.Length == 0 || (rest[0] == '/' && scheme is not ("file" or "beh" or "hp" or "hpfax" or "usb")))
        {
            return null;
        }

        return scheme switch
        {
            "ipp" or "ipps" or "http" or "https" when rest.TrimEnd('/').IndexOf('/', StringComparison.Ordinal) < 0 => text.TrimEnd('/') + "/ipp/print",
            "smb" or "lpd" when rest.TrimEnd('/').IndexOf('/', StringComparison.Ordinal) < 0 => null,
            _ => text,
        };
    }

    /// <summary>Protocole de l'adresse, en minuscules ; null pour un nom seul.</summary>
    public static string? Scheme(string? address) =>
        SchemePart().Match(address?.Trim() ?? string.Empty) is { Success: true } match ? match.Groups[1].Value.ToLowerInvariant() : null;

    /// <summary>Un mot de passe est écrit dans l'adresse, telle qu'elle est saisie.</summary>
    internal static bool HasPassword(string? address) => UserPart().IsMatch(address?.Trim() ?? string.Empty);

    /// <summary>Une imprimante de ce protocole peut donner elle-même son pilote.</summary>
    internal static bool IsAutomatic(string uri) => Scheme(uri) is "ipp" or "ipps" || (Scheme(uri) is "dnssd" or "mdns" && uri.Contains("._ipp", StringComparison.Ordinal));

    [GeneratedRegex(@"^([A-Za-z][A-Za-z0-9+.-]*):/", RegexOptions.CultureInvariant)]
    private static partial Regex SchemePart();

    [GeneratedRegex(@"^(\[[0-9A-Fa-f:.%]+\]|[A-Za-z0-9_]([A-Za-z0-9._-]*[A-Za-z0-9_])?)(:[0-9]{1,5})?$", RegexOptions.CultureInvariant)]
    private static partial Regex Host();

    [GeneratedRegex(@":[0-9]{1,5}$", RegexOptions.CultureInvariant)]
    private static partial Regex HasPort();

    [GeneratedRegex(@"^(?:(?:[A-Za-z][A-Za-z0-9+.-]*:)?//[^/]*:[^/]*@|\\\\[^\\]*:[^\\]*@)", RegexOptions.CultureInvariant)]
    private static partial Regex UserPart();
}
