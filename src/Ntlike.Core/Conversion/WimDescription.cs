using System.Globalization;
using System.Xml;
using Ntlike.Core.Dism.Parsing;
using Ntlike.Core.Imaging;
using Ntlike.WimFormat;

namespace Ntlike.Core.Conversion;

/// <summary>Éditions décrites par le XML d'un fichier WIM.</summary>
internal static class WimDescription
{
    /// <exception cref="InvalidDataException">Description illisible.</exception>
    public static IReadOnlyList<ConversionImage> Parse(string xml)
    {
        try
        {
            return WimContainer.Images(xml).Select(Read).ToList();
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException("Description de l'image illisible.", ex);
        }
    }

    private static ConversionImage Read(XmlElement image)
    {
        var info = new WimImageInfo
        {
            Index = WimContainer.Index(image),
            Name = Text("NAME") ?? string.Empty,
            Description = Text("DESCRIPTION"),
            SizeBytes = Number("TOTALBYTES") ?? 0,
            DirectoryCount = (int?)Number("DIRCOUNT"),
            FileCount = (int?)Number("FILECOUNT"),
            Architecture = Number("WINDOWS/ARCH") switch { 0 => ImageArchitecture.X86, 9 => ImageArchitecture.Amd64, 12 => ImageArchitecture.Arm64, _ => ImageArchitecture.Unknown },
            EditionId = Text("WINDOWS/EDITIONID"),
            InstallationType = Text("WINDOWS/INSTALLATIONTYPE"),
            ProductType = Text("WINDOWS/PRODUCTTYPE"),
            ProductSuite = Text("WINDOWS/PRODUCTSUITE"),
            SystemRoot = Text("WINDOWS/SYSTEMROOT"),
            Hal = Text("WINDOWS/HAL"),
            DefaultLanguage = Text("WINDOWS/LANGUAGES/DEFAULT"),
            Build = (int?)Number("WINDOWS/VERSION/BUILD"),
            ServicePackBuild = (int?)Number("WINDOWS/VERSION/SPBUILD"),
            ServicePackLevel = (int?)Number("WINDOWS/VERSION/SPLEVEL"),
            Created = Time("CREATIONTIME"),
            Modified = Time("LASTMODIFICATIONTIME"),
            HasDetails = true,
        };
        if (Number("WINDOWS/VERSION/MAJOR") is { } major && Number("WINDOWS/VERSION/MINOR") is { } minor && info.Build is { } build)
        {
            info.Version = string.Create(CultureInfo.InvariantCulture, $"{major}.{minor}.{build}");
        }

        info.Languages = image["WINDOWS"]?["LANGUAGES"]?.ChildNodes.OfType<XmlElement>().Where(e => e.Name == "LANGUAGE").Select(e => e.InnerText.Trim()).Where(t => t.Length > 0).ToList() ?? [];
        return new ConversionImage(info) { DisplayName = Text("DISPLAYNAME"), DisplayDescription = Text("DISPLAYDESCRIPTION"), Flags = Text("FLAGS") };

        string? Text(string path) => WimContainer.Value(image, path)?.Trim() is { Length: > 0 } value ? value : null;

        long? Number(string path) => long.TryParse(Text(path), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

        DateTime? Time(string path)
        {
            if (Text(path + "/HIGHPART") is not { } high || Text(path + "/LOWPART") is not { } low
                || !uint.TryParse(high.Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h)
                || !uint.TryParse(low.Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var l))
            {
                return null;
            }

            var ticks = ((long)h << 32) | l;
            return ticks > 0 && ticks < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(ticks) : null;
        }
    }
}
