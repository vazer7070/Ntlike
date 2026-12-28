using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Components;

/// <summary>Liste de retrait d'un preset.</summary>
public enum RemovalList
{
    /// <summary><c>components.removeAppx</c></summary>
    Appx,

    /// <summary><c>components.removeSystemApps</c></summary>
    SystemApps,

    /// <summary><c>components.removeCapabilities</c></summary>
    Capabilities,

    /// <summary><c>components.disableFeatures</c></summary>
    Features,

    /// <summary><c>components.removePackages</c></summary>
    Packages,

    /// <summary><c>components.removePaths</c></summary>
    Paths,

    /// <summary><c>components.removeTasks</c></summary>
    Tasks,

    /// <summary><c>components.disableTasks</c></summary>
    DisabledTasks,

    /// <summary><c>services.remove</c></summary>
    Services,

    /// <summary><c>drivers.removeDrivers</c></summary>
    Drivers,

    /// <summary><c>drivers.removeInboxDrivers</c></summary>
    InboxDrivers,
}

/// <summary>Accès uniforme aux listes de retrait d'un preset et d'un ensemble.</summary>
public static class RemovalLists
{
    /// <summary>Toutes les listes.</summary>
    public static IReadOnlyList<RemovalList> All { get; } = Enum.GetValues<RemovalList>();

    /// <summary>Propriété du preset, ex. <c>components.removeAppx</c>.</summary>
    public static string PathOf(RemovalList list) => list switch
    {
        RemovalList.Appx => "components.removeAppx",
        RemovalList.SystemApps => "components.removeSystemApps",
        RemovalList.Capabilities => "components.removeCapabilities",
        RemovalList.Features => "components.disableFeatures",
        RemovalList.Packages => "components.removePackages",
        RemovalList.Paths => "components.removePaths",
        RemovalList.Tasks => "components.removeTasks",
        RemovalList.DisabledTasks => "components.disableTasks",
        RemovalList.Services => "services.remove",
        RemovalList.Drivers => "drivers.removeDrivers",
        RemovalList.InboxDrivers => "drivers.removeInboxDrivers",
        _ => throw new ArgumentOutOfRangeException(nameof(list), list, null),
    };

    /// <summary>Nom français de ce que désigne une liste, au pluriel (« services »).</summary>
    public static string Label(RemovalList list) => list switch
    {
        RemovalList.Appx => "applications",
        RemovalList.SystemApps => "applications système",
        RemovalList.Capabilities => "capacités",
        RemovalList.Features => "fonctionnalités",
        RemovalList.Packages => "paquets",
        RemovalList.Paths => "fichiers",
        RemovalList.Tasks or RemovalList.DisabledTasks => "tâches planifiées",
        RemovalList.Services => "services",
        _ => "pilotes",
    };

    /// <summary>Liste du preset, modifiable (vide et sans effet si le preset n'a pas la section).</summary>
    public static List<string> Of(Preset preset, RemovalList list)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return list switch
        {
            RemovalList.Appx => preset.Components is { } c ? c.RemoveAppx ??= [] : [],
            RemovalList.SystemApps => preset.Components is { } c ? c.RemoveSystemApps ??= [] : [],
            RemovalList.Capabilities => preset.Components is { } c ? c.RemoveCapabilities ??= [] : [],
            RemovalList.Features => preset.Components is { } c ? c.DisableFeatures ??= [] : [],
            RemovalList.Packages => preset.Components is { } c ? c.RemovePackages ??= [] : [],
            RemovalList.Paths => preset.Components is { } c ? c.RemovePaths ??= [] : [],
            RemovalList.Tasks => preset.Components is { } c ? c.RemoveTasks ??= [] : [],
            RemovalList.DisabledTasks => preset.Components is { } c ? c.DisableTasks ??= [] : [],
            RemovalList.Services => preset.Services is { } s ? s.Remove ??= [] : [],
            RemovalList.Drivers => preset.Drivers is { } d ? d.RemoveDrivers ??= [] : [],
            RemovalList.InboxDrivers => preset.Drivers is { } d ? d.RemoveInboxDrivers ??= [] : [],
            _ => throw new ArgumentOutOfRangeException(nameof(list), list, null),
        };
    }

    /// <summary>Éléments d'un ensemble destinés à une liste du preset (aucun pour les pilotes).</summary>
    public static IReadOnlyList<string> Of(RemovalBundle bundle, RemovalList list)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        return list switch
        {
            RemovalList.Appx => bundle.RemoveAppx,
            RemovalList.SystemApps => bundle.RemoveSystemApps,
            RemovalList.Capabilities => bundle.RemoveCapabilities,
            RemovalList.Features => bundle.DisableFeatures,
            RemovalList.Packages => bundle.RemovePackages,
            RemovalList.Paths => bundle.RemovePaths,
            RemovalList.Tasks => bundle.RemoveTasks,
            RemovalList.DisabledTasks => bundle.DisableTasks,
            RemovalList.Services => bundle.RemoveServices,
            _ => [],
        };
    }

    /// <summary>Problème de forme d'un motif d'application système, de tâche, de service ou de pilote (français), ou null.</summary>
    public static string? NameProblem(RemovalList list, string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var value = RemovalPatterns.Bare(pattern);
        var isTask = list is RemovalList.Tasks or RemovalList.DisabledTasks;
        return value.Length == 0 ? "motif vide"
            : value.Any(char.IsControl) ? "caractère de contrôle interdit"
            : value.IndexOfAny(['/', ':', '"', '<', '>', '|']) >= 0 ? "caractère interdit"
            : isTask || !value.Contains('\\') ? null
            : list == RemovalList.SystemApps ? "nom de dossier attendu, sans chemin"
            : "nom attendu, sans chemin";
    }

    internal static RemovalList For(ComponentKind kind) => kind switch
    {
        ComponentKind.Appx => RemovalList.Appx,
        ComponentKind.Capability => RemovalList.Capabilities,
        ComponentKind.Feature => RemovalList.Features,
        _ => RemovalList.Packages,
    };
}
