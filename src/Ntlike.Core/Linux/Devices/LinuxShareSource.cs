using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Devices;

/// <summary>Protocole d'un partage.</summary>
public enum LinuxShareKind
{
    Smb,

    Nfs,

    /// <summary>Autre adresse, ouverte seulement par le gestionnaire de fichiers.</summary>
    Other,
}

/// <summary>Partage lu dans le preset.</summary>
/// <param name="Kind">Protocole.</param>
/// <param name="Device">Écriture de <c>mount</c> : <c>//serveur/partage</c>, <c>serveur:/chemin</c>.</param>
/// <param name="Address">Écriture du gestionnaire de fichiers : <c>smb://serveur/partage</c>.</param>
/// <param name="Name">Dernier élément du chemin, ou le serveur.</param>
public sealed partial record LinuxShareSource(LinuxShareKind Kind, string Device, string Address, string Name)
{
    /// <summary>Lit <c>//srv/x</c>, <c>\\srv\x</c>, <c>smb://srv/x</c>, <c>srv:/x</c>, <c>nfs://srv/x</c> ou une autre adresse ; null si elle est impossible.</summary>
    public static LinuxShareSource? Parse(string? source)
    {
        var text = source?.Trim() ?? string.Empty;
        if (text.Length == 0 || text.Any(char.IsControl))
        {
            return null;
        }

        if (Url().Match(text) is { Success: true } url)
        {
            var (scheme, server, path) = (url.Groups[1].Value.ToLowerInvariant(), url.Groups[2].Value, url.Groups[3].Value);
            var plain = Uri.UnescapeDataString(path);
            return scheme switch
            {
                "smb" or "cifs" when plain.Trim('/').Length > 0 => Smb([server, .. plain.Split('/', StringSplitOptions.RemoveEmptyEntries)]),
                "nfs" or "nfs4" => plain.Length == 0 ? null : Nfs(server, plain),
                _ => new LinuxShareSource(LinuxShareKind.Other, text, scheme + text[scheme.Length..].Replace(" ", "%20", StringComparison.Ordinal), Last(plain) ?? server),
            };
        }

        if (text.StartsWith(@"\\", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal))
        {
            return Smb(text.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries));
        }

        return Export().Match(text) is { Success: true } export ? Nfs(export.Groups[1].Value, export.Groups[2].Value) : null;
    }

    private static LinuxShareSource? Smb(string[] parts) => parts.Length < 2 || parts[0].Contains(' ', StringComparison.Ordinal) ? null : new LinuxShareSource(
        LinuxShareKind.Smb, "//" + string.Join('/', parts), $"smb://{parts[0]}/{string.Join('/', parts.Skip(1).Select(Uri.EscapeDataString))}", parts[^1]);

    private static LinuxShareSource Nfs(string server, string path) => new(
        LinuxShareKind.Nfs, server + ":" + path, $"nfs://{server}{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}", Last(path) ?? server.Trim('[', ']'));

    private static string? Last(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries) is [.., var last] ? last : null;

    [GeneratedRegex(@"^([A-Za-z][A-Za-z0-9+.-]*)://([^/\s]+)(/.*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Url();

    [GeneratedRegex(@"^(\[[0-9A-Fa-f:.%]+\]|[A-Za-z0-9_][A-Za-z0-9._-]*):(/(?!/).*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Export();
}
