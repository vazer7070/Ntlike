using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Components.Dependencies;

/// <summary>Dépendances que le preset retire à des services (<c>services.removeDependencies</c>).</summary>
public static class ServiceDependencies
{
    /// <summary>Dépendances à retirer par service, sans doublon ni nom invalide, dans l'ordre du preset.</summary>
    public static IReadOnlyList<(string Service, IReadOnlyList<string> Dependencies)> Of(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return (preset.Services?.RemoveDependencies ?? [])
            .Where(r => r is not null && ServiceCatalog.IsValidServiceName(r.Name))
            .GroupBy(r => r.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, (IReadOnlyList<string>)[.. g.SelectMany(r => r.Dependencies ?? []).Where(ServiceCatalog.IsValidServiceName).Select(d => d.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)]))
            .Where(r => r.Item2.Count > 0)
            .ToList();
    }

    /// <summary>Noms de service inutilisables, avec le rang de leur entrée dans le preset.</summary>
    internal static IEnumerable<(int Index, string? Name)> InvalidNames(Preset preset) =>
        (preset.Services?.RemoveDependencies ?? [])
            .Select((r, i) => (Removal: r, Index: i))
            .Where(r => r.Removal is not null)
            .SelectMany(r => (r.Removal.Dependencies ?? []).Prepend(r.Removal.Name), (r, name) => (r.Index, (string?)name))
            .Where(n => !ServiceCatalog.IsValidServiceName(n.Item2));

    /// <summary>Retire la dépendance du service ; une seule entrée par service.</summary>
    /// <returns>Vrai si le preset a changé.</returns>
    public static bool Add(Preset preset, string service, string dependency)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        ArgumentException.ThrowIfNullOrWhiteSpace(dependency);
        var list = preset.Services.RemoveDependencies;
        var entry = list.Find(r => r is not null && Same(r.Name, service));
        if (entry is null)
        {
            list.Add(entry = new ServiceDependencyRemoval { Name = service.Trim() });
        }

        if (entry.Dependencies.Exists(d => Same(d, dependency)))
        {
            return false;
        }

        entry.Dependencies.Add(dependency.Trim());
        return true;
    }

    /// <summary>Rend ses dépendances au service.</summary>
    /// <returns>Vrai si le preset a changé.</returns>
    public static bool Restore(Preset preset, string service)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return preset.Services.RemoveDependencies.RemoveAll(r => Same(r?.Name, service)) > 0;
    }

    /// <summary>Services de l'image tels que le preset les laisse : sans les dépendances retirées.</summary>
    public static IReadOnlyList<ImageServiceInfo> Apply(Preset preset, IReadOnlyList<ImageServiceInfo> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var removed = Of(preset).ToDictionary(r => r.Service, r => r.Dependencies, StringComparer.OrdinalIgnoreCase);
        return removed.Count == 0 ? services
            : [.. services.Select(s => removed.TryGetValue(s.Name, out var names) ? s with { Dependencies = [.. s.Dependencies.Where(d => !names.Contains(d.Trim(), StringComparer.OrdinalIgnoreCase))] } : s)];
    }

    /// <summary>Vrai pour un lien entre deux services que le preset retire.</summary>
    public static Func<DependencyLink, bool> CutBy(Preset preset)
    {
        var removed = Of(preset).SelectMany(r => r.Dependencies.Select(d => (r.Service.ToUpperInvariant(), d.ToUpperInvariant()))).ToHashSet();
        return link => removed.Count > 0 && IsBetweenServices(link) && removed.Contains((link.Item.Name.ToUpperInvariant(), link.Needs[0].Name.ToUpperInvariant()));
    }

    /// <summary>Dépendance d'un service envers un autre, et non envers un groupe ou un fichier.</summary>
    public static bool IsBetweenServices(DependencyLink link) => link.Reason == DependencyGraph.ServiceReason && link.Needs.Count == 1;

    private static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
}
