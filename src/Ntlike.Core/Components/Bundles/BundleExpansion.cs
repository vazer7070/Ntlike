using System.Reflection;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Components.Bundles;

/// <summary>Remplace les ensembles d'un preset (<c>components.removeBundles</c>) par les éléments qu'ils contiennent.</summary>
public static class BundleExpansion
{
    /// <summary>
    /// Copie du preset où les éléments des ensembles sont ajoutés aux listes correspondantes, sans doublon ; le preset
    /// lui-même s'il n'en demande aucun. Un identifiant inconnu est ignoré ici et signalé par la validation.
    /// </summary>
    /// <remarks>
    /// Les services à désactiver rejoignent <c>services.changes</c>, sauf ceux que le preset règle déjà ou conserve (<c>!</c> dans
    /// <c>services.remove</c>). Les opérations de registre passent avant celles du preset, qui gardent le dernier mot.
    /// </remarks>
    public static Preset Apply(Preset preset, BundleCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var bundles = Resolve(preset.Components?.RemoveBundles, catalog);
        if (bundles.Count == 0)
        {
            return preset;
        }

        var copy = Copy(preset);
        copy.Components = Copy(preset.Components!);
        copy.Services = Copy(preset.Services ?? new ServiceOptions());
        copy.Registry = Copy(preset.Registry ?? new RegistryOptions());
        copy.Drivers = Copy(preset.Drivers ?? new DriverOptions());
        foreach (var list in RemovalLists.All)
        {
            AddMissing(RemovalLists.Of(copy, list), bundles.SelectMany(b => RemovalLists.Of(b, list)));
        }

        var configured = new HashSet<string>(copy.Services.Changes.Select(c => c?.Name?.Trim() ?? string.Empty), StringComparer.OrdinalIgnoreCase);
        var services = RemovalPatterns.Parse(copy.Services.Remove);
        foreach (var name in bundles.SelectMany(b => b.DisableServices))
        {
            if (!services.IsKept(name) && configured.Add(name))
            {
                copy.Services.Changes.Add(new ServiceChange { Name = name, StartMode = ServiceStartMode.Disabled });
            }
        }

        copy.Components.UnhidePackages |= bundles.Any(b => b.UnhidePackages);
        copy.Registry.Operations.InsertRange(0, DistinctOperations(bundles));
        return copy;
    }

    /// <summary>
    /// Ensembles demandés et ceux qu'ils entraînent (<see cref="RemovalBundle.Requires"/>), chacun une fois, dans l'ordre ;
    /// identifiants inconnus ignorés.
    /// </summary>
    public static IReadOnlyList<RemovalBundle> Resolve(IEnumerable<string?>? ids, BundleCatalog? catalog = null)
    {
        var source = catalog ?? BundleCatalog.Default;
        var result = new List<RemovalBundle>();
        void Add(string? id)
        {
            if (source.Find(id) is { } bundle && !result.Contains(bundle))
            {
                result.Add(bundle);
                bundle.Requires.ForEach(Add);
            }
        }

        foreach (var id in ids ?? [])
        {
            Add(id);
        }

        return result;
    }

    /// <summary>
    /// Contenu complet d'un ensemble, avec celui des ensembles qu'il entraîne : même identité, listes réunies sans doublon.
    /// </summary>
    public static RemovalBundle Contents(RemovalBundle bundle, BundleCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        var all = Resolve(bundle.Requires, catalog).Where(b => b != bundle).Prepend(bundle).ToList();
        List<string> Merge(Func<RemovalBundle, List<string>> list) => all.SelectMany(list).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var result = Copy(bundle);
        result.RemoveAppx = Merge(b => b.RemoveAppx);
        result.RemoveSystemApps = Merge(b => b.RemoveSystemApps);
        result.RemoveCapabilities = Merge(b => b.RemoveCapabilities);
        result.DisableFeatures = Merge(b => b.DisableFeatures);
        result.RemovePackages = Merge(b => b.RemovePackages);
        result.RemovePaths = Merge(b => b.RemovePaths);
        result.RemoveTasks = Merge(b => b.RemoveTasks);
        result.DisableTasks = Merge(b => b.DisableTasks);
        result.RemoveServices = Merge(b => b.RemoveServices);
        result.DisableServices = Merge(b => b.DisableServices);
        result.Registry = DistinctOperations(all);
        return result;
    }

    /// <summary>Vrai si un motif d'une liste vient d'un ensemble demandé par le preset (et non de l'utilisateur).</summary>
    internal static bool IsFromBundle(Preset preset, RemovalList list, string? pattern) =>
        pattern is not null
        && Resolve(preset.Components?.RemoveBundles).Any(b => RemovalLists.Of(b, list).Contains(pattern.Trim(), StringComparer.OrdinalIgnoreCase));

    private static List<RegistryOperation> DistinctOperations(IEnumerable<RemovalBundle> bundles) =>
        bundles.SelectMany(b => b.Registry)
            .DistinctBy(o => (o.Kind, o.Key.ToUpperInvariant(), o.Name?.ToUpperInvariant(), o.Type, o.Data))
            .ToList();

    private static void AddMissing(List<string> target, IEnumerable<string> items)
    {
        var seen = new HashSet<string>(target.Where(t => t is not null).Select(t => t.Trim()), StringComparer.OrdinalIgnoreCase);
        target.AddRange(items.Where(i => seen.Add(i.Trim())));
    }

    /// <summary>Copie superficielle dont les listes sont distinctes de celles de l'original.</summary>
    private static T Copy<T>(T source)
        where T : class, new()
    {
        var copy = new T();
        foreach (var property in typeof(T).GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(p => p.CanRead && p.CanWrite))
        {
            var value = property.GetValue(source);
            if (value is not null && property.PropertyType is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(List<>))
            {
                value = Activator.CreateInstance(type, value);
            }

            property.SetValue(copy, value);
        }

        return copy;
    }
}
