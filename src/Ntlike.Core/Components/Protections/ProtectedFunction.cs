using System.Text.Json.Serialization;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components.Bundles;

namespace Ntlike.Core.Components.Protections;

/// <summary>
/// Fonction de Windows que l'utilisateur peut protéger (<c>protections.json</c>, <c>components.protect</c>) : tout ce qu'il lui
/// faut, avec l'origine de cette connaissance. Un retrait qui en emporterait une partie la laisse en place.
/// </summary>
/// <remarks>
/// Les listes ont la syntaxe des motifs de retrait. Les services dont dépendent ceux de la liste ne sont pas répétés ici :
/// l'image les donne (<c>DependOnService</c>).
/// </remarks>
public sealed class ProtectedFunction : CatalogEntry
{
    /// <summary>Nom dans une phrase, avec son article : « Conservé pour <i>l'impression</i> ».</summary>
    public string Purpose { get; set; } = string.Empty;

    /// <summary>Autres fonctions dont celle-ci a besoin (identifiants).</summary>
    public List<string> Requires { get; set; } = new();

    public List<string> Appx { get; set; } = new();

    public List<string> SystemApps { get; set; } = new();

    public List<string> Capabilities { get; set; } = new();

    public List<string> Features { get; set; } = new();

    public List<string> Packages { get; set; } = new();

    /// <summary>Fichiers et dossiers conservés avec tout leur contenu.</summary>
    public List<string> Paths { get; set; } = new();

    /// <summary>Dossiers qui doivent rester, sans que tout leur contenu soit nécessaire.</summary>
    public List<string> Folders { get; set; } = new();

    /// <summary>Tâches planifiées, ni supprimées ni désactivées.</summary>
    public List<string> Tasks { get; set; } = new();

    /// <summary>Services et pilotes de service.</summary>
    public List<string> Services { get; set; } = new();

    public List<string> InboxDrivers { get; set; } = new();

    /// <summary>
    /// Clés de registre (<c>clé</c>, avec ce qu'elle contient) et valeurs (<c>clé|valeur</c>) que le retrait d'un ensemble ne
    /// change pas.
    /// </summary>
    public List<string> Registry { get; set; } = new();

    /// <summary>Le magasin de composants (<c>WinSxS</c>) doit rester entier.</summary>
    public bool ComponentStore { get; set; }

    /// <summary>Origine de chaque liste : adresse d'une documentation, ou image où le contenu a été lu.</summary>
    public Dictionary<string, string> Sources { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Nombre d'éléments décrits.</summary>
    [JsonIgnore]
    public int ItemCount => Appx.Count + SystemApps.Count + Capabilities.Count + Features.Count + Packages.Count + Paths.Count + Folders.Count
        + Tasks.Count + Services.Count + InboxDrivers.Count + Registry.Count + (ComponentStore ? 1 : 0);

    /// <summary>Motifs de ce qui est nécessaire dans une liste de retrait (les dossiers de <see cref="Folders"/> n'en font pas partie).</summary>
    public IReadOnlyList<string> Of(RemovalList list) => list switch
    {
        RemovalList.Appx => Appx,
        RemovalList.SystemApps => SystemApps,
        RemovalList.Capabilities => Capabilities,
        RemovalList.Features => Features,
        RemovalList.Packages => Packages,
        RemovalList.Paths => Paths,
        RemovalList.Tasks or RemovalList.DisabledTasks => Tasks,
        RemovalList.Services => Services,
        RemovalList.InboxDrivers => InboxDrivers,
        _ => [],
    };

    /// <summary>Vrai si la fonction a besoin d'un élément d'une liste, d'après l'un de ses noms.</summary>
    public bool Needs(RemovalList list, params string?[] names) =>
        list == RemovalList.Paths
            ? names.Any(n => n is not null && Of(list).Any(p => ProtectedPaths.IsInside(n, p)))
            : Of(list).Any(p => names.Any(n => Utilities.Wildcard.IsMatch(n, p)));

    /// <summary>Vrai si l'opération de registre d'un ensemble toucherait la fonction.</summary>
    public bool Needs(Core.Registry.RegistryOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        foreach (var item in Registry)
        {
            var separator = item.IndexOf('|', StringComparison.Ordinal);
            var key = separator < 0 ? item : item[..separator];
            var deletesParent = operation.Kind == Core.Registry.RegistryOperationKind.DeleteKey && IsWithin(key, operation.Key);
            var touches = separator < 0
                ? IsWithin(operation.Key, key)
                : IsWithin(operation.Key, key) && IsWithin(key, operation.Key)
                  && string.Equals(operation.Name, item[(separator + 1)..], StringComparison.OrdinalIgnoreCase);
            if (deletesParent || touches)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Copie à laquelle s'ajoutent des services et des fichiers.</summary>
    internal ProtectedFunction With(IEnumerable<string> services, IEnumerable<string> paths)
    {
        var copy = (ProtectedFunction)MemberwiseClone();
        copy.Services = [.. Services, .. services];
        copy.Paths = [.. Paths, .. paths];
        return copy;
    }

    private static bool IsWithin(string key, string parent) =>
        key.Equals(parent, StringComparison.OrdinalIgnoreCase) || key.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Catalogue des fonctions protégeables (<c>protections.json</c>).</summary>
public sealed class ProtectionCatalog
{
    /// <summary>Fonction que garde <see cref="Presets.RemovalLevel.KeepUpdates"/>.</summary>
    public const string Servicing = "servicing";

    /// <summary>Autre fonction que garde <see cref="Presets.RemovalLevel.KeepUpdates"/>.</summary>
    public const string WindowsUpdate = "windows-update";

    private static readonly Lazy<ProtectionCatalog> Embedded = new(() => new ProtectionCatalog(EmbeddedCatalog.Load<ProtectionFile>("protections.json").Entries));

    private readonly Dictionary<string, ProtectedFunction> _byId;

    public ProtectionCatalog(IEnumerable<ProtectedFunction> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Entries = entries.ToList();
        _byId = Entries.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Catalogue intégré.</summary>
    public static ProtectionCatalog Default => Embedded.Value;

    public IReadOnlyList<ProtectedFunction> Entries { get; }

    public ProtectedFunction? Find(string? id) => id is not null && _byId.TryGetValue(id.Trim(), out var entry) ? entry : null;

    /// <summary>
    /// Fonctions demandées, chacune réunie à celles dont elle a besoin (même identité, listes sans doublon) ; identifiants
    /// inconnus ignorés.
    /// </summary>
    public IReadOnlyList<ProtectedFunction> Resolve(IEnumerable<string?>? ids) =>
        (ids ?? []).Select(Find).OfType<ProtectedFunction>().Distinct().Select(Contents).ToList();

    /// <summary>Fonctions dont a besoin <paramref name="function"/>, directement ou non, sans elle-même.</summary>
    public IReadOnlyList<ProtectedFunction> RequiredBy(ProtectedFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        var result = new List<ProtectedFunction>();
        void Add(ProtectedFunction current)
        {
            foreach (var next in current.Requires.Select(Find).OfType<ProtectedFunction>())
            {
                if (next != function && !result.Contains(next))
                {
                    result.Add(next);
                    Add(next);
                }
            }
        }

        Add(function);
        return result;
    }

    /// <summary>La fonction avec tout ce qu'il lui faut, contenu des fonctions requises compris.</summary>
    public ProtectedFunction Contents(ProtectedFunction function)
    {
        var all = RequiredBy(function).Prepend(function).ToList();
        List<string> Merge(Func<ProtectedFunction, List<string>> list) => all.SelectMany(list).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return all.Count == 1 ? function : new ProtectedFunction
        {
            Id = function.Id,
            Name = function.Name,
            Purpose = function.Purpose,
            Description = function.Description,
            Category = function.Category,
            Risk = function.Risk,
            Notes = function.Notes,
            Requires = function.Requires,
            Sources = function.Sources,
            Appx = Merge(f => f.Appx),
            SystemApps = Merge(f => f.SystemApps),
            Capabilities = Merge(f => f.Capabilities),
            Features = Merge(f => f.Features),
            Packages = Merge(f => f.Packages),
            Paths = Merge(f => f.Paths),
            Folders = Merge(f => f.Folders),
            Tasks = Merge(f => f.Tasks),
            Services = Merge(f => f.Services),
            InboxDrivers = Merge(f => f.InboxDrivers),
            Registry = Merge(f => f.Registry),
            ComponentStore = all.Exists(f => f.ComponentStore),
        };
    }

    /// <summary>Fonctions qui ont besoin d'un élément d'une liste, d'après l'un de ses noms.</summary>
    public IEnumerable<ProtectedFunction> Needing(RemovalList list, params string?[] names) => Entries.Where(f => f.Needs(list, names));

    private sealed class ProtectionFile
    {
        public int SchemaVersion { get; set; }

        public List<ProtectedFunction> Entries { get; set; } = new();
    }
}

/// <summary>Recouvrement d'un chemin retiré et d'un chemin protégé, élément par élément, jokers compris.</summary>
internal static class ProtectedPaths
{
    /// <summary>Vrai si <paramref name="path"/> est <paramref name="parent"/> ou se trouve dedans.</summary>
    public static bool IsInside(string path, string parent)
    {
        var inner = Split(path);
        var outer = Split(parent);
        return inner.Length >= outer.Length && outer.Zip(inner).All(p => PatternOverlap.Covers(p.First, p.Second));
    }

    /// <summary>Vrai si l'un des deux chemins peut se trouver dans l'autre.</summary>
    public static bool Overlap(string first, string second) => Split(first).Zip(Split(second)).All(p => PatternOverlap.Intersects(p.First, p.Second));

    /// <summary>Vrai si retirer <paramref name="removed"/> emporte le dossier entier ou tout son contenu.</summary>
    public static bool TakesFolder(string removed, string folder)
    {
        var path = Split(removed);
        var target = Split(folder);
        if (path.Length == target.Length + 1 && path[^1] is "*" or "*.*")
        {
            path = path[..^1];
        }

        return path.Length <= target.Length && path.Zip(target).All(p => Utilities.Wildcard.IsMatch(p.Second, p.First));
    }

    private static string[] Split(string path) => path.Replace('/', '\\').Trim('\\', ' ').Split('\\');
}
