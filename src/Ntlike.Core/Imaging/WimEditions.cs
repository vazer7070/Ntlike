using System.Collections.Concurrent;
using Ntlike.Core.Conversion;
using Ntlike.WimFormat;

namespace Ntlike.Core.Imaging;

/// <summary>Éditions d'un .wim, d'un .esd ou d'une ISO d'installation, lues sans DISM ni montage et gardées tant que le fichier ne change pas.</summary>
internal static class WimEditions
{
    private static readonly ConcurrentDictionary<(string Path, long Size, DateTime Written), IReadOnlyList<WimImageInfo>?> Known = new();

    /// <summary>Éditions du fichier ; null s'il est absent, illisible ou d'une autre nature.</summary>
    public static IReadOnlyList<WimImageInfo>? Read(string path)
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

            return Known.GetOrAdd((file.FullName, file.Length, file.LastWriteTimeUtc), key => ReadFile(key.Path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Identifiant écrit dans l'en-tête ; null si le fichier n'est pas une image lisible.</summary>
    public static Guid? ReadId(Func<Stream> open)
    {
        try
        {
            using var stream = open();
            return WimContainer.Read(stream).Id;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <exception cref="ConversionSourceException">Lecture impossible pour l'instant : le résultat n'est pas gardé.</exception>
    private static IReadOnlyList<WimImageInfo>? ReadFile(string path)
    {
        try
        {
            // L'édition d'un disque virtuel n'est écrite que dans son Windows.
            return ConversionSourceReader.Read(path) is { Kind: not ConversionSourceKind.VirtualDisk } source ? [.. source.Images.Select(i => i.AsShown()).Where(i => i.Index > 0).OrderBy(i => i.Index)] : null;
        }
        catch (ConversionSourceException ex) when (ex.InnerException is null or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }
}
