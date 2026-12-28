using System.Reflection;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Components.Bundles;

/// <summary>Remplace les ensembles d'un preset (<c>components.removeBundles</c>) par les éléments qu'ils contiennent.</summary>
public static class BundleExpansion
{
    /// <summary>
    /// Copie du preset où les éléments des ensembles sont ajoutés aux listes correspondantes, sans doublon ; le preset
    /// lui-même s'il n'en demande aucun. Un identifiant inconnu est ignoré ici et signalé par la validation.
    /// </summary>
    /// <remarks>
    /// Les choix du preset l'emportent : un service dont il règle le démarrage n'est ni supprimé, ni désactivé par un ensemble,
    /// sauf s'il le supprime lui-même ; un motif <c>!</c> conserve ce qu'il désigne. Les valeurs de registre sont à part
    /// (<see cref="RegistryOperations"/>).
    /// </remarks>
    public static Preset Apply(Preset preset, BundleCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var bundles = Resolve(preset.Components?.RemoveBundles, catalog);
        if (bundles.Count == 0)
        {
            return preset;
        }

        var copy = CopyForRemovals(preset);
        foreach (var list in RemovalLists.All.Where(l => l != RemovalList.Services))
        {
            AddMissing(RemovalLists.Of(copy, list), bundles.SelectMany(b => RemovalLists.Of(b, list)));
        }

        AddMissing(copy.Services.Remove, ServicesToRemove(preset.Services, bundles));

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
        return copy;
    }

    /// <summary>
    /// Valeurs de registre des ensembles demandés, à écrire avant tout ce que le preset écrit lui-même, sauf celles que le niveau
    /// laisse de côté et celles qui toucheraient une fonction protégée.
    /// </summary>
    public static IReadOnlyList<RegistryOperation> RegistryOperations(Preset preset, BundleCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var functions = ProtectionCatalog.Default.Resolve(preset.Components?.Protect);
        return SplitRegistry(preset, catalog, null).Written.Where(o => !functions.Any(f => f.Needs(o))).ToList();
    }

    /// <summary>
    /// Valeurs de registre des ensembles demandés, réparties selon le niveau. Celles d'un ensemble que le niveau ampute
    /// (<see cref="IsCut"/>) ne sont pas écrites : elles bloqueraient ce qui reste.
    /// </summary>
    internal static (IReadOnlyList<RegistryOperation> Written, IReadOnlyList<RegistryOperation> Excluded) SplitRegistry(
        Preset preset, BundleCatalog? catalog, ProtectionCatalog? protections)
    {
        var level = preset.Components?.Level ?? RemovalLevel.Unlimited;
        var bundles = Resolve(preset.Components?.RemoveBundles, catalog);
        var functions = EffectiveRemovals.FunctionsOf(level, protections);
        var written = DistinctOperations(bundles.Where(b => !IsCut(b, level))).Where(o => !functions.Any(f => f.Needs(o))).ToList();
        var keys = written.Select(Identity).ToHashSet();
        return (written, DistinctOperations(bundles).Where(o => !keys.Contains(Identity(o))).ToList());
    }

    /// <summary>Nom d'une valeur de registre d'un ensemble, dans les messages et les pages.</summary>
    public static string NameOf(RegistryOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return operation.Kind is RegistryOperationKind.DeleteKey or RegistryOperationKind.CreateKey
            ? operation.Key
            : $"{operation.Key} : {(string.IsNullOrEmpty(operation.Name) ? "(par défaut)" : operation.Name)}";
    }

    /// <summary>
    /// Vrai si le niveau « Natif » laisse en place une partie de l'ensemble. À « Mises à jour conservées », seuls des paquets
    /// restent : ses fichiers et ses services partent, ses valeurs de registre avec eux.
    /// </summary>
    public static bool IsCut(RemovalBundle bundle, RemovalLevel level)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        return level == RemovalLevel.Native
            && RemovalLists.All.Any(l => !EffectiveRemovals.Allows(level, l) && RemovalLists.Of(bundle, l).Any(p => !RemovalPatterns.IsKeep(p)));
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

    /// <summary>Services des ensembles, sans ceux que le preset garde en réglant leur démarrage.</summary>
    private static IEnumerable<string> ServicesToRemove(ServiceOptions? options, IReadOnlyList<RemovalBundle> bundles)
    {
        var removed = RemovalPatterns.Parse(options?.Remove);
        var started = (options?.Changes ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c?.Name))
            .GroupBy(c => c.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Last().StartMode != ServiceStartMode.Disabled && removed.Match(g.Key) is null)
            .Select(g => g.Key)
            .ToList();
        foreach (var pattern in bundles.SelectMany(b => b.RemoveServices).Where(p => !started.Contains(p.Trim(), StringComparer.OrdinalIgnoreCase)))
        {
            yield return pattern;
            foreach (var name in started.Where(n => Wildcard.IsMatch(n, pattern)))
            {
                yield return RemovalPatterns.ToKeep(name);
            }
        }
    }

    private static List<RegistryOperation> DistinctOperations(IEnumerable<RemovalBundle> bundles) =>
        bundles.SelectMany(b => b.Registry)
            .DistinctBy(Identity)
            .ToList();

    private static object Identity(RegistryOperation operation) =>
        (operation.Kind, operation.Key.ToUpperInvariant(), operation.Name?.ToUpperInvariant(), operation.Type, operation.Data);

    private static void AddMissing(List<string> target, IEnumerable<string> items)
    {
        var seen = new HashSet<string>(target.Where(t => t is not null).Select(t => t.Trim()), StringComparer.OrdinalIgnoreCase);
        target.AddRange(items.Where(i => seen.Add(i.Trim())));
    }

    /// <summary>Copie dont les listes de retrait, de services et de pilotes peuvent être changées sans toucher au preset.</summary>
    internal static Preset CopyForRemovals(Preset preset)
    {
        var copy = Copy(preset);
        copy.Components = Copy(preset.Components!);
        copy.Services = Copy(preset.Services ?? new ServiceOptions());
        copy.Drivers = Copy(preset.Drivers ?? new DriverOptions());
        return copy;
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
