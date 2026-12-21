using System.Reflection;
using System.Text.Json;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Catalog;

/// <summary>Niveau de risque affiché dans l'interface (badges) pour une suppression ou un réglage.</summary>
public enum RiskLevel
{
    /// <summary>Sans risque connu.</summary>
    Safe,

    /// <summary>Prudence : peut retirer une fonctionnalité utile à certains utilisateurs.</summary>
    Caution,

    /// <summary>Risqué : peut casser des fonctionnalités dépendantes ou des mises à jour.</summary>
    Risky,

    /// <summary>Dangereux : peut rendre le système instable ou non maintenable.</summary>
    Dangerous,
}

/// <summary>Base commune des entrées de catalogue (applications, capacités, réglages, services, logiciels...).</summary>
public abstract class CatalogEntry
{
    /// <summary>Identifiant stable (référencé par les presets).</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Nom affiché (français).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Description (français).</summary>
    public string? Description { get; set; }

    /// <summary>Catégorie d'affichage (ex. « Confidentialité », « Multimédia »).</summary>
    public string? Category { get; set; }

    public RiskLevel Risk { get; set; } = RiskLevel.Safe;

    /// <summary>Remarques techniques (dépendances, limites d'édition...).</summary>
    public string? Notes { get; set; }

    /// <summary>Build Windows minimale concernée (ex. 22000), null = toutes.</summary>
    public int? MinBuild { get; set; }

    /// <summary>Build Windows maximale concernée, null = toutes.</summary>
    public int? MaxBuild { get; set; }

    public List<string> Tags { get; set; } = new();

    /// <summary>Indique si l'entrée s'applique à la build donnée (null = inconnue → s'applique).</summary>
    public bool AppliesToBuild(int? build) =>
        build is null || ((MinBuild is null || build >= MinBuild) && (MaxBuild is null || build <= MaxBuild));
}

/// <summary>Accès aux fichiers de catalogue JSON intégrés à l'assembly (dossier <c>Catalog/Data</c>).</summary>
public static class EmbeddedCatalog
{
    private const string Prefix = "Ntlike.Core.Catalog.Data.";

    private static Assembly Assembly => typeof(EmbeddedCatalog).Assembly;

    /// <summary>Noms des fichiers de catalogue disponibles (ex. <c>tweaks.json</c>).</summary>
    public static IReadOnlyList<string> ListFiles() =>
        Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))
            .Select(n => n[Prefix.Length..])
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static bool Exists(string fileName) =>
        Assembly.GetManifestResourceInfo(Prefix + fileName) is not null;

    public static string ReadText(string fileName)
    {
        using var stream = Assembly.GetManifestResourceStream(Prefix + fileName)
            ?? throw new FileNotFoundException($"Catalogue intégré introuvable : {fileName}", fileName);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static T Load<T>(string fileName) =>
        JsonSerializer.Deserialize<T>(ReadText(fileName), NtlikeJson.Options)
        ?? throw new InvalidDataException($"Catalogue intégré vide ou invalide : {fileName}");
}

/// <summary>Accès aux modèles intégrés (dossier <c>Templates</c>), ex. scripts de base.</summary>
public static class EmbeddedTemplates
{
    private const string Prefix = "Ntlike.Core.Templates.";

    /// <summary>Lit un modèle. <paramref name="relativeName"/> utilise des points ou des barres comme séparateurs de dossiers.</summary>
    public static string ReadText(string relativeName)
    {
        var name = Prefix + relativeName.Replace('\\', '.').Replace('/', '.');
        using var stream = typeof(EmbeddedTemplates).Assembly.GetManifestResourceStream(name)
            ?? throw new FileNotFoundException($"Modèle intégré introuvable : {relativeName}", relativeName);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
