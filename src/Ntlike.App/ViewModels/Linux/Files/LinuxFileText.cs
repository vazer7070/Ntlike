using System.Globalization;
using System.Text;
using Ntlike.Core.Linux.Images;

namespace Ntlike.App.ViewModels.Linux.Files;

/// <summary>Droits, chemins et textes de l'explorateur d'une image Linux.</summary>
internal static class LinuxFileText
{
    /// <summary>Au-delà, le texte d'un fichier n'est ni montré ni modifié ici.</summary>
    public const long MaxText = 512 * 1024;

    /// <summary><c>-rwsr-xr-x</c>.</summary>
    public static string Mode(LinuxEntry entry)
    {
        var text = new StringBuilder(entry.Type switch { LinuxEntryType.Directory => "d", LinuxEntryType.Link => "l", LinuxEntryType.Other => "?", _ => "-" });
        for (var shift = 6; shift >= 0; shift -= 3)
        {
            var bits = entry.Mode >> shift;
            var special = (entry.Mode >> (9 + (shift / 3)) & 1) != 0;
            text.Append((bits & 4) != 0 ? 'r' : '-').Append((bits & 2) != 0 ? 'w' : '-');
            text.Append((special, (bits & 1) != 0, shift) switch
            {
                (true, true, 0) => 't',
                (true, false, 0) => 'T',
                (true, true, _) => 's',
                (true, false, _) => 'S',
                (false, true, _) => 'x',
                _ => '-',
            });
        }

        return text.ToString();
    }

    /// <summary><c>0755</c>.</summary>
    public static string Octal(int mode) => Convert.ToString(mode & 0xFFF, 8).PadLeft(4, '0');

    public static string Parent(string path) => path.LastIndexOf('/') is var index and > 0 ? path[..index] : "/";

    public static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];

    /// <summary>Nom d'un fichier de l'ordinateur, Windows ou non.</summary>
    public static string HostName(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        return trimmed[(trimmed.LastIndexOfAny(['/', '\\']) + 1)..];
    }

    public static string Join(string folder, string name) => folder == "/" ? "/" + name : folder + "/" + name;

    /// <summary>Chemin saisi, rendu absolu et sans « / » final.</summary>
    public static string Clean(string path)
    {
        var parts = path.Trim().Trim('"').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".");
        return "/" + string.Join('/', parts);
    }

    public static bool IsUnder(string path, string folder) =>
        folder == "/" || path == folder || (path.Length > folder.Length && path[folder.Length] == '/' && path.StartsWith(folder, StringComparison.Ordinal));

    /// <summary>Texte UTF-8 d'un contenu ; null s'il est binaire.</summary>
    public static string? Decode(byte[] content)
    {
        if (content.AsSpan().Contains((byte)0))
        {
            return null;
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Noms des comptes ou des groupes, d'après <c>/etc/passwd</c> ou <c>/etc/group</c>.</summary>
    public static IReadOnlyDictionary<int, string> Names(string? text)
    {
        var names = new Dictionary<int, string>();
        foreach (var parts in (text ?? string.Empty).Split('\n').Select(l => l.Split(':')).Where(p => p.Length > 2))
        {
            if (int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                names.TryAdd(id, parts[0]);
            }
        }

        return names;
    }
}
