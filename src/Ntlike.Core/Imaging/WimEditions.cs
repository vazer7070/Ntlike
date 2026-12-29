using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Languages.Sources;

namespace Ntlike.Core.Imaging;

/// <summary>Éditions d'un .wim, d'un .esd ou d'une ISO d'installation, lues dans la description que le fichier porte, sans DISM ni montage.</summary>
internal static class WimEditions
{
    private const int HeaderSize = 208, XmlResource = 72, Limit = 16 * 1024 * 1024;

    private static readonly string[] InstallFiles = [@"sources\install.wim", @"sources\install.esd", @"sources\install.swm"];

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

    private static IReadOnlyList<WimImageInfo>? ReadFile(string path)
    {
        try
        {
            if (!Path.GetExtension(path).Equals(".iso", StringComparison.OrdinalIgnoreCase))
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return Read(stream);
            }

            using var disc = DiscImage.Open(path);
            var install = disc.Files.FirstOrDefault(f => InstallFiles.Contains(f.Path.Replace('/', '\\').TrimStart('\\'), StringComparer.OrdinalIgnoreCase)).Path;
            using var content = install is null ? null : disc.OpenRead(install);
            return content is null ? null : Read(content);
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException)
        {
            return null;
        }
    }

    /// <exception cref="IOException">Lecture impossible.</exception>
    private static IReadOnlyList<WimImageInfo>? Read(Stream stream)
    {
        var header = new byte[HeaderSize];
        if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length || !header.AsSpan().StartsWith("MSWIM\0\0\0"u8))
        {
            return null;
        }

        // Ressource XML : taille sur 7 octets, 1 octet d'indicateurs, puis position sur 8 octets.
        var size = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(XmlResource)) & 0x00FF_FFFF_FFFF_FFFF;
        var offset = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(XmlResource + 8));
        if (size is <= 0 or > Limit || offset < HeaderSize || offset > stream.Length - size)
        {
            return null;
        }

        var xml = new byte[size];
        stream.Position = offset;
        stream.ReadExactly(xml);
        var images = XDocument.Parse(Encoding.Unicode.GetString(xml).TrimStart('\uFEFF').TrimEnd('\0')).Root?.Elements("IMAGE") ?? [];
        return [.. images.Select(Describe).Where(i => i.Index > 0).OrderBy(i => i.Index)];
    }

    private static WimImageInfo Describe(XElement image)
    {
        var windows = image.Element("WINDOWS");
        return new WimImageInfo
        {
            Index = int.TryParse(image.Attribute("INDEX")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : 0,
            Name = Text(image, "NAME") ?? string.Empty,
            Description = Text(image, "DESCRIPTION"),
            SizeBytes = long.TryParse(Text(image, "TOTALBYTES"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : 0,
            EditionId = Text(windows, "EDITIONID"),
            InstallationType = Text(windows, "INSTALLATIONTYPE"),
            Languages = [.. windows?.Element("LANGUAGES")?.Elements("LANGUAGE").Select(l => l.Value.Trim()) ?? []],
            DefaultLanguage = Text(windows?.Element("LANGUAGES"), "DEFAULT"),
        };
    }

    private static string? Text(XElement? parent, string name) => parent?.Element(name)?.Value.Trim() is { Length: > 0 } text ? text : null;
}
