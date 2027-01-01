using System.IO.Compression;
using System.Xml;

namespace Ntlike.Core.Components;

/// <summary>Paquet d'application (.msix, .appx et leurs groupes), lu sans Windows : c'est un fichier .zip.</summary>
internal static class AppPackage
{
    private const int MaxManifest = 16 * 1024 * 1024;

    /// <summary>Manifeste d'un paquet, puis d'un groupe de paquets.</summary>
    private static readonly string[] Manifests = ["AppxManifest.xml", "AppxMetadata/AppxBundleManifest.xml"];

    /// <summary>Nom écrit dans le manifeste (<c>Identity</c>), ou null si le fichier n'est pas un paquet lisible.</summary>
    public static string? ReadName(Stream file)
    {
        ArgumentNullException.ThrowIfNull(file);
        try
        {
            using var package = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            var manifest = Manifests.Select(m => package.Entries.FirstOrDefault(e => m.Equals(e.FullName.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))).FirstOrDefault(e => e is not null);
            if (manifest is null or { Length: > MaxManifest })
            {
                return null;
            }

            using var content = manifest.Open();
            using var reader = XmlReader.Create(content, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxManifest });
            while (reader.Read())
            {
                if (reader is { NodeType: XmlNodeType.Element, LocalName: "Identity" })
                {
                    return reader.GetAttribute("Name") is { } name && !string.IsNullOrWhiteSpace(name) ? name.Trim() : null;
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }
}
