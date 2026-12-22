using Ntlike.Core.Catalog;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Downloads;

/// <summary>Sources de téléchargement livrées avec NTLike (<c>downloads.json</c>).</summary>
public sealed class DownloadSources
{
    public const string FileName = "downloads.json";

    private static readonly Lazy<DownloadSources> Instance = new(() => EmbeddedCatalog.Load<DownloadSources>(FileName));

    /// <summary>Sources livrées.</summary>
    public static DownloadSources Default => Instance.Value;

    /// <summary>Catalogues de l'outil de création de support.</summary>
    public List<MediaCatalogSource> Catalogs { get; set; } = [];

    /// <summary>Images ISO à adresse connue et évaluations.</summary>
    public List<IsoImageSource> IsoImages { get; set; } = [];

    /// <summary>Pages publiques de Microsoft.</summary>
    public List<DownloadPageSource> Pages { get; set; } = [];

    /// <summary>Page publique d'une famille.</summary>
    public string? PageOf(WindowsFamily family) => Pages.Find(p => p.Family == family)?.Address;

    /// <summary>Images ISO d'une famille.</summary>
    public IReadOnlyList<DownloadableImage> IsoImagesOf(WindowsFamily family) =>
        IsoImages.Where(i => i.Family == family).SelectMany(i => i.ToImages()).ToList();
}

/// <summary>Catalogue de l'outil de création de support.</summary>
public sealed class MediaCatalogSource
{
    public string Id { get; set; } = string.Empty;

    public WindowsFamily Family { get; set; }

    /// <summary>Version couverte ; null pour un catalogue courant, dont le contenu change.</summary>
    public string? Version { get; set; }

    /// <summary>Adresse du CAB ou du XML.</summary>
    public string? Address { get; set; }

    /// <summary>Page officielle où se trouve le catalogue quand son adresse n'est pas connue.</summary>
    public string? Page { get; set; }
}

/// <summary>Image ISO connue.</summary>
public sealed class IsoImageSource
{
    public string Id { get; set; } = string.Empty;

    public WindowsFamily Family { get; set; }

    public string Version { get; set; } = string.Empty;

    public string? Build { get; set; }

    public string Architecture { get; set; } = "x64";

    public string Edition { get; set; } = string.Empty;

    public DownloadEditionFamily EditionFamily { get; set; }

    public int? EvaluationDays { get; set; }

    /// <summary>Page officielle.</summary>
    public string? Page { get; set; }

    /// <summary>Langues proposées par la page.</summary>
    public List<string> Languages { get; set; } = [];

    /// <summary>Fichiers à adresse connue.</summary>
    public List<IsoFileSource> Images { get; set; } = [];

    /// <summary>Une image par langue ; sans adresse connue, elle renvoie à la page officielle.</summary>
    public IEnumerable<DownloadableImage> ToImages()
    {
        foreach (var language in Images.Select(i => i.Language).Concat(Languages).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var file = Images.Find(i => string.Equals(i.Language, language, StringComparison.OrdinalIgnoreCase));
            yield return new DownloadableImage
            {
                Id = $"{Id}-{language.ToLowerInvariant()}",
                Family = Family,
                Version = Version,
                Build = Build,
                Language = language,
                Architecture = ImageArchitectures.Parse(Architecture) ?? ImageArchitecture.Unknown,
                EditionFamily = EditionFamily,
                EditionLabel = Edition,
                EvaluationDays = EvaluationDays,
                Format = DownloadFormat.Iso,
                Address = file?.Address,
                PageAddress = Page,
                Size = file?.Size,
                Sha256 = file?.Sha256,
            };
        }
    }
}

/// <summary>Fichier ISO à adresse connue.</summary>
public sealed class IsoFileSource
{
    public string Language { get; set; } = string.Empty;

    public string Address { get; set; } = string.Empty;

    public long? Size { get; set; }

    public string? Sha256 { get; set; }
}

/// <summary>Page publique de téléchargement.</summary>
public sealed class DownloadPageSource
{
    public WindowsFamily Family { get; set; }

    public string Address { get; set; } = string.Empty;
}
