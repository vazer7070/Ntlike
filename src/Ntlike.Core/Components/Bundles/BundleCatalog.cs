using Ntlike.Core.Catalog;

namespace Ntlike.Core.Components.Bundles;

/// <summary>Catalogue des ensembles retirables (<c>bundles.json</c>).</summary>
public sealed class BundleCatalog
{
    private static readonly Lazy<BundleCatalog> Embedded = new(() => new BundleCatalog(EmbeddedCatalog.Load<List<RemovalBundle>>("bundles.json")));

    private readonly Dictionary<string, RemovalBundle> _byId;

    public BundleCatalog(IEnumerable<RemovalBundle> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Entries = entries.ToList();
        _byId = Entries.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Catalogue intégré.</summary>
    public static BundleCatalog Default => Embedded.Value;

    public IReadOnlyList<RemovalBundle> Entries { get; }

    public RemovalBundle? Find(string? id) => id is not null && _byId.TryGetValue(id.Trim(), out var entry) ? entry : null;
}
