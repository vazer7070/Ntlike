using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Ntlike.Core.Imaging;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Downloads;

/// <summary>Lecture de <c>products.xml</c>, le catalogue de l'outil de création de support.</summary>
public static partial class MediaCatalogParser
{
    /// <summary>Taille maximale d'un catalogue décompressé (les catalogues réels font 1 à 3 Mo).</summary>
    public const long MaxXmlSize = 64L * 1024 * 1024;

    private static readonly (string Edition, string Label)[] EditionLabels =
    [
        ("Core", "Famille"),
        ("CoreSingleLanguage", "Famille unilingue"),
        ("CoreCountrySpecific", "Famille Chine"),
        ("Professional", "Professionnel"),
        ("ProfessionalEducation", "Professionnel Éducation"),
        ("ProfessionalWorkstation", "Professionnel pour stations de travail"),
        ("ProfessionalCountrySpecific", "Professionnel Chine"),
        ("Education", "Éducation"),
        ("Enterprise", "Entreprise"),
        ("EnterpriseS", "Entreprise LTSC"),
        ("IoTEnterpriseS", "IoT Entreprise LTSC"),
        ("IoTEnterprise", "IoT Entreprise"),
    ];

    /// <summary>Lit un catalogue.</summary>
    /// <param name="stream">Contenu XML.</param>
    /// <param name="catalogId">Catalogue d'origine.</param>
    /// <returns>Une image par fichier, la plus récente d'abord.</returns>
    /// <exception cref="DownloadException">Contenu illisible ou sans fichier.</exception>
    public static IReadOnlyList<DownloadableImage> Parse(Stream stream, string? catalogId = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        List<Dictionary<string, string>> files;
        try
        {
            files = ReadFiles(stream);
        }
        catch (XmlException ex)
        {
            throw new DownloadException(DownloadErrorKind.InvalidCatalog, "Catalogue Microsoft illisible.", ex);
        }

        if (files.Count == 0)
        {
            throw new DownloadException(DownloadErrorKind.InvalidCatalog, "Le catalogue Microsoft ne contient aucun fichier.");
        }

        var images = files
            .Where(f => Value(f, "filepath") is not null)
            .GroupBy(f => Value(f, "filepath")!, StringComparer.OrdinalIgnoreCase)
            .Select(g => ToImage(g.Key, g.ToList(), catalogId))
            .OfType<DownloadableImage>();
        return Distinct(images);
    }

    /// <summary>Retire les doublons (même empreinte ou même adresse) et classe de la révision la plus récente à la plus ancienne.</summary>
    internal static IReadOnlyList<DownloadableImage> Distinct(IEnumerable<DownloadableImage> images) =>
        images
            .DistinctBy(i => (i.Sha256 ?? i.Sha1 ?? i.Address ?? i.Id).ToUpperInvariant())
            .DistinctBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(i => BuildKey(i.Build))
            .ToList();

    /// <summary>Clé de tri d'un build (<c>26100.32230</c> après <c>26100.1742</c>).</summary>
    internal static (int Build, int Revision) BuildKey(string? build)
    {
        var parts = (build ?? string.Empty).Split('.');
        return (Number(parts[0]), parts.Length > 1 ? Number(parts[1]) : 0);

        static int Number(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    private static List<Dictionary<string, string>> ReadFiles(Stream stream)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = MaxXmlSize,
        };
        var files = new List<Dictionary<string, string>>();
        using var reader = XmlReader.Create(stream, settings);
        Dictionary<string, string>? current = null;
        string? field = null;
        var fileDepth = 0;
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element when current is null:
                    if (reader.LocalName.Equals("File", StringComparison.OrdinalIgnoreCase) && !reader.IsEmptyElement)
                    {
                        current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        fileDepth = reader.Depth;
                    }

                    break;
                case XmlNodeType.Element:
                    field = reader.IsEmptyElement ? null : reader.LocalName;
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA when current is not null && field is not null:
                    current[field] = current.TryGetValue(field, out var text) ? text + reader.Value : reader.Value;
                    break;
                case XmlNodeType.EndElement when current is not null:
                    field = null;
                    if (reader.Depth == fileDepth)
                    {
                        files.Add(current);
                        current = null;
                    }

                    break;
            }
        }

        return files;
    }

    private static DownloadableImage? ToImage(string address, List<Dictionary<string, string>> entries, string? catalogId)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return null;
        }

        var first = entries[0];
        var fileName = Value(first, "filename") ?? Uri.UnescapeDataString(uri.Segments[^1]);
        var name = FileNamePattern().Match(fileName);
        var editions = entries.Select(e => Value(e, "edition")).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var isServer = fileName.Contains("SERVER", StringComparison.OrdinalIgnoreCase);
        int? build = name.Success ? int.Parse(name.Groups["build"].Value, CultureInfo.InvariantCulture) : null;
        var release = WindowsReleases.Find(build, isServer);
        var language = Value(first, "languagecode") ?? LanguageIn(fileName);
        var architecture = ImageArchitectures.Parse(Value(first, "architecture"))
            ?? ArchitectureIn(fileName);
        if (language is null || architecture is null)
        {
            return null;
        }

        var family = release?.Family ?? (isServer ? WindowsFamily.Server : build >= 22000 ? WindowsFamily.Windows11 : WindowsFamily.Windows10);
        var (editionFamily, label) = Classify(fileName, editions);
        var version = release?.Label ?? (build is null ? "?" : build.Value.ToString(CultureInfo.InvariantCulture));
        var image = new DownloadableImage
        {
            Id = string.Empty,
            Family = family,
            Version = version,
            Build = name.Success ? name.Groups["build"].Value + "." + name.Groups["revision"].Value : null,
            Language = NormalizeLanguage(language),
            Architecture = architecture.Value,
            EditionFamily = editionFamily,
            Editions = editions,
            EditionLabel = label,
            Format = fileName.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) ? DownloadFormat.Iso : DownloadFormat.Esd,
            FileName = fileName,
            Address = address,
            Size = long.TryParse(Value(first, "size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size > 0 ? size : null,
            Sha1 = Hash(first, "sha1", 40),
            Sha256 = Hash(first, "sha256", 64),
            IsEncrypted = entries.Exists(e => Value(e, "key") is not null),
            CatalogId = catalogId,
        };
        var id = image.BaseName.ToLowerInvariant().Replace('_', '-');
        return image with { Id = editionFamily is DownloadEditionFamily.Consumer or DownloadEditionFamily.Business or DownloadEditionFamily.China ? id : id + "-" + ShortHash(fileName) };
    }

    private static (DownloadEditionFamily Family, string Label) Classify(string fileName, List<string> editions)
    {
        if (fileName.Contains("CLIENTCONSUMER", StringComparison.OrdinalIgnoreCase))
        {
            return (DownloadEditionFamily.Consumer, "Famille, Professionnel, Éducation");
        }

        if (fileName.Contains("CLIENTBUSINESS", StringComparison.OrdinalIgnoreCase))
        {
            return (DownloadEditionFamily.Business, "Entreprise, Professionnel, Éducation");
        }

        if (fileName.Contains("CLIENTCHINA", StringComparison.OrdinalIgnoreCase))
        {
            return (DownloadEditionFamily.China, "Famille Chine");
        }

        var label = Describe(editions);
        if (fileName.Contains("SERVER", StringComparison.OrdinalIgnoreCase))
        {
            return (DownloadEditionFamily.Server, label);
        }

        if (editions.Exists(e => e.StartsWith("EnterpriseS", StringComparison.OrdinalIgnoreCase)))
        {
            return (DownloadEditionFamily.Ltsc, label);
        }

        return (DownloadEditionFamily.Other, label);
    }

    /// <summary>Éditions en français ; une édition N n'est citée que si l'édition normale est absente.</summary>
    internal static string Describe(IReadOnlyList<string> editions)
    {
        var labels = new List<string>();
        foreach (var (edition, label) in EditionLabels)
        {
            if (editions.Contains(edition, StringComparer.OrdinalIgnoreCase))
            {
                labels.Add(label);
            }
            else if (editions.Contains(edition + "N", StringComparer.OrdinalIgnoreCase))
            {
                labels.Add(label + " N");
            }
        }

        return labels.Count > 0 ? string.Join(", ", labels) : editions.Count > 0 ? string.Join(", ", editions.Take(3)) : "Édition inconnue";
    }

    /// <summary>Langue contenue dans un nom de fichier Microsoft (<c>…_x64FRE_fr-fr.esd</c>) ; null si absente.</summary>
    internal static string? LanguageIn(string fileName)
    {
        var matches = LanguagePattern().Matches(fileName);
        return matches.Count == 0 ? null : matches[^1].Groups["tag"].Value.ToLowerInvariant() switch
        {
            // Codes de pays employés à la place de la langue par le Centre d'évaluation.
            "jp-jp" => "ja-JP",
            "cn-tw" => "zh-TW",
            var tag => NormalizeLanguage(tag),
        };
    }

    internal static ImageArchitecture? ArchitectureIn(string fileName) =>
        fileName.Contains("ARM64", StringComparison.OrdinalIgnoreCase) || fileName.Contains("A64FRE", StringComparison.OrdinalIgnoreCase) ? ImageArchitecture.Arm64
        : fileName.Contains("x64", StringComparison.OrdinalIgnoreCase) ? ImageArchitecture.Amd64
        : fileName.Contains("x86", StringComparison.OrdinalIgnoreCase) ? ImageArchitecture.X86
        : null;

    /// <summary>Écriture habituelle d'une langue (<c>fr-fr</c> → <c>fr-FR</c>).</summary>
    internal static string NormalizeLanguage(string tag)
    {
        if (LocaleCatalog.Find(tag) is { } locale)
        {
            return locale.Tag;
        }

        var parts = tag.Trim().ToLowerInvariant().Split('-');
        for (var i = 1; i < parts.Length; i++)
        {
            parts[i] = parts[i].Length == 4 ? char.ToUpperInvariant(parts[i][0]) + parts[i][1..] : parts[i].ToUpperInvariant();
        }

        return string.Join('-', parts);
    }

    private static string? Value(Dictionary<string, string> file, string field) =>
        file.TryGetValue(field, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    private static string? Hash(Dictionary<string, string> file, string field, int length) =>
        Value(file, field) is { } hash && hash.Length == length && hash.All(char.IsAsciiHexDigit) ? hash.ToLowerInvariant() : null;

    private static string ShortHash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToUpperInvariant())))[..6];

    [GeneratedRegex(@"^(?<build>\d{4,6})\.(?<revision>\d{1,6})\.", RegexOptions.CultureInvariant)]
    private static partial Regex FileNamePattern();

    [GeneratedRegex(@"(?<=[_-])(?<tag>[a-z]{2,3}(?:-[a-z]{4})?-[a-z]{2})(?=[._]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LanguagePattern();
}
