namespace Ntlike.Core.Downloads.Updates;

/// <summary>Ligne de résultat du catalogue Microsoft Update.</summary>
public sealed record CatalogUpdate
{
    /// <summary>Identifiant (GUID) de la mise à jour.</summary>
    public required string Id { get; init; }

    /// <summary>Titre complet, en anglais.</summary>
    public required string Title { get; init; }

    /// <summary>Produits (ex. <c>Windows 11</c>, <c>Windows Safe OS Dynamic Update</c>).</summary>
    public string Products { get; init; } = string.Empty;

    /// <summary>Classification (ex. <c>Security Updates</c>, <c>Drivers (Networking)</c>).</summary>
    public string Classification { get; init; } = string.Empty;

    public DateOnly? Date { get; init; }

    /// <summary>Version d'un pilote ; null si elle n'est pas donnée.</summary>
    public string? Version { get; init; }

    /// <summary>Taille en octets, si elle est connue.</summary>
    public long? Size { get; init; }

    /// <summary>Pilote : un .cab à extraire, et non un paquet à intégrer tel quel.</summary>
    public bool IsDriver => Classification.StartsWith("Driver", StringComparison.OrdinalIgnoreCase);

    /// <summary>Carte réseau : le pilote sert aussi aux images de démarrage (PXE).</summary>
    public bool IsNetworkDriver => IsDriver
        && (Classification.Contains("Network", StringComparison.OrdinalIgnoreCase) || DriverWords.Any(w => Title.Contains(w, StringComparison.OrdinalIgnoreCase)));

    private static readonly string[] DriverWords = [" - Net - ", "Ethernet", "Network Adapter"];
}

/// <summary>Fichier d'une mise à jour.</summary>
public sealed record CatalogFile
{
    public required string Name { get; init; }

    public required string Address { get; init; }

    /// <summary>Empreinte SHA-256 en hexadécimal, si elle est publiée.</summary>
    public string? Sha256 { get; init; }

    /// <summary>Empreinte SHA-1 en hexadécimal : publiée, ou lue à la fin du nom du fichier.</summary>
    public string? Sha1 { get; init; }

    public string? Architectures { get; init; }

    public string? Languages { get; init; }

    /// <summary>Empreinte à vérifier.</summary>
    public string? Hash => Sha256 ?? Sha1;
}

/// <summary>Page de résultats.</summary>
public sealed record CatalogSearchPage
{
    public required string Query { get; init; }

    /// <summary>Numéro de la page, à partir de 1.</summary>
    public int Page { get; init; } = 1;

    public IReadOnlyList<CatalogUpdate> Updates { get; init; } = [];

    /// <summary>D'autres résultats suivent.</summary>
    public bool HasMore { get; init; }

    /// <summary>Adresse à ouvrir dans le navigateur.</summary>
    public required string Address { get; init; }

    /// <summary>Date de la lecture chez Microsoft.</summary>
    public DateTimeOffset ReadAt { get; init; }
}

/// <summary>Cause d'un échec du catalogue.</summary>
public enum CatalogErrorKind
{
    /// <summary>Catalogue injoignable.</summary>
    Network,

    /// <summary>Le catalogue répond par une erreur.</summary>
    Server,

    /// <summary>Page dont la forme a changé.</summary>
    NotUnderstood,

    /// <summary>Lecture limitée au cache, où la réponse n'est pas.</summary>
    NotCached,

    /// <summary>Le catalogue répond, mais n'a pas la mise à jour choisie.</summary>
    NotPublished,
}

/// <summary>Échec d'une lecture du catalogue ; le message est une phrase en français, affichable telle quelle.</summary>
public sealed class UpdateCatalogException(CatalogErrorKind kind, string message, string address, Exception? innerException = null)
    : Exception(message, innerException)
{
    public CatalogErrorKind Kind { get; } = kind;

    /// <summary>Page à ouvrir dans le navigateur.</summary>
    public string Address { get; } = address;
}

/// <summary>Origine acceptée pour une lecture.</summary>
public enum CatalogRead
{
    /// <summary>Cache récent, sinon catalogue.</summary>
    Normal,

    /// <summary>Catalogue, même si le cache est récent.</summary>
    Refresh,

    /// <summary>Cache seulement, quel que soit son âge : aucun accès au réseau.</summary>
    CacheOnly,
}

/// <summary>Catalogue Microsoft Update.</summary>
public interface IUpdateCatalog
{
    /// <summary>Cherche un texte, un numéro KB ou un identifiant matériel.</summary>
    /// <param name="query">Mots cherchés ; un « - » en tête exclut le premier.</param>
    /// <param name="page">Page, à partir de 1.</param>
    /// <param name="read">Origine acceptée.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="UpdateCatalogException">Catalogue injoignable, en erreur ou non compris.</exception>
    Task<CatalogSearchPage> SearchAsync(string query, int page = 1, CatalogRead read = CatalogRead.Normal, CancellationToken cancellationToken = default);

    /// <summary>Fichiers d'une mise à jour ; pour une mise à jour cumulative récente, ses points de contrôle aussi.</summary>
    /// <exception cref="UpdateCatalogException">Catalogue injoignable, en erreur ou non compris.</exception>
    Task<IReadOnlyList<CatalogFile>> GetFilesAsync(string updateId, CatalogRead read = CatalogRead.Normal, CancellationToken cancellationToken = default);

    /// <summary>Page de recherche à ouvrir dans le navigateur.</summary>
    string SearchAddress(string query);
}
