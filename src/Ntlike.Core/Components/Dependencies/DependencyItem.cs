namespace Ntlike.Core.Components.Dependencies;

/// <summary>Nature d'un élément du graphe des dépendances.</summary>
public enum DependencyKind
{
    /// <summary>Fonction du catalogue (<c>protections.json</c>).</summary>
    Function,
    App,
    SystemApp,
    Capability,
    Feature,
    Package,
    Service,
    Task,

    /// <summary>Pilote fourni avec Windows ou ajouté (.inf).</summary>
    Driver,

    /// <summary>Fichier ou dossier de l'image.</summary>
    File,
}

/// <summary>Élément d'une image, ou fonction du catalogue. Un même élément est une seule instance dans un graphe.</summary>
public sealed class DependencyItem
{
    internal DependencyItem(DependencyKind kind, string name)
    {
        Kind = kind;
        Name = name;
    }

    public DependencyKind Kind { get; }

    /// <summary>Nom, tel qu'un preset l'écrit ; motif si le graphe vient du seul catalogue.</summary>
    public string Name { get; }

    /// <summary>Nom affiché (nom du service, fonction protégée).</summary>
    public string? Title { get; internal set; }

    /// <summary>Présent dans l'image ; faux pour un élément cité par un autre mais introuvable, ou sans image.</summary>
    public bool IsPresent { get; internal set; }

    /// <summary>Dossier dont tout le contenu est nécessaire : en retirer une partie le rend incomplet.</summary>
    internal bool NeedsContent { get; set; }

    /// <summary>Autres noms par lesquels un motif de retrait peut le désigner.</summary>
    internal HashSet<string> Aliases { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal IEnumerable<string> Names => Aliases.Prepend(Name);

    /// <summary>Nom à montrer : titre s'il en a un et qu'il ne répète pas le nom.</summary>
    public string Label => Title is { Length: > 0 } title && !title.Equals(Name, StringComparison.OrdinalIgnoreCase) && Kind != DependencyKind.Function ? $"{Name} ({title})" : Title ?? Name;

    /// <summary>Liste d'un preset qui le retire ; null pour une fonction.</summary>
    public RemovalList? List => ListOf(Kind);

    public static RemovalList? ListOf(DependencyKind kind) => kind switch
    {
        DependencyKind.App => RemovalList.Appx,
        DependencyKind.SystemApp => RemovalList.SystemApps,
        DependencyKind.Capability => RemovalList.Capabilities,
        DependencyKind.Feature => RemovalList.Features,
        DependencyKind.Package => RemovalList.Packages,
        DependencyKind.Service => RemovalList.Services,
        DependencyKind.Task => RemovalList.Tasks,
        DependencyKind.Driver => RemovalList.InboxDrivers,
        DependencyKind.File => RemovalList.Paths,
        _ => null,
    };

    /// <summary>Nom d'une nature, au singulier.</summary>
    public static string KindLabel(DependencyKind kind) => kind switch
    {
        DependencyKind.Function => "Fonction",
        DependencyKind.App => "Application",
        DependencyKind.SystemApp => "Application système",
        DependencyKind.Capability => "Capacité",
        DependencyKind.Feature => "Fonctionnalité",
        DependencyKind.Package => "Paquet",
        DependencyKind.Service => "Service",
        DependencyKind.Task => "Tâche",
        DependencyKind.Driver => "Pilote",
        _ => "Fichier",
    };

    public override string ToString() => $"{KindLabel(Kind)} {Label}";
}

/// <summary>Un élément a besoin d'un autre.</summary>
/// <param name="Item">Élément qui a un besoin.</param>
/// <param name="Needs">Ce dont il a besoin ; plusieurs entrées si une seule suffit.</param>
/// <param name="Reason">Où cela est écrit (« DependOnService », « manifeste »…).</param>
public sealed record DependencyLink(DependencyItem Item, IReadOnlyList<DependencyItem> Needs, string Reason);

/// <summary>Élément qui ne fonctionnera plus, et le retrait qui en est la cause.</summary>
public sealed record BrokenDependency(DependencyItem Item, DependencyItem Cause);
