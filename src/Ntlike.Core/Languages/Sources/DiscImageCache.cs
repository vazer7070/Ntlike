using System.Collections.Concurrent;

namespace Ntlike.Core.Languages.Sources;

/// <summary>Listes de fichiers d'ISO déjà lues : un plan est refait à chaque réglage changé.</summary>
internal static class DiscImageCache
{
    private const int Limit = 32;

    private static readonly ConcurrentDictionary<(string Path, long Size, DateTime Written), IReadOnlyList<DiscFile>?> Known = new();

    /// <summary>Fichiers d'un ISO ; null s'il est absent ou illisible.</summary>
    public static IReadOnlyList<DiscFile>? List(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                return null;
            }

            if (Known.Count > Limit)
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

    private static IReadOnlyList<DiscFile>? Read(string path)
    {
        try
        {
            using var image = DiscImage.Open(path);
            return image.Files;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }
}
