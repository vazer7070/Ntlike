using System.Text.Json.Serialization;
using Ntlike.Core.Catalog;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Components.Bundles;

/// <summary>
/// Ensemble de composants retirés ensemble (<c>bundles.json</c>) : tout ce qui constitue une partie de Windows que DISM ne
/// sait pas retirer seul (Edge, OneDrive, Defender…). Chaque liste a la syntaxe de la propriété du preset de même nom.
/// </summary>
public sealed class RemovalBundle : CatalogEntry
{
    public List<string> RemoveAppx { get; set; } = new();

    public List<string> RemoveSystemApps { get; set; } = new();

    public List<string> RemoveCapabilities { get; set; } = new();

    public List<string> DisableFeatures { get; set; } = new();

    public List<string> RemovePackages { get; set; } = new();

    public List<string> RemovePaths { get; set; } = new();

    public List<string> RemoveTasks { get; set; } = new();

    public List<string> DisableTasks { get; set; } = new();

    public List<string> RemoveServices { get; set; } = new();

    public List<string> DisableServices { get; set; } = new();

    public List<RegistryOperation> Registry { get; set; } = new();

    /// <summary>Autres ensembles retirés avec celui-ci (identifiants).</summary>
    public List<string> Requires { get; set; } = new();

    /// <summary>Paquets CBS masqués à rendre supprimables pour cet ensemble.</summary>
    public bool UnhidePackages { get; set; }

    /// <summary>Nombre d'éléments retirés ou modifiés.</summary>
    [JsonIgnore]
    public int ItemCount => RemoveAppx.Count + RemoveSystemApps.Count + RemoveCapabilities.Count + DisableFeatures.Count
        + RemovePackages.Count + RemovePaths.Count + RemoveTasks.Count + DisableTasks.Count + RemoveServices.Count
        + DisableServices.Count + Registry.Count;
}
