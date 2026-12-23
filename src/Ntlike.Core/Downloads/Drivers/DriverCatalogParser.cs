using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Ntlike.Core.Downloads.Drivers;

/// <summary>
/// Lecture des catalogues de Dell, HP et Lenovo. Un pack sans adresse, sans modèle ou sans système est ignoré ; un champ absent est null.
/// </summary>
internal static class DriverCatalogParser
{
    /// <exception cref="DownloadException">Fichier illisible, ou sans aucun pack reconnu.</exception>
    public static IReadOnlyList<DriverPack> Parse(DriverPackSource source, byte[] xml)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(xml);
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MediaCatalogParser.MaxXmlSize };
            using var reader = XmlReader.Create(new MemoryStream(xml), settings);
            var root = XDocument.Load(reader).Root!;
            var packs = Merge(source.Format switch
            {
                "dell" => Dell(source, root),
                "hp" => Hp(source, root),
                _ => Lenovo(source, root),
            });
            return packs.Count > 0 ? packs : throw Unreadable(source, null);
        }
        catch (XmlException ex)
        {
            throw Unreadable(source, ex);
        }
    }

    internal static DownloadException Unreadable(DriverPackSource source, Exception? inner) =>
        new(DownloadErrorKind.InvalidCatalog, $"Catalogue {source.Name} illisible.", inner);

    private static IEnumerable<DriverPack> Dell(DriverPackSource source, XElement root)
    {
        var location = Attribute(root, "baseLocation") ?? "downloads.dell.com";
        foreach (var package in Elements(root, "DriverPackage"))
        {
            if (AddressOf(source, location, Attribute(package, "path")) is not { } address)
            {
                continue;
            }

            var hashes = Elements(package, "Hash").Select(h => h.Value)
                .Concat(package.Attributes().Where(a => a.Name.LocalName.StartsWith("hash", StringComparison.OrdinalIgnoreCase)).Select(a => a.Value))
                .ToList();
            var isPE = Attribute(package, "type")?.Contains("pe", StringComparison.OrdinalIgnoreCase) == true;
            var systems = Elements(package, "OperatingSystem")
                .Select(o => DriverPackOs.Parse(Attribute(o, "osCode") is { } code ? code + " " + Attribute(o, "osArch") : null) ?? DriverPackOs.Parse(o.Value + " " + Attribute(o, "osArch")))
                .OfType<DriverPackOs>()
                .Select(o => o with { IsWinPE = isPE || o.IsWinPE, Architecture = isPE ? Imaging.ImageArchitecture.Amd64 : o.Architecture })
                .Distinct()
                .ToList();
            var models = Elements(package, "Model").Select(m => (Name: DellModel(m), Id: Attribute(m, "systemID"))).Where(m => m.Name is not null).ToList();
            if (models.Count == 0 && isPE)
            {
                models.Add((string.Empty, null));
            }

            foreach (var os in systems)
            {
                foreach (var model in models)
                {
                    yield return new DriverPack
                    {
                        Manufacturer = source.Name,
                        Model = model.Name!,
                        Identifiers = Identifiers(model.Id),
                        Os = os,
                        Version = Attribute(package, "dellVersion") ?? Attribute(package, "vendorVersion"),
                        Date = Date(Attribute(package, "dateTime")),
                        Size = Size(Attribute(package, "size")),
                        Address = address,
                        Sha256 = Hash(hashes, 64),
                        Sha1 = Hash(hashes, 40),
                        Md5 = Hash(hashes, 32),
                    };
                }
            }
        }
    }

    /// <summary>Nom du modèle ; la gamme (<c>Latitude</c>) est ajoutée quand le nom n'est qu'un numéro.</summary>
    private static string? DellModel(XElement model)
    {
        var name = Attribute(model, "name") ?? Text(model, "Display");
        if (name is null || !char.IsAsciiDigit(name[0]))
        {
            return name;
        }

        return model.Parent is { } brand && Text(brand, "Display") is { } range ? range + " " + name : name;
    }

    private static IEnumerable<DriverPack> Hp(DriverPackSource source, XElement root)
    {
        var files = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Elements(root, "SoftPaq"))
        {
            if ((Text(file, "Id") ?? Text(file, "SoftPaqId")) is { } id)
            {
                files[id] = file;
            }
        }

        var systems = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var system in Elements(root, "OS"))
        {
            if (Text(system, "Id") is { } id)
            {
                systems[id] = Text(system, "Name");
            }
        }

        foreach (var product in Elements(root, "ProductOSDriverPack"))
        {
            if (Text(product, "SoftPaqId") is not { } id || !files.TryGetValue(id, out var file)
                || Text(product, "SystemName") is not { } model
                || AddressOf(source, null, Text(file, "Url")) is not { } address
                || DriverPackOs.Parse(Text(product, "OSName") ?? (Text(product, "OSId") is { } key ? systems.GetValueOrDefault(key) : null)) is not { } os)
            {
                continue;
            }

            yield return new DriverPack
            {
                Manufacturer = source.Name,
                Model = model,
                Identifiers = Identifiers(Text(product, "SystemId")),
                Os = os,
                Version = Text(file, "Version"),
                Date = Date(Text(file, "DateReleased")),
                Size = Size(Text(file, "Size")),
                Address = address,
                Sha256 = Hash([Text(file, "SHA256")], 64),
                Md5 = Hash([Text(file, "MD5")], 32),
            };
        }
    }

    private static IEnumerable<DriverPack> Lenovo(DriverPackSource source, XElement root)
    {
        foreach (var model in Elements(root, "Model"))
        {
            if (Attribute(model, "name") is not { } name)
            {
                continue;
            }

            var types = Elements(model, "Type").SelectMany(t => Identifiers(t.Value)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var file in Elements(model, "SCCM"))
            {
                if (AddressOf(source, null, file.Value) is not { } address || DriverPackOs.Parse(Attribute(file, "os"), Attribute(file, "version")) is not { } os)
                {
                    continue;
                }

                var hashes = new[] { Attribute(file, "crc"), Attribute(file, "md5"), Attribute(file, "sha256") };
                yield return new DriverPack
                {
                    Manufacturer = source.Name,
                    Model = name,
                    Identifiers = types,
                    Os = os,
                    Date = Date(Attribute(file, "date")),
                    Address = address,
                    Sha256 = Hash(hashes, 64),
                    Sha1 = Hash(hashes, 40),
                    Md5 = Hash(hashes, 32),
                };
            }
        }
    }

    /// <summary>Un pack par modèle et système : le plus récent, avec les identifiants de toutes ses entrées.</summary>
    private static List<DriverPack> Merge(IEnumerable<DriverPack> packs) => packs
        .GroupBy(p => (p.Model.ToUpperInvariant(), p.Os))
        .Select(g => g.MaxBy(p => p.Date)! with { Identifiers = g.SelectMany(p => p.Identifiers).Distinct(StringComparer.OrdinalIgnoreCase).ToList() })
        .ToList();

    private static string? AddressOf(DriverPackSource source, string? location, string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = location is null ? text : location.TrimEnd('/') + "/" + text.TrimStart('/');
        }

        // Les catalogues écrivent parfois l'hôte seul, http ou ftp : ces serveurs répondent tous en https.
        var scheme = text.IndexOf("://", StringComparison.Ordinal);
        return Uri.TryCreate("https://" + (scheme < 0 ? text : text[(scheme + 3)..]), UriKind.Absolute, out var uri) && source.Owns(uri) ? uri.AbsoluteUri : null;
    }

    private static IEnumerable<XElement> Elements(XElement root, string name) =>
        root.Descendants().Where(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static string? Text(XElement parent, string name) =>
        Clean(parent.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value);

    private static string? Attribute(XElement element, string name) =>
        Clean(element.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static List<string> Identifiers(string? value) => (value ?? string.Empty)
        .Split([',', ';', ' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)
        .Select(i => i.ToUpperInvariant())
        .Distinct(StringComparer.Ordinal)
        .ToList();

    private static string? Hash(IEnumerable<string?> values, int length) =>
        values.Select(v => v?.Trim().ToLowerInvariant()).FirstOrDefault(v => v?.Length == length && v.All(char.IsAsciiHexDigit));

    private static long? Size(string? value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size > 0 ? size : null;

    private static DateOnly? Date(string? value)
    {
        if (value is null)
        {
            return null;
        }

        string[] formats = ["yyyyMM", "yyyyMMdd", "yyyy-MM", "yyyy-MM-dd"];
        return DateOnly.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date
            : DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? DateOnly.FromDateTime(time)
            : null;
    }
}
