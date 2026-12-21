using System.Text.Json.Serialization;
using Ntlike.Core.Catalog;

namespace Ntlike.Core.Unattend;

/// <summary>Fichier de catalogue : description, sources et entrées.</summary>
/// <typeparam name="T">Type des entrées.</typeparam>
public sealed class CatalogFile<T>
    where T : CatalogEntry
{
    /// <summary>Contenu du catalogue (français).</summary>
    public string? Description { get; set; }

    /// <summary>Sources des données (documentation Microsoft, projets tiers et licence).</summary>
    public List<string> Sources { get; set; } = new();

    public List<T> Entries { get; set; } = new();
}

/// <summary>Langue ou format régional Windows (catalogue <c>locales.json</c>).</summary>
public sealed class LocaleEntry : CatalogEntry
{
    /// <summary>Étiquette de langue utilisée dans le fichier de réponses (ex. <c>fr-FR</c>).</summary>
    public string Tag { get; set; } = string.Empty;

    /// <summary>Identifiant de paramètres régionaux (LCID) sur quatre chiffres hexadécimaux (ex. <c>040c</c>).</summary>
    public string Lcid { get; set; } = string.Empty;

    /// <summary>Disposition de clavier par défaut (KLID, ex. <c>0000040c</c>), si connue.</summary>
    public string? KeyboardLayout { get; set; }

    /// <summary>Identifiant géographique Windows (GeoID, ex. 84 pour la France), si connu.</summary>
    public int? GeoId { get; set; }

    /// <summary>Langue d'affichage proposée par les supports Windows (ISO ou module linguistique).</summary>
    public bool IsDisplayLanguage { get; set; }

    /// <summary>
    /// Valeur <c>InputLocale</c> par défaut : <c>LCID:KLID</c> (ex. <c>040c:0000040c</c>), ou l'étiquette de langue quand la
    /// saisie passe par une méthode d'entrée (IME) sans disposition de clavier connue (ex. <c>zh-CN</c>).
    /// </summary>
    [JsonIgnore]
    public string DefaultInputLocale => KeyboardLayout is null ? Tag : $"{Lcid}:{KeyboardLayout}";
}

/// <summary>Fuseau horaire Windows (catalogue <c>timezones.json</c>).</summary>
public sealed class TimeZoneEntry : CatalogEntry
{
    /// <summary>Identifiant Windows écrit dans <c>TimeZone</c> (ex. <c>Romance Standard Time</c>).</summary>
    public string WindowsId { get; set; } = string.Empty;

    /// <summary>Décalage standard par rapport à UTC (ex. <c>+01:00</c>), hors heure d'été.</summary>
    public string UtcOffset { get; set; } = "+00:00";

    /// <summary>Décalage standard en minutes (ex. 60).</summary>
    public int OffsetMinutes { get; set; }
}

/// <summary>Type de clé de produit publiée.</summary>
public enum ProductKeyKind
{
    /// <summary>Clé client KMS (GVLK) publiée par Microsoft : installe l'édition, activation par un serveur KMS.</summary>
    Gvlk,
}

/// <summary>Clé de produit publiée par Microsoft pour une édition (catalogue <c>product-keys.json</c>).</summary>
public sealed class ProductKeyEntry : CatalogEntry
{
    public string Key { get; set; } = string.Empty;

    public ProductKeyKind Kind { get; set; } = ProductKeyKind.Gvlk;

    /// <summary>Noms officiels des éditions, tels que publiés (ex. « Windows 11 Pro »).</summary>
    public List<string> Products { get; set; } = new();

    /// <summary>Valeurs <c>EditionID</c> de l'image (<see cref="Imaging.WimImageInfo.EditionId"/>) pour la sélection automatique ; vide = jamais choisie automatiquement.</summary>
    public List<string> EditionIds { get; set; } = new();

    /// <summary>Édition Windows Server.</summary>
    public bool IsServer { get; set; }

    /// <summary>Source de la clé (page de documentation Microsoft).</summary>
    public string Source { get; set; } = string.Empty;
}

/// <summary>Langues et formats régionaux connus (<c>locales.json</c>).</summary>
public static class LocaleCatalog
{
    public const string FileName = "locales.json";

    private static readonly Lazy<IReadOnlyList<LocaleEntry>> Entries =
        new(() => EmbeddedCatalog.Load<CatalogFile<LocaleEntry>>(FileName).Entries);

    private static readonly Lazy<Dictionary<string, LocaleEntry>> ByTag =
        new(() => Entries.Value.ToDictionary(e => e.Tag, StringComparer.OrdinalIgnoreCase));

    public static IReadOnlyList<LocaleEntry> All => Entries.Value;

    /// <summary>Langues d'affichage proposées par les supports Windows.</summary>
    public static IReadOnlyList<LocaleEntry> DisplayLanguages => Entries.Value.Where(e => e.IsDisplayLanguage).ToList();

    public static LocaleEntry? Find(string? tag) =>
        tag is not null && ByTag.Value.TryGetValue(tag.Trim(), out var entry) ? entry : null;

    /// <summary>Valeur <c>InputLocale</c> par défaut d'une langue (ex. <c>fr-CH</c> → <c>100c:0000100c</c>), ou null si inconnue.</summary>
    public static string? DefaultInputLocale(string? tag) => Find(tag)?.DefaultInputLocale;
}

/// <summary>Fuseaux horaires Windows connus (<c>timezones.json</c>).</summary>
public static class TimeZoneCatalog
{
    public const string FileName = "timezones.json";

    private static readonly Lazy<IReadOnlyList<TimeZoneEntry>> Entries =
        new(() => EmbeddedCatalog.Load<CatalogFile<TimeZoneEntry>>(FileName).Entries);

    public static IReadOnlyList<TimeZoneEntry> All => Entries.Value;

    /// <summary>Recherche par identifiant Windows (casse exacte d'abord, puis insensible à la casse).</summary>
    public static TimeZoneEntry? Find(string? windowsId)
    {
        if (string.IsNullOrWhiteSpace(windowsId))
        {
            return null;
        }

        var id = windowsId.Trim();
        return Entries.Value.FirstOrDefault(e => string.Equals(e.WindowsId, id, StringComparison.Ordinal))
            ?? Entries.Value.FirstOrDefault(e => string.Equals(e.WindowsId, id, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Clés de produit publiées par Microsoft (<c>product-keys.json</c>) : uniquement des clés génériques, jamais de clé commerciale.</summary>
public static class ProductKeyCatalog
{
    public const string FileName = "product-keys.json";

    private static readonly Lazy<IReadOnlyList<ProductKeyEntry>> Entries =
        new(() => EmbeddedCatalog.Load<CatalogFile<ProductKeyEntry>>(FileName).Entries);

    public static IReadOnlyList<ProductKeyEntry> All => Entries.Value;

    /// <summary>Entrée correspondant à une clé (insensible à la casse), ou null.</summary>
    public static ProductKeyEntry? FindByKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        var normalized = UnattendValidation.NormalizeProductKey(key);
        return Entries.Value.FirstOrDefault(e => string.Equals(e.Key, normalized, StringComparison.Ordinal));
    }

    /// <summary>
    /// Clé KMS cliente (GVLK) d'une édition d'après son <c>EditionID</c> et sa build ; null si aucune entrée ne correspond
    /// sans ambiguïté (build inconnue ou plusieurs clés possibles).
    /// </summary>
    public static ProductKeyEntry? FindGvlk(string? editionId, int? build)
    {
        if (string.IsNullOrWhiteSpace(editionId))
        {
            return null;
        }

        var candidates = Entries.Value
            .Where(e => e.Kind == ProductKeyKind.Gvlk)
            .Where(e => e.EditionIds.Contains(editionId.Trim(), StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (build is not null)
        {
            candidates = candidates.Where(e => e.AppliesToBuild(build)).ToList();
        }

        return candidates.Count == 1 ? candidates[0] : null;
    }
}
