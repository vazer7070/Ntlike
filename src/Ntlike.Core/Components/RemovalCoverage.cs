using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Components.System;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Components;

/// <summary>Part d'un ensemble que les listes d'un preset retirent déjà.</summary>
public enum BundleCoverage
{
    /// <summary>Rien.</summary>
    None,

    /// <summary>Une partie, ou tout sauf ce qu'un motif <c>!</c> conserve.</summary>
    Partial,

    /// <summary>Tout.</summary>
    Full,
}

/// <summary>
/// Effet des listes de retrait, pour l'interface et la ligne de commande : ensembles et entrées de catalogue couverts, éléments
/// d'un inventaire qui seront retirés. Mêmes comparaisons qu'à l'exécution.
/// </summary>
public static class RemovalCoverage
{
    /// <summary>
    /// Part de l'ensemble que retire le preset : tout s'il est demandé (<c>removeBundles</c>) sans rien conserver, sinon d'après
    /// les motifs des listes. Les réglages de registre ne comptent pas.
    /// </summary>
    public static BundleCoverage Of(RemovalBundle bundle, Preset preset, BundleCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(preset);
        var expanded = EffectiveRemovals.Of(preset, catalog).Preset;
        var total = 0;
        var covered = 0;
        var kept = false;
        foreach (var list in RemovalLists.All)
        {
            var set = RemovalPatterns.Parse(RemovalLists.Of(expanded, list));
            foreach (var item in RemovalLists.Of(bundle, list))
            {
                total++;
                covered += set.Remove.Any(p => PatternOverlap.Covers(p, item)) ? 1 : 0;
                kept |= set.Keep.Any(k => PatternOverlap.Intersects(k, item));
            }
        }

        var services = RemovalPatterns.Parse(expanded.Services?.Remove);
        foreach (var name in bundle.DisableServices)
        {
            total++;
            var disabled = expanded.Services?.Changes.Any(c =>
                c?.StartMode == ServiceStartMode.Disabled && string.Equals(c.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase)) == true;
            covered += disabled || services.Match(name) is not null ? 1 : 0;
        }

        return covered == 0 ? BundleCoverage.None
            : covered == total && !kept ? BundleCoverage.Full
            : BundleCoverage.Partial;
    }

    /// <summary>
    /// Une protection garde l'essentiel de l'ensemble (<c>printing</c> retiré et protégé) : ce que sa description annonce n'arrive pas. Un élément
    /// commun à une autre fonction n'y suffit pas.
    /// </summary>
    internal static bool IsProtected(RemovalBundle bundle, Preset preset)
    {
        var (total, kept) = (0, 0);
        foreach (var list in RemovalLists.All)
        {
            IReadOnlyList<string> items = list == RemovalList.Services ? [.. RemovalLists.Of(bundle, list), .. bundle.DisableServices] : RemovalLists.Of(bundle, list);
            var patterns = EffectiveRemovals.PatternsOf(preset, list);
            total += items.Count;
            kept += items.Count(i => patterns.Any(p => PatternOverlap.Intersects(p.Pattern, i)));
        }

        return kept > 0 && kept * 2 >= total;
    }

    /// <summary>Ensembles dont le preset retire une partie ou la totalité.</summary>
    public static IReadOnlyList<(RemovalBundle Bundle, BundleCoverage Coverage)> Bundles(Preset preset, BundleCatalog? catalog = null) =>
        (catalog ?? BundleCatalog.Default).Entries
            .Select(b => (Bundle: b, Coverage: Of(b, preset, catalog)))
            .Where(b => b.Coverage != BundleCoverage.None)
            .ToList();

    /// <summary>Entrées des catalogues que retire le preset, ensembles compris.</summary>
    public static IReadOnlyList<ComponentCatalogEntry> CatalogEntries(Preset preset, BundleCatalog? catalog = null)
    {
        var expanded = EffectiveRemovals.Of(preset, catalog).Preset;
        return Enum.GetValues<ComponentKind>()
            .SelectMany(kind => CatalogMatcher.FindRemovedEntries(kind, RemovalLists.Of(expanded, RemovalLists.For(kind))))
            .ToList();
    }

    /// <summary>Services que retirent les motifs de <c>services.remove</c>.</summary>
    public static IReadOnlyList<ImageServiceInfo> Services(IEnumerable<ImageServiceInfo> items, IEnumerable<string?>? patterns) =>
        Removed(items, patterns, s => [s.Name]);

    /// <summary>Tâches que désignent les motifs de <c>removeTasks</c> ou de <c>disableTasks</c>.</summary>
    public static IReadOnlyList<ImageTaskInfo> Tasks(IEnumerable<ImageTaskInfo> items, IEnumerable<string?>? patterns) =>
        Removed(items, patterns, t => CriticalContent.NamesOf(RemovalList.Tasks, t.Path));

    /// <summary>Applications système que retirent les motifs de <c>removeSystemApps</c> (dossier, famille, nom complet ou identité).</summary>
    public static IReadOnlyList<ImageSystemAppInfo> SystemApps(IEnumerable<ImageSystemAppInfo> items, IEnumerable<string?>? patterns) =>
        Removed(items, patterns, a => [a.FolderName, .. SystemAppNames(a.PackageFullName)]);

    /// <summary>Paquets que retirent les motifs de <c>removePackages</c>.</summary>
    public static IReadOnlyList<ImageCbsPackageInfo> Packages(IEnumerable<ImageCbsPackageInfo> items, IEnumerable<string?>? patterns) =>
        Removed(items, patterns, p => [p.Identity]);

    /// <summary>Pilotes fournis avec Windows que retirent les motifs de <c>removeInboxDrivers</c>.</summary>
    public static IReadOnlyList<ImageDriverInfo> InboxDrivers(IEnumerable<ImageDriverInfo> items, IEnumerable<string?>? patterns) =>
        Removed(items.Where(d => d.IsInbox), patterns, d => [d.InfName]);

    /// <summary>Pilotes tiers que retirent les motifs de <c>removeDrivers</c>.</summary>
    public static IReadOnlyList<ImageDriverInfo> Drivers(IEnumerable<ImageDriverInfo> items, IEnumerable<string?>? patterns) =>
        Removed(items.Where(d => !d.IsInbox), patterns, d => [d.PublishedName, d.InfName]);

    /// <summary>Éléments d'une liste quelconque que retirent des motifs, d'après leurs noms.</summary>
    public static IReadOnlyList<T> Removed<T>(IEnumerable<T> items, IEnumerable<string?>? patterns, Func<T, string?[]> names)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(names);
        var set = RemovalPatterns.Parse(patterns);
        return set.IsEmpty ? [] : items.Where(i => set.Match(names(i)) is not null).ToList();
    }

    private static string[] SystemAppNames(string? packageFullName)
    {
        // Nom complet : identité_version_architecture_ressource_éditeur ; famille : identité_éditeur.
        var fields = packageFullName?.Split('_') ?? [];
        return fields.Length < 2 ? [] : [packageFullName!, $"{fields[0]}_{fields[^1]}", fields[0]];
    }
}
