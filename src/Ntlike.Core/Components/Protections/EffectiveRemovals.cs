using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Components.Protections;

/// <summary>Élément qu'un retrait du preset aurait pris à une fonction protégée.</summary>
/// <param name="Function">Fonction protégée par le preset.</param>
/// <param name="List">Liste d'où vient le retrait.</param>
/// <param name="Name">Élément conservé (nom, ou motif si seul le contenu de l'image dit ce qu'il désigne).</param>
/// <param name="Removal">Motif du retrait.</param>
public sealed record KeptRemoval(ProtectedFunction Function, RemovalList List, string Name, string Removal)
{
    /// <summary>Vrai pour une option du preset (réduction du magasin…), sans motif à comparer à l'image.</summary>
    internal bool IsOption => Removal is EffectiveRemovals.TrimOption or EffectiveRemovals.UnhideOption;
}

/// <summary>Retrait que le niveau choisi laisse de côté.</summary>
/// <param name="List">Liste, ou null pour une option (<paramref name="Name"/> est alors son nom en français) et une valeur de registre d'un ensemble.</param>
/// <param name="Name">Élément laissé en place, ou motif du retrait.</param>
/// <param name="Removal">Motif du retrait, ou null pour une option ou une valeur de registre.</param>
public sealed record ExcludedRemoval(RemovalList? List, string Name, string? Removal = null);

/// <summary>
/// Retraits réellement faits par un preset : ensembles remplacés par leur contenu, retraits au-delà du niveau choisi écartés,
/// éléments des fonctions protégées conservés. Le plan, la validation, les pages et la ligne de commande lisent tous ce résultat.
/// </summary>
/// <remarks>
/// Un motif entièrement conservé devient une entrée vide, à la même place : les chemins <c>components.removeAppx[3]</c> restent
/// justes. Les autres reçoivent des motifs <c>!</c>. Appliquer le résultat une seconde fois ne change rien.
/// </remarks>
public sealed class EffectiveRemovals
{
    /// <summary>Nom de l'option <c>components.trimComponentStore</c> dans <see cref="KeptRemoval.Removal"/> et <see cref="ExcludedRemoval.Name"/>.</summary>
    public const string TrimOption = "réduction du magasin de composants";

    /// <summary>Nom de l'option <c>components.unhidePackages</c>.</summary>
    public const string UnhideOption = "paquets masqués rendus supprimables";

    /// <summary>Nom du retrait des anciennes versions d'applications (<c>components.cleanApps</c>) : au niveau « Natif », seule la fusion des fichiers, que DISM fait, reste.</summary>
    public const string OldAppsOption = "anciennes versions d'applications";

    private static readonly RemovalList[] NativeLists = [RemovalList.Appx, RemovalList.Capabilities, RemovalList.Features, RemovalList.Drivers, RemovalList.DisabledTasks];

    private static readonly RemovalList[] KeepUpdatesLists = [.. NativeLists, RemovalList.Paths, RemovalList.SystemApps, RemovalList.Tasks, RemovalList.Services];

    private EffectiveRemovals(Preset preset, IReadOnlyList<ProtectedFunction> functions)
    {
        Preset = preset;
        Functions = functions;
    }

    /// <summary>Copie du preset avec les retraits réellement faits, ou le preset lui-même si rien ne change.</summary>
    public Preset Preset { get; private set; }

    /// <summary>Fonctions protégées, avec tout ce qu'il leur faut.</summary>
    public IReadOnlyList<ProtectedFunction> Functions { get; }

    /// <summary>Éléments conservés pour une fonction protégée.</summary>
    public IReadOnlyList<KeptRemoval> Kept { get; private set; } = [];

    /// <summary>Retraits au-delà du niveau choisi.</summary>
    public IReadOnlyList<ExcludedRemoval> Excluded { get; private set; } = [];

    /// <summary>Services d'une fonction protégée que l'utilisateur désactive lui-même : son choix est gardé.</summary>
    public IReadOnlyList<(ProtectedFunction Function, int Index, string Service)> Disabled { get; private set; } = [];

    /// <summary>Nom affiché d'un niveau.</summary>
    public static string LabelOf(RemovalLevel level) => level switch
    {
        RemovalLevel.Native => "Natif",
        RemovalLevel.KeepUpdates => "Mises à jour conservées",
        _ => "Sans limite",
    };

    /// <summary>Listes auxquelles un niveau donne accès.</summary>
    public static bool Allows(RemovalLevel level, RemovalList list) => level switch
    {
        RemovalLevel.Native => NativeLists.Contains(list),
        RemovalLevel.KeepUpdates => KeepUpdatesLists.Contains(list),
        _ => true,
    };

    /// <summary>Vrai si le niveau laisse retirer les anciennes versions d'applications, ce que DISM ne sait pas faire.</summary>
    public static bool AllowsOldApps(RemovalLevel level) => level != RemovalLevel.Native;

    /// <summary>
    /// Fonctions que le niveau conserve : à « Mises à jour conservées », la maintenance et Windows Update, avec leurs seules
    /// listes. Le reste de ce dont Windows Update se sert (partages, pare-feu…) reste supprimable.
    /// </summary>
    internal static IReadOnlyList<ProtectedFunction> FunctionsOf(RemovalLevel level, ProtectionCatalog? protections = null)
    {
        var source = protections ?? ProtectionCatalog.Default;
        return level == RemovalLevel.KeepUpdates
            ? new[] { ProtectionCatalog.Servicing, ProtectionCatalog.WindowsUpdate }.Select(source.Find).OfType<ProtectedFunction>().ToList()
            : [];
    }

    /// <summary>Retraits du preset, contenu des ensembles compris.</summary>
    /// <param name="preset">Preset.</param>
    /// <param name="bundles">Ensembles, ou null pour ceux de NTLike.</param>
    /// <param name="protections">Fonctions, ou null pour celles de NTLike.</param>
    /// <param name="services">
    /// Services de l'image, si elle est connue : ceux dont dépendent les services protégés et leurs fichiers sont alors conservés ici
    /// comme ils le seront à la construction.
    /// </param>
    public static EffectiveRemovals Of(Preset preset, BundleCatalog? bundles = null, ProtectionCatalog? protections = null, ServiceNeeds? services = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var own = Names(preset.Services?.Changes);
        return Guard(BundleExpansion.Apply(preset, bundles), protections, own, BundleExpansion.Resolve(preset.Components?.RemoveBundles, bundles), services?.Without(preset));
    }

    /// <summary>Retraits écrits dans le preset, sans ceux des ensembles.</summary>
    public static EffectiveRemovals WithoutBundles(Preset preset, ProtectionCatalog? protections = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return Guard(preset, protections, Names(preset.Services?.Changes), [], null);
    }

    /// <summary>
    /// Motifs qu'une fonction protégée ou le niveau gardent dans une liste, avec le nom de la fonction : les actions les reçoivent pour dire ce qu'elles conservent.
    /// </summary>
    public static IReadOnlyList<ProtectedPattern> PatternsOf(Preset preset, RemovalList list, ProtectionCatalog? protections = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return (protections ?? ProtectionCatalog.Default).Resolve(preset.Components?.Protect)
            .Concat(FunctionsOf(preset.Components?.Level ?? RemovalLevel.Unlimited, protections))
            .SelectMany(f => Expand(list, f.Of(list)).Select(p => new ProtectedPattern(f.Purpose, p)))
            .Distinct()
            .ToList();
    }

    private static EffectiveRemovals Guard(
        Preset preset, ProtectionCatalog? catalog, HashSet<string> ownChanges, IReadOnlyList<RemovalBundle> bundles, ServiceNeeds? services)
    {
        var source = catalog ?? ProtectionCatalog.Default;
        var described = source.Resolve(preset.Components?.Protect);
        var functions = Complete(described);
        var level = preset.Components?.Level ?? RemovalLevel.Unlimited;
        var result = new EffectiveRemovals(preset, functions);
        if (preset.Components is null || (functions.Count == 0 && level == RemovalLevel.Unlimited))
        {
            return result;
        }

        var copy = BundleExpansion.CopyForRemovals(preset);
        var kept = new List<KeptRemoval>();
        var excluded = new List<ExcludedRemoval>();
        var levelFunctions = FunctionsOf(level, source);
        var levelNeeds = Complete(levelFunctions);
        foreach (var list in RemovalLists.All)
        {
            var patterns = RemovalLists.Of(copy, list);
            if (!Allows(level, list))
            {
                for (var i = 0; i < patterns.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(patterns[i]) && !RemovalPatterns.IsKeep(patterns[i]))
                    {
                        excluded.Add(new ExcludedRemoval(list, patterns[i].Trim(), patterns[i].Trim()));
                        patterns[i] = string.Empty;
                    }
                }

                continue;
            }

            foreach (var function in levelNeeds)
            {
                excluded.AddRange(Protect(patterns, list, function).Select(k => new ExcludedRemoval(list, k.Name, k.Removal)));
            }

            foreach (var function in functions)
            {
                kept.AddRange(Protect(RemovalLists.Of(preset, list), patterns, list, function));
            }
        }

        if (bundles.Count > 0)
        {
            excluded.AddRange(BundleExpansion.SplitRegistry(preset, new BundleCatalog(bundles), source).Excluded.Select(o => new ExcludedRemoval(null, BundleExpansion.NameOf(o))));
            ExcludeServiceChanges(copy, level, levelFunctions, bundles, ownChanges, excluded);
        }

        ApplyOptions(copy, level, functions, kept, excluded);

        // Le mode de démarrage est écrit d'après le catalogue seul : la chaîne de l'image n'y change rien.
        result.Disabled = ApplyServiceChanges(copy, described, kept, ownChanges);
        result.Preset = copy;
        result.Kept = kept.DistinctBy(k => (k.Function.Id, k.List, k.Name.ToUpperInvariant())).ToList();
        result.Excluded = excluded.DistinctBy(e => (e.List, e.Name)).ToList();
        return result;

        IReadOnlyList<ProtectedFunction> Complete(IReadOnlyList<ProtectedFunction> all) => services is null ? all : [.. all.Select(services.Complete)];
    }

    private static List<KeptRemoval> Protect(List<string> patterns, RemovalList list, ProtectedFunction function) =>
        Protect([.. patterns], patterns, list, function);

    /// <summary>
    /// Conserve dans <paramref name="patterns"/> ce dont la fonction a besoin. <paramref name="requested"/> est la liste d'origine :
    /// un retrait déjà écarté pour une autre fonction est aussi signalé pour celle-ci.
    /// </summary>
    private static List<KeptRemoval> Protect(IReadOnlyList<string> requested, List<string> patterns, RemovalList list, ProtectedFunction function)
    {
        var result = new List<KeptRemoval>();
        var needed = Expand(list, function.Of(list)).ToList();
        var folders = list == RemovalList.Paths ? function.Folders : [];
        if (needed.Count + folders.Count == 0)
        {
            return result;
        }

        var user = RemovalPatterns.Parse(requested).Keep;
        var added = new List<string>();
        for (var i = 0; i < requested.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(requested[i]) || RemovalPatterns.IsKeep(requested[i]))
            {
                continue;
            }

            var removal = Normalize(list, requested[i]);
            foreach (var item in needed)
            {
                if (Covers(list, item, removal))
                {
                    patterns[i] = string.Empty;
                    Report(removal, removal);
                }
                else if (Overlap(list, item, removal))
                {
                    added.Add(RemovalPatterns.ToKeep(item));
                    if (IsNamed(list, item, removal))
                    {
                        Report(item, removal);
                    }
                }
            }

            foreach (var folder in folders.Where(f => ProtectedPaths.TakesFolder(removal, f)))
            {
                patterns[i] = string.Empty;
                Report(folder, removal);
            }
        }

        patterns.AddRange(added.Distinct(StringComparer.OrdinalIgnoreCase).Where(a => !patterns.Contains(a, StringComparer.OrdinalIgnoreCase)));
        return result;

        void Report(string name, string removal)
        {
            // Déjà conservé par l'utilisateur : la protection n'y change rien.
            if (!user.Any(k => Covers(list, Normalize(list, k), name)))
            {
                result.Add(new KeptRemoval(function, list, Display(name), removal));
            }
        }
    }

    private static void ApplyOptions(
        Preset copy, RemovalLevel level, IReadOnlyList<ProtectedFunction> functions, List<KeptRemoval> kept, List<ExcludedRemoval> excluded)
    {
        var options = copy.Components!;
        if (options.CleanApps && !AllowsOldApps(level))
        {
            excluded.Add(new ExcludedRemoval(null, OldAppsOption));
        }

        foreach (var (isSet, name, clear) in new (bool, string, Action)[]
        {
            (options.TrimComponentStore, TrimOption, () => options.TrimComponentStore = false),
            (options.UnhidePackages, UnhideOption, () => options.UnhidePackages = false),
        })
        {
            if (!isSet)
            {
                continue;
            }

            if (level != RemovalLevel.Unlimited)
            {
                excluded.Add(new ExcludedRemoval(null, name));
                clear();
                continue;
            }

            foreach (var function in functions.Where(f => f.ComponentStore))
            {
                kept.Add(new KeptRemoval(function, RemovalList.Packages, name == TrimOption ? "magasin de composants" : "protection des paquets", name));
                clear();
            }
        }
    }

    /// <summary>Un service que seuls des ensembles amputés par le niveau désactivent garde son mode de démarrage.</summary>
    private static void ExcludeServiceChanges(
        Preset copy, RemovalLevel level, IReadOnlyList<ProtectedFunction> functions, IReadOnlyList<RemovalBundle> bundles, HashSet<string> own, List<ExcludedRemoval> excluded)
    {
        var whole = bundles.Where(b => !BundleExpansion.IsCut(b, level)).SelectMany(b => b.DisableServices).ToHashSet(StringComparer.OrdinalIgnoreCase);
        copy.Services!.Changes.RemoveAll(change =>
        {
            var name = change?.Name?.Trim() ?? string.Empty;
            if (own.Contains(name) || (whole.Contains(name) && !functions.Any(f => f.Needs(RemovalList.Services, name))))
            {
                return false;
            }

            excluded.Add(new ExcludedRemoval(RemovalList.Services, name, name));
            return true;
        });
    }

    /// <summary>Un service désactivé par un ensemble garde son mode de démarrage ; le choix de l'utilisateur est gardé et signalé.</summary>
    private static List<(ProtectedFunction Function, int Index, string Service)> ApplyServiceChanges(
        Preset copy, IReadOnlyList<ProtectedFunction> functions, List<KeptRemoval> kept, HashSet<string> own)
    {
        var disabled = new List<(ProtectedFunction, int, string)>();
        var changes = copy.Services!.Changes;
        for (var i = changes.Count - 1; i >= 0; i--)
        {
            if (changes[i] is not { StartMode: ServiceStartMode.Disabled, Name: { } raw } || string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var name = raw.Trim();
            var needing = functions.Where(f => f.Needs(RemovalList.Services, name)).ToList();
            if (needing.Count == 0)
            {
                continue;
            }

            if (own.Contains(name))
            {
                disabled.AddRange(needing.Select(f => (f, i, name)));
                continue;
            }

            kept.AddRange(needing.Select(f => new KeptRemoval(f, RemovalList.Services, name, name)));
            changes.RemoveAt(i);
        }

        return disabled;
    }

    private static HashSet<string> Names(IEnumerable<ServiceChange?>? changes) =>
        new((changes ?? []).Select(c => c?.Name?.Trim() ?? string.Empty), StringComparer.OrdinalIgnoreCase);

    /// <summary>Motifs comparés aux noms de la liste : une application système est aussi désignée par sa seule identité.</summary>
    private static IEnumerable<string> Expand(RemovalList list, IReadOnlyList<string> items) =>
        list == RemovalList.SystemApps
            ? items.SelectMany(i => i.EndsWith("_*", StringComparison.Ordinal) ? new[] { i, i[..^2] } : [i])
            : items;

    private static string Normalize(RemovalList list, string pattern)
    {
        var value = RemovalPatterns.Bare(pattern);
        return list switch
        {
            RemovalList.Tasks or RemovalList.DisabledTasks when !value.StartsWith('\\') && !value.StartsWith('*') => '\\' + value,
            RemovalList.Paths => ImagePathGuard.Check(value).RelativePath ?? value,
            _ => value,
        };
    }

    private static bool Covers(RemovalList list, string needed, string removal) =>
        list == RemovalList.Paths ? ProtectedPaths.IsInside(removal, needed) : PatternOverlap.Covers(needed, removal);

    private static bool Overlap(RemovalList list, string needed, string removal) =>
        list == RemovalList.Paths ? ProtectedPaths.Overlap(removal, needed) : PatternOverlap.Intersects(needed, removal);

    /// <summary>
    /// Vrai si le recoupement de deux motifs est certain : l'un des deux, sans ses jokers, est désigné par l'autre. <c>*Weather*</c> et
    /// <c>Microsoft.VCLibs.*</c> se recoupent en théorie seulement.
    /// </summary>
    private static bool IsNamed(RemovalList list, string needed, string removal) =>
        list == RemovalList.Paths || Wildcard.IsMatch(Concrete(needed), removal) || Wildcard.IsMatch(Concrete(removal), needed);

    private static string Concrete(string pattern) => pattern.Replace("*", string.Empty, StringComparison.Ordinal);

    /// <summary>Nom court d'un motif : sans le joker final qui ne sépare qu'une version ou un éditeur.</summary>
    private static string Display(string pattern) =>
        pattern.TrimEnd('*') is { Length: > 0 } text && !Wildcard.HasWildcards(text) ? text.TrimEnd('_', '~', '.', '-', '\\') : pattern;
}

/// <summary>Motif protégé et fonction à laquelle il est nécessaire, transmis aux actions de retrait.</summary>
/// <param name="Purpose">Fonction, avec son article (« l'impression »).</param>
/// <param name="Pattern">Motif, sans <c>!</c>.</param>
public sealed record ProtectedPattern(string Purpose, string Pattern);
