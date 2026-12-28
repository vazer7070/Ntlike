using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services.Remove;

/// <summary>Type d'élément de la page « Composants » : un par liste de <c>components</c>.</summary>
public enum ComponentGroup
{
    Bundle,
    Appx,
    SystemApp,
    Capability,
    Feature,
    Package,
}

/// <summary>Liste du preset, propriété et libellés de chaque type d'élément.</summary>
public static class ComponentGroups
{
    public static IReadOnlyList<ComponentGroup> All { get; } = Enum.GetValues<ComponentGroup>();

    /// <summary>Libellé d'un élément (« Application »).</summary>
    public static string Label(ComponentGroup group) => group switch
    {
        ComponentGroup.Bundle => "Ensemble",
        ComponentGroup.Appx => "Application",
        ComponentGroup.SystemApp => "Application système",
        ComponentGroup.Capability => "Capacité",
        ComponentGroup.Feature => "Fonctionnalité",
        ComponentGroup.Package => "Paquet",
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, null),
    };

    public static List<string> ListOf(Preset preset, ComponentGroup group)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var components = preset.Components;
        return group switch
        {
            ComponentGroup.Bundle => components.RemoveBundles,
            ComponentGroup.Appx => components.RemoveAppx,
            ComponentGroup.SystemApp => components.RemoveSystemApps,
            ComponentGroup.Capability => components.RemoveCapabilities,
            ComponentGroup.Feature => components.DisableFeatures,
            ComponentGroup.Package => components.RemovePackages,
            _ => throw new ArgumentOutOfRangeException(nameof(group), group, null),
        };
    }

    /// <summary>Liste de retrait du type ; null pour un ensemble, qui en touche plusieurs.</summary>
    public static RemovalList? RemovalListOf(ComponentGroup group) => group switch
    {
        ComponentGroup.Appx => RemovalList.Appx,
        ComponentGroup.SystemApp => RemovalList.SystemApps,
        ComponentGroup.Capability => RemovalList.Capabilities,
        ComponentGroup.Feature => RemovalList.Features,
        ComponentGroup.Package => RemovalList.Packages,
        _ => null,
    };

    /// <summary>Même liste dans un ensemble (aucune pour <see cref="ComponentGroup.Bundle"/>).</summary>
    public static IReadOnlyList<string> ListOf(RemovalBundle bundle, ComponentGroup group)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        return group switch
        {
            ComponentGroup.Appx => bundle.RemoveAppx,
            ComponentGroup.SystemApp => bundle.RemoveSystemApps,
            ComponentGroup.Capability => bundle.RemoveCapabilities,
            ComponentGroup.Feature => bundle.DisableFeatures,
            ComponentGroup.Package => bundle.RemovePackages,
            _ => [],
        };
    }

    /// <summary>Propriété du preset (chemins des problèmes de validation).</summary>
    public static string PropertyPath(ComponentGroup group) => group switch
    {
        ComponentGroup.Bundle => "components.removeBundles",
        ComponentGroup.Appx => "components.removeAppx",
        ComponentGroup.SystemApp => "components.removeSystemApps",
        ComponentGroup.Capability => "components.removeCapabilities",
        ComponentGroup.Feature => "components.disableFeatures",
        ComponentGroup.Package => "components.removePackages",
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, null),
    };
}
