using Ntlike.Core.Components.Dependencies;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Inventory;

namespace Ntlike.App.Services.Remove;

/// <summary>Liens entre les éléments d'une image, et taille de ses capacités et de ses paquets.</summary>
public sealed class ImageDependencies
{
    private readonly Dictionary<string, long> _packages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _capabilities = new(StringComparer.OrdinalIgnoreCase);

    private ImageDependencies(DependencyGraph graph)
    {
        Graph = graph;
    }

    /// <summary>Liens du seul catalogue, sans image.</summary>
    public static ImageDependencies Catalog { get; } = new(DependencyGraph.Catalog);

    public DependencyGraph Graph { get; }

    /// <summary>Ce que les services de l'image ajoutent aux fonctions protégées, ou null sans image.</summary>
    public ServiceNeeds? Services { get; private init; }

    public static ImageDependencies From(ImageDependencyFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var result = new ImageDependencies(DependencyGraph.From(facts)) { Services = new ServiceNeeds(facts.Services) };
        foreach (var package in facts.Packages.Where(p => p.SizeBytes > 0))
        {
            result._packages[package.Identity] = package.SizeBytes!.Value;
            foreach (var capability in package.Capabilities)
            {
                result._capabilities[capability] = result._capabilities.GetValueOrDefault(capability) + package.SizeBytes.Value;
            }
        }

        return result;
    }

    /// <summary>Taille annoncée par le manifeste, ou null.</summary>
    public long? PackageSize(string identity) => _packages.TryGetValue(identity, out var size) ? size : null;

    /// <summary>Taille des paquets qui fournissent une capacité, ou null.</summary>
    public long? CapabilitySize(string name) => _capabilities.TryGetValue(name, out var size) ? size : null;
}
