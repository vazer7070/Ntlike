using System.Collections.Concurrent;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Images.FileSystems;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Media;

/// <summary>
/// Dit si une ISO de Windows attend une touche au démarrage UEFI. Son image d'amorçage est comparée aux <c>efisys*.bin</c> qu'elle porte :
/// c'est la seule preuve, un support peut manquer de <c>efisys_noprompt.bin</c> et la construction garder alors l'autre.
/// </summary>
internal static class IsoBootPrompt
{
    /// <summary>Taille au-delà de laquelle un fichier n'est pas une image d'amorçage.</summary>
    private const int Limit = 32 * 1024 * 1024;

    private static readonly ConcurrentDictionary<(string Path, long Size, DateTime Written), bool?> Known = new();

    /// <summary>Faux si elle démarre sans touche ; null si rien ne le dit.</summary>
    public static bool? Waits(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                return null;
            }

            if (Known.Count > 32)
            {
                Known.Clear();
            }

            return Known.GetOrAdd((file.FullName, file.Length, file.LastWriteTimeUtc), key => Read(key.Path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool? Read(string path)
    {
        try
        {
            using var source = new FileSource(path);
            using var iso = Iso9660Image.Open(source, leaveOpen: true);
            var boots = iso.BootImages.Where(b => b is { Platform: 0xEF, Bootable: true } && b.Offset < source.Length).ToList();
            if (boots.Count == 0)
            {
                return null;
            }

            using var disc = DiscImage.Open(path);
            bool? waits = null;
            foreach (var file in disc.Files.Where(f => f.Size is > 0 and <= Limit && WinPath.GetFileName(f.Path) is var name
                && name.StartsWith("efisys", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)))
            {
                using var stream = disc.OpenRead(file.Path)!;
                var content = new byte[file.Size];
                stream.ReadExactly(content);
                if (!boots.Exists(b => b.Offset + content.Length <= source.Length && source.Read(b.Offset, content.Length).AsSpan().SequenceEqual(content)))
                {
                    continue;
                }

                if (!WinPath.GetFileName(file.Path).Contains("noprompt", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                waits = false;
            }

            return waits;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }
}
