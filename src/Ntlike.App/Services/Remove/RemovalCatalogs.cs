using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services.Remove;

/// <summary>Catalogue des ensembles utilisé par les pages « Alléger » (remplaçable par les tests et les démonstrations).</summary>
public sealed class RemovalCatalogs
{
    public BundleCatalog Bundles { get; set; } = BundleCatalog.Default;

    /// <summary>Ensembles retirés par le preset, avec ceux qu'ils entraînent.</summary>
    public IReadOnlyList<RemovalBundle> Active(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var result = new List<RemovalBundle>();
        var pending = new Queue<string>(preset.Components.RemoveBundles.Where(id => !string.IsNullOrWhiteSpace(id)));
        while (pending.TryDequeue(out var id))
        {
            if (Bundles.Find(id) is { } bundle && !result.Contains(bundle))
            {
                result.Add(bundle);
                foreach (var required in bundle.Requires)
                {
                    pending.Enqueue(required);
                }
            }
        }

        return result;
    }

    /// <summary>Motifs d'une même liste dans les ensembles actifs.</summary>
    public static IReadOnlyList<BundlePatterns> PatternsOf(IEnumerable<RemovalBundle> bundles, Func<RemovalBundle, IReadOnlyList<string>> list) =>
        bundles.Select(b => new BundlePatterns(b.Name, list(b))).Where(b => b.Patterns.Count > 0).ToList();
}

/// <summary>Services des pages « Composants », « Tâches planifiées » et « Fichiers ».</summary>
[AppServiceModule]
public static class RemoveServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<RemovalCatalogs>();
        services.TryAddSingleton<ComponentReader>();
        services.TryAddSingleton<ImagePathMatcher>();
        services.TryAddSingleton<ImageFileExtractor>();
        services.TryAddSingleton<FileCopyChecker>();
    }
}
