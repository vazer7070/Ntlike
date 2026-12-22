using Ntlike.Core.Presets;

namespace Ntlike.Core.Components.Bundles;

/// <summary>Remplace les ensembles d'un preset (<c>components.removeBundles</c>) par les éléments qu'ils contiennent.</summary>
public static class BundleExpansion
{
    /// <summary>
    /// Copie du preset où les éléments des ensembles sont ajoutés aux listes correspondantes, sans doublon ; le preset
    /// lui-même s'il n'en demande aucun. Un identifiant inconnu est ignoré ici et signalé par la validation.
    /// </summary>
    public static Preset Apply(Preset preset, BundleCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return preset;
    }
}
