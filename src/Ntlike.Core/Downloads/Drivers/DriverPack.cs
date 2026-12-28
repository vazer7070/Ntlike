using System.Text.Json.Serialization;
using Ntlike.Core.Catalog;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Downloads.Drivers;

/// <summary>Pack de pilotes d'un modèle pour un système.</summary>
public sealed record DriverPack
{
    /// <summary>Constructeur (<c>Dell</c>, <c>HP</c>, <c>Lenovo</c>, ou texte libre).</summary>
    public required string Manufacturer { get; init; }

    /// <summary>Modèle ; vide si le pack vaut pour tous ceux du constructeur (Windows PE).</summary>
    public required string Model { get; init; }

    /// <summary>Ce que le firmware annonce : SKU du système (Dell), produit de la carte mère (HP), type de machine (Lenovo).</summary>
    public IReadOnlyList<string> Identifiers { get; init; } = [];

    /// <summary>Système ; null pour une adresse libre dont le système n'est pas indiqué.</summary>
    public DriverPackOs? Os { get; init; }

    /// <summary>Version donnée par le constructeur (<c>A05</c>).</summary>
    public string? Version { get; init; }

    public DateOnly? Date { get; init; }

    public long? Size { get; init; }

    public required string Address { get; init; }

    public string? Sha256 { get; init; }

    public string? Sha1 { get; init; }

    public string? Md5 { get; init; }

    /// <summary>Une empreinte est publiée.</summary>
    [JsonIgnore]
    public bool HasHash => Sha256 is not null || Sha1 is not null || Md5 is not null;

    /// <summary>« Dell Latitude 5450 ».</summary>
    [JsonIgnore]
    public string Name => NameOf(Manufacturer, Model);

    /// <summary>« Dell Latitude 5450, Windows 11 24H2 ».</summary>
    [JsonIgnore]
    public string FullName => Os is null ? Name : Name + ", " + Os.Text;

    /// <summary>Extension de l'archive, en minuscules (<c>.exe</c>).</summary>
    [JsonIgnore]
    public string Extension => ExtensionOf(Address);

    /// <summary>Deux entrées désignent la même archive.</summary>
    public bool IsSameArchive(DriverPack other)
    {
        ArgumentNullException.ThrowIfNull(other);
        // Une extraction sans empreinte ne peut pas confirmer une révision identifiée dans le catalogue.
        if (!string.Equals(Sha256 ?? Sha1 ?? Md5, other.Sha256 ?? other.Sha1 ?? other.Md5, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Sans empreinte, une adresse stable peut servir plusieurs versions successives.
        if (!HasHash && (Size != other.Size || Date != other.Date || !string.Equals(Version, other.Version, StringComparison.Ordinal)))
        {
            return false;
        }

        return HasAddressOf(other);
    }

    /// <summary>Une extraction répond à cette demande : même archive, ou même adresse si la demande n'en dit pas plus.</summary>
    internal bool Accepts(DriverPack stored) =>
        IsSameArchive(stored) || (!HasHash && Size is null && Date is null && Version is null && HasAddressOf(stored));

    /// <summary>« Dell Latitude 5450 », sans répéter le constructeur quand le modèle commence par lui.</summary>
    public static string NameOf(string? manufacturer, string model)
    {
        var maker = manufacturer?.Trim() ?? string.Empty;
        return model.StartsWith(maker + " ", StringComparison.OrdinalIgnoreCase) ? model : (maker + " " + model).Trim();
    }

    internal static string ExtensionOf(string address)
    {
        var path = DownloadHttp.ParseAddress(address) is { } uri ? uri.AbsolutePath : address;
        return WinPath.GetExtension(path.Replace('/', '\\')).ToLowerInvariant();
    }

    // Le nom d'hôte est insensible à la casse, le chemin et les paramètres HTTP peuvent la distinguer.
    private bool HasAddressOf(DriverPack other) => Address.Equals(other.Address, StringComparison.Ordinal)
        || (DownloadHttp.ParseAddress(Address) is { } uri && uri.Equals(DownloadHttp.ParseAddress(other.Address)));
}

/// <summary>Constructeur qui publie un catalogue (<c>driver-catalogs.json</c>).</summary>
public sealed class DriverPackSource
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Format du catalogue : <c>dell</c>, <c>hp</c> ou <c>lenovo</c>.</summary>
    public string Format { get; set; } = string.Empty;

    public string Address { get; set; } = string.Empty;

    /// <summary>Domaines d'où viennent les packs ; une autre adresse est écartée.</summary>
    public List<string> Hosts { get; set; } = [];

    /// <summary>Autres noms donnés par le firmware ou le preset.</summary>
    public List<string> Aliases { get; set; } = [];

    /// <summary>Motifs sur l'organisation du certificat qui signe les programmes.</summary>
    public List<string> Publishers { get; set; } = [];

    /// <summary>Paramètres d'extraction d'un programme ; <c>{folder}</c> est le dossier.</summary>
    public string ExtractArguments { get; set; } = string.Empty;

    /// <summary>Codes de sortie d'une extraction réussie.</summary>
    public List<int> ExitCodes { get; set; } = [0];

    /// <summary>Le nom est celui du constructeur ou un de ses autres noms.</summary>
    public bool IsNamed(string? name) =>
        !string.IsNullOrWhiteSpace(name) && Aliases.Prepend(Name).Any(n => n.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>L'adresse est en https chez le constructeur.</summary>
    internal bool Owns(Uri address) => address.Scheme == Uri.UriSchemeHttps
        && Hosts.Any(h => address.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || address.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Constructeurs connus.</summary>
public sealed class DriverPackSources
{
    public const string FileName = "driver-catalogs.json";

    private static readonly Lazy<DriverPackSources> Instance = new(() => EmbeddedCatalog.Load<DriverPackSources>(FileName));

    /// <summary>Sources livrées avec NTLike.</summary>
    public static DriverPackSources Default => Instance.Value;

    public List<DriverPackSource> Sources { get; set; } = [];

    /// <summary>Constructeur d'un nom ; null s'il n'a pas de catalogue.</summary>
    public DriverPackSource? Find(string? manufacturer) => Sources.Find(s => s.IsNamed(manufacturer));
}

/// <summary>Usage du réseau pour lire les catalogues.</summary>
public enum DriverPackRead
{
    /// <summary>Copie gardée, quel que soit son âge.</summary>
    CacheOnly,

    /// <summary>Copie gardée si elle a moins d'un jour, sinon nouvelle lecture.</summary>
    Normal,

    /// <summary>Nouvelle lecture.</summary>
    Refresh,
}

/// <summary>État d'un catalogue.</summary>
/// <param name="Manufacturer">Constructeur.</param>
/// <param name="ReadAt">Date de la copie utilisée ; null si aucune n'existe.</param>
/// <param name="Error">Raison d'un échec, en une phrase ; la dernière copie sert si elle existe.</param>
public sealed record DriverPackSourceState(string Manufacturer, DateTimeOffset? ReadAt, string? Error);

/// <summary>Packs de tous les constructeurs.</summary>
/// <param name="Packs">Le plus récent de chaque modèle et système.</param>
/// <param name="Sources">État de chaque catalogue.</param>
public sealed record DriverPackCatalog(IReadOnlyList<DriverPack> Packs, IReadOnlyList<DriverPackSourceState> Sources);

/// <summary>Catalogues des constructeurs (remplaçables dans les tests).</summary>
public interface IDriverPackCatalog
{
    /// <summary>Lit les catalogues ; un échec est dans <see cref="DriverPackCatalog.Sources"/> et n'empêche pas les autres.</summary>
    Task<DriverPackCatalog> LoadAsync(DriverPackRead read = DriverPackRead.Normal, CancellationToken cancellationToken = default);
}
