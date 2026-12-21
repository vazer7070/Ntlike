using System.Text.Json;
using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Components;

/// <summary>
/// Catalogue de composants validé, indexé par identifiant. Les catalogues intégrés sont exposés par
/// <see cref="AppxCatalog.Default"/>, <see cref="CapabilityCatalog.Default"/>, <see cref="FeatureCatalog.Default"/>,
/// <see cref="PackageCatalog.Default"/> et <see cref="ComponentCatalogs"/>.
/// </summary>
/// <typeparam name="TEntry">Type d'entrée.</typeparam>
public abstract class ComponentCatalog<TEntry>
    where TEntry : ComponentCatalogEntry
{
    private readonly Dictionary<string, TEntry> _byId;

    /// <summary>Crée un catalogue après validation.</summary>
    /// <exception cref="InvalidDataException">Le catalogue est invalide.</exception>
    protected ComponentCatalog(IEnumerable<TEntry> entries, ComponentKind kind, string label)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var list = entries.ToList();
        var problems = ComponentCatalogValidator.Validate(list, kind);
        if (problems.Count > 0)
        {
            throw new InvalidDataException($"Catalogue {label} invalide :" + Environment.NewLine + string.Join(Environment.NewLine, problems));
        }

        Kind = kind;
        Entries = list;
        _byId = list.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Type de composant du catalogue.</summary>
    public ComponentKind Kind { get; }

    /// <summary>Entrées, dans l'ordre du fichier.</summary>
    public IReadOnlyList<TEntry> Entries { get; }

    /// <summary>Entrée par identifiant de catalogue (ex. <c>appx-bing-weather</c>), ou null.</summary>
    public TEntry? Find(string? id) =>
        id is not null && _byId.TryGetValue(id.Trim(), out var entry) ? entry : null;

    /// <summary>Entrée dont un nom (principal ou alternatif, jokers compris) correspond exactement à <paramref name="name"/>, ou null.</summary>
    public TEntry? FindByName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var trimmed = name.Trim();
        return Entries.FirstOrDefault(e => e.NamePatterns.Any(n => !Wildcard.HasWildcards(n) && n.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
            ?? Entries.FirstOrDefault(e => e.NamePatterns.Any(n => Wildcard.IsMatch(trimmed, n)));
    }

    /// <summary>Entrées applicables à une build (null = toutes).</summary>
    public IReadOnlyList<TEntry> ForBuild(int? build) => Entries.Where(e => e.AppliesToBuild(build)).ToList();

    /// <summary>Lit un document <c>{ "schemaVersion": 1, "&lt;propriété&gt;": [ … ] }</c>.</summary>
    /// <exception cref="InvalidDataException">JSON illisible, version non prise en charge ou liste absente.</exception>
    protected static List<TEntry> ReadDocument<TDocument>(string json, string label, Func<TDocument, List<TEntry>?> select, string propertyName)
        where TDocument : CatalogDocument
    {
        ArgumentNullException.ThrowIfNull(json);
        TDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<TDocument>(json, NtlikeJson.Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Catalogue {label} illisible : {ex.Message}", ex);
        }

        if (document is null)
        {
            throw new InvalidDataException($"Catalogue {label} vide.");
        }

        if (document.SchemaVersion != CatalogDocument.SupportedSchemaVersion)
        {
            throw new InvalidDataException(
                $"Catalogue {label} : version de schéma {document.SchemaVersion} non prise en charge (attendue : {CatalogDocument.SupportedSchemaVersion}).");
        }

        return select(document) ?? throw new InvalidDataException($"Catalogue {label} sans propriété « {propertyName} ».");
    }

    /// <summary>En-tête commun des documents de catalogue.</summary>
    protected abstract class CatalogDocument
    {
        /// <summary>Version de schéma prise en charge.</summary>
        public const int SupportedSchemaVersion = 1;

        public int SchemaVersion { get; set; }
    }
}

/// <summary>Catalogue des applications provisionnées (<c>appx.json</c>).</summary>
public sealed class AppxCatalog : ComponentCatalog<AppxCatalogEntry>
{
    /// <summary>Nom du fichier de catalogue intégré.</summary>
    public const string FileName = "appx.json";

    private const string Label = "des applications";

    private static readonly Lazy<AppxCatalog> DefaultCatalog = new(() => FromJson(EmbeddedCatalog.ReadText(FileName)));

    /// <summary>Crée un catalogue après validation.</summary>
    /// <exception cref="InvalidDataException">Le catalogue est invalide.</exception>
    public AppxCatalog(IEnumerable<AppxCatalogEntry> entries)
        : base(entries, ComponentKind.Appx, Label)
    {
    }

    /// <summary>Catalogue intégré (chargé et validé au premier accès).</summary>
    public static AppxCatalog Default => DefaultCatalog.Value;

    /// <summary>Charge un catalogue JSON (<c>{ "schemaVersion": 1, "appx": [ … ] }</c>) et le valide.</summary>
    /// <exception cref="InvalidDataException">JSON invalide ou catalogue incohérent.</exception>
    public static AppxCatalog FromJson(string json) =>
        new(ReadDocument<Document>(json, Label, d => d.Appx, "appx"));

    private sealed class Document : CatalogDocument
    {
        public List<AppxCatalogEntry>? Appx { get; set; }
    }
}

/// <summary>Catalogue des capacités (<c>capabilities.json</c>).</summary>
public sealed class CapabilityCatalog : ComponentCatalog<CapabilityCatalogEntry>
{
    /// <summary>Nom du fichier de catalogue intégré.</summary>
    public const string FileName = "capabilities.json";

    private const string Label = "des capacités";

    private static readonly Lazy<CapabilityCatalog> DefaultCatalog = new(() => FromJson(EmbeddedCatalog.ReadText(FileName)));

    /// <summary>Crée un catalogue après validation.</summary>
    /// <exception cref="InvalidDataException">Le catalogue est invalide.</exception>
    public CapabilityCatalog(IEnumerable<CapabilityCatalogEntry> entries)
        : base(entries, ComponentKind.Capability, Label)
    {
    }

    /// <summary>Catalogue intégré (chargé et validé au premier accès).</summary>
    public static CapabilityCatalog Default => DefaultCatalog.Value;

    /// <summary>Charge un catalogue JSON (<c>{ "schemaVersion": 1, "capabilities": [ … ] }</c>) et le valide.</summary>
    /// <exception cref="InvalidDataException">JSON invalide ou catalogue incohérent.</exception>
    public static CapabilityCatalog FromJson(string json) =>
        new(ReadDocument<Document>(json, Label, d => d.Capabilities, "capabilities"));

    private sealed class Document : CatalogDocument
    {
        public List<CapabilityCatalogEntry>? Capabilities { get; set; }
    }
}

/// <summary>Catalogue des fonctionnalités facultatives (<c>features.json</c>).</summary>
public sealed class FeatureCatalog : ComponentCatalog<FeatureCatalogEntry>
{
    /// <summary>Nom du fichier de catalogue intégré.</summary>
    public const string FileName = "features.json";

    private const string Label = "des fonctionnalités";

    private static readonly Lazy<FeatureCatalog> DefaultCatalog = new(() => FromJson(EmbeddedCatalog.ReadText(FileName)));

    /// <summary>Crée un catalogue après validation.</summary>
    /// <exception cref="InvalidDataException">Le catalogue est invalide.</exception>
    public FeatureCatalog(IEnumerable<FeatureCatalogEntry> entries)
        : base(entries, ComponentKind.Feature, Label)
    {
    }

    /// <summary>Catalogue intégré (chargé et validé au premier accès).</summary>
    public static FeatureCatalog Default => DefaultCatalog.Value;

    /// <summary>Charge un catalogue JSON (<c>{ "schemaVersion": 1, "features": [ … ] }</c>) et le valide.</summary>
    /// <exception cref="InvalidDataException">JSON invalide ou catalogue incohérent.</exception>
    public static FeatureCatalog FromJson(string json) =>
        new(ReadDocument<Document>(json, Label, d => d.Features, "features"));

    private sealed class Document : CatalogDocument
    {
        public List<FeatureCatalogEntry>? Features { get; set; }
    }
}

/// <summary>Catalogue des motifs de paquets CBS (<c>packages.json</c>, avancé).</summary>
public sealed class PackageCatalog : ComponentCatalog<PackageCatalogEntry>
{
    /// <summary>Nom du fichier de catalogue intégré.</summary>
    public const string FileName = "packages.json";

    private const string Label = "des paquets";

    private static readonly Lazy<PackageCatalog> DefaultCatalog = new(() => FromJson(EmbeddedCatalog.ReadText(FileName)));

    /// <summary>Crée un catalogue après validation.</summary>
    /// <exception cref="InvalidDataException">Le catalogue est invalide.</exception>
    public PackageCatalog(IEnumerable<PackageCatalogEntry> entries)
        : base(entries, ComponentKind.Package, Label)
    {
    }

    /// <summary>Catalogue intégré (chargé et validé au premier accès).</summary>
    public static PackageCatalog Default => DefaultCatalog.Value;

    /// <summary>Charge un catalogue JSON (<c>{ "schemaVersion": 1, "packages": [ … ] }</c>) et le valide.</summary>
    /// <exception cref="InvalidDataException">JSON invalide ou catalogue incohérent.</exception>
    public static PackageCatalog FromJson(string json) =>
        new(ReadDocument<Document>(json, Label, d => d.Packages, "packages"));

    private sealed class Document : CatalogDocument
    {
        public List<PackageCatalogEntry>? Packages { get; set; }
    }
}

/// <summary>Accès groupé aux catalogues intégrés de composants.</summary>
public static class ComponentCatalogs
{
    /// <summary>Applications provisionnées.</summary>
    public static AppxCatalog Appx => AppxCatalog.Default;

    /// <summary>Capacités.</summary>
    public static CapabilityCatalog Capabilities => CapabilityCatalog.Default;

    /// <summary>Fonctionnalités facultatives.</summary>
    public static FeatureCatalog Features => FeatureCatalog.Default;

    /// <summary>Paquets CBS.</summary>
    public static PackageCatalog Packages => PackageCatalog.Default;

    /// <summary>Entrées intégrées d'un type de composant.</summary>
    public static IReadOnlyList<ComponentCatalogEntry> EntriesFor(ComponentKind kind) => kind switch
    {
        ComponentKind.Appx => Appx.Entries,
        ComponentKind.Capability => Capabilities.Entries,
        ComponentKind.Feature => Features.Entries,
        ComponentKind.Package => Packages.Entries,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Toutes les entrées intégrées (Appx, capacités, fonctionnalités, paquets).</summary>
    public static IEnumerable<ComponentCatalogEntry> All =>
        Appx.Entries.Cast<ComponentCatalogEntry>()
            .Concat(Capabilities.Entries)
            .Concat(Features.Entries)
            .Concat(Packages.Entries);

    /// <summary>Entrée intégrée par identifiant (tous types), ou null.</summary>
    public static ComponentCatalogEntry? Find(string? id) =>
        (ComponentCatalogEntry?)Appx.Find(id) ?? (ComponentCatalogEntry?)Capabilities.Find(id)
        ?? (ComponentCatalogEntry?)Features.Find(id) ?? Packages.Find(id);
}

/// <summary>Contrôles de cohérence des catalogues de composants (messages en français).</summary>
public static partial class ComponentCatalogValidator
{
    /// <summary>Préfixe d'identifiant attendu pour un type (ex. <c>appx-</c>).</summary>
    public static string IdPrefix(ComponentKind kind) => kind switch
    {
        ComponentKind.Appx => "appx-",
        ComponentKind.Capability => "capability-",
        ComponentKind.Feature => "feature-",
        ComponentKind.Package => "package-",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Problèmes d'un ensemble d'entrées ; vide si le catalogue est valide.</summary>
    public static IReadOnlyList<string> Validate(IEnumerable<ComponentCatalogEntry> entries, ComponentKind kind)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var problems = new List<string>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var prefix = IdPrefix(kind);
        foreach (var entry in entries)
        {
            if (entry is null)
            {
                problems.Add("Entrée nulle.");
                continue;
            }

            var label = string.IsNullOrWhiteSpace(entry.Id) ? "(sans identifiant)" : entry.Id;
            if (entry.Kind != kind)
            {
                problems.Add($"{label} : entrée de type {entry.Kind} dans un catalogue {kind}.");
            }

            if (string.IsNullOrWhiteSpace(entry.Id) || !IdPattern().IsMatch(entry.Id) || !entry.Id.StartsWith(prefix, StringComparison.Ordinal))
            {
                problems.Add($"{label} : identifiant invalide (attendu : « {prefix}… » en minuscules, chiffres et tirets).");
            }
            else if (!ids.Add(entry.Id))
            {
                problems.Add($"{label} : identifiant en double.");
            }

            if (string.IsNullOrWhiteSpace(entry.Name))
            {
                problems.Add($"{label} : nom manquant.");
            }

            if (string.IsNullOrWhiteSpace(entry.Description))
            {
                problems.Add($"{label} : description manquante.");
            }

            if (string.IsNullOrWhiteSpace(entry.Category))
            {
                problems.Add($"{label} : catégorie manquante.");
            }

            if (!Enum.IsDefined(entry.Risk))
            {
                problems.Add($"{label} : niveau de risque inconnu ({(int)entry.Risk}).");
            }

            if (entry.Protected && entry.Risk != RiskLevel.Dangerous)
            {
                problems.Add($"{label} : un composant protégé doit avoir le risque « dangerous ».");
            }

            if (entry.MinBuild is <= 0 || entry.MaxBuild is <= 0)
            {
                problems.Add($"{label} : build minimale ou maximale invalide.");
            }
            else if (entry.MinBuild is { } min && entry.MaxBuild is { } max && min > max)
            {
                problems.Add($"{label} : build minimale ({min}) supérieure à la build maximale ({max}).");
            }

            if (string.IsNullOrWhiteSpace(entry.PrimaryName))
            {
                problems.Add($"{label} : nom technique manquant.");
            }

            foreach (var name in entry.NamePatterns)
            {
                var problem = NameProblem(kind, name);
                if (problem is not null)
                {
                    problems.Add($"{label} : nom « {name} » invalide ({problem}).");
                }

                if (names.TryGetValue(name, out var other) && !string.Equals(other, entry.Id, StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"{label} : nom « {name} » déjà utilisé par {other}.");
                }
                else
                {
                    names[name] = entry.Id;
                }
            }

            foreach (var sample in entry.Samples)
            {
                if (string.IsNullOrWhiteSpace(sample) || Wildcard.HasWildcards(sample))
                {
                    problems.Add($"{label} : exemple « {sample} » invalide (nom concret attendu, sans joker).");
                }
                else if (!CatalogMatcher.SampleBelongsTo(entry, sample.Trim()))
                {
                    problems.Add($"{label} : l'exemple « {sample} » ne correspond à aucun nom de l'entrée.");
                }
            }

            if (entry.Protected && entry.NamePatterns.Any(Wildcard.HasWildcards) && entry.Samples.Count == 0)
            {
                problems.Add($"{label} : un composant protégé désigné par joker doit fournir des exemples (« samples »).");
            }

            switch (entry)
            {
                case CapabilityCatalogEntry capability:
                    if (capability.Identity is { } identity
                        && (Wildcard.HasWildcards(identity)
                            || !identity.Trim().StartsWith(capability.PrimaryName + "~", StringComparison.OrdinalIgnoreCase)))
                    {
                        problems.Add($"{label} : identité « {identity} » incohérente avec le nom « {capability.PrimaryName} ».");
                    }

                    if (!capability.CanAdd && !capability.CanRemove)
                    {
                        problems.Add($"{label} : la capacité doit pouvoir être ajoutée ou supprimée.");
                    }

                    break;
                case FeatureCatalogEntry feature:
                    if (!feature.CanEnable && !feature.CanDisable)
                    {
                        problems.Add($"{label} : la fonctionnalité doit pouvoir être activée ou désactivée.");
                    }

                    if (!Enum.IsDefined(feature.DefaultState))
                    {
                        problems.Add($"{label} : état par défaut inconnu.");
                    }

                    foreach (var child in feature.Children)
                    {
                        var problem = NameProblem(ComponentKind.Feature, child);
                        if (problem is not null)
                        {
                            problems.Add($"{label} : sous-fonctionnalité « {child} » invalide ({problem}).");
                        }
                    }

                    break;
            }
        }

        return problems;
    }

    /// <summary>Problème de syntaxe d'un nom technique selon le type, ou null s'il est valide.</summary>
    private static string? NameProblem(ComponentKind kind, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "vide";
        }

        if (name != name.Trim() || name.Any(char.IsControl) || name.IndexOfAny(['"', '\\', '/', ' ']) >= 0)
        {
            return "caractère interdit";
        }

        return kind switch
        {
            ComponentKind.Appx when !AppxNamePattern().IsMatch(name) => "nom d'identité attendu : lettres, chiffres, points, tirets et jokers, sans « _ »",
            ComponentKind.Capability when name.Contains('~') || Wildcard.HasWildcards(name) => "nom avant le premier « ~ » attendu, sans joker",
            ComponentKind.Feature when Wildcard.HasWildcards(name) => "nom exact attendu, sans joker",
            _ => null,
        };
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^[A-Za-z0-9.\-*?]+$", RegexOptions.CultureInvariant)]
    private static partial Regex AppxNamePattern();
}
