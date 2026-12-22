using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Components;

/// <summary>Motif de preset qui désigne un composant protégé du catalogue.</summary>
/// <param name="Pattern">Motif tel qu'écrit dans le preset (espaces de bord retirés).</param>
/// <param name="Entry">Entrée protégée touchée.</param>
public sealed record ProtectedConflict(string Pattern, ComponentCatalogEntry Entry);

/// <summary>
/// Rapprochement entre motifs de preset, entrées de catalogue et éléments listés par DISM (aide à l'interface et contrôles du
/// planificateur). Les motifs suivent la sémantique de l'exécution (voir <c>DismPatternMatcher</c>) : jokers <c>*</c> et
/// <c>?</c> insensibles à la casse, comparés au DisplayName ou au PackageName d'une application, à l'identité ou au nom
/// avant le premier <c>~</c> d'une capacité, au nom d'une fonctionnalité et à l'identité d'un paquet.
/// </summary>
/// <remarks>
/// Un motif « touche » une entrée s'il peut retenir l'un des éléments réels qu'elle décrit, quels que soient la version,
/// l'architecture ou l'éditeur :
/// <list type="number">
/// <item>la partie « nom » du motif (avant le premier <c>_</c> d'un PackageName ou le premier <c>~</c> d'une identité de
/// capacité) est un nom concret couvert par l'entrée (famille comprise : <c>Microsoft.VCLibs.140.00</c> pour
/// <c>Microsoft.VCLibs.*</c>) ;</item>
/// <item>la partie fixe du motif prolonge celle d'une famille de l'entrée et les deux motifs se recoupent
/// (<c>Microsoft.UI.Xaml.3*</c>) ;</item>
/// <item>le motif reconnaît un nom concret de l'entrée (nom sans joker ou exemple), seul ou complété par des suffixes
/// d'identité représentatifs (version, architecture, éditeur Microsoft).</item>
/// </list>
/// Les motifs volontairement larges (<c>*</c>, <c>Microsoft.*</c>, <c>*_8wekyb3d8bbwe</c>, <c>*Store*</c>) touchent donc les
/// composants protégés, tandis que <c>*Weather*</c> ne touche pas la famille <c>Microsoft.VCLibs.*</c>.
/// </remarks>
public static class CatalogMatcher
{
    private static readonly string[] AppxSuffixes = BuildAppxSuffixes();

    private static readonly string[] CapabilitySuffixes = ["~~~~0.0.1.0", "~~~fr-FR~0.0.1.0", "~~~en-US~0.0.1.0"];

    /// <summary>
    /// Motifs utilisables : espaces de bord retirés, entrées vides ignorées, doublons (insensibles à la casse) supprimés ;
    /// <c>!</c> est conservé.
    /// </summary>
    public static IReadOnlyList<string> NormalizePatterns(IEnumerable<string?>? patterns) => RemovalPatterns.Normalize(patterns);

    /// <summary>
    /// Vrai si le motif ne contient aucune lettre ni aucun chiffre fixe (ex. <c>*</c>, <c>*.*</c>, <c>*~*</c>) : il désigne tout.
    /// Faux pour un motif <c>!</c>, qui ne retire rien.
    /// </summary>
    public static bool IsTooBroad(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        return !RemovalPatterns.IsKeep(pattern) && !pattern.Any(char.IsLetterOrDigit);
    }

    /// <summary>
    /// Partie « nom » d'une identité ou d'un motif : avant le premier <c>_</c> (Appx) ou le premier <c>~</c> (capacité) ;
    /// inchangée pour une fonctionnalité ou un paquet.
    /// </summary>
    public static string IdentityName(ComponentKind kind, string identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var value = identity.Trim();
        var separator = Separator(kind);
        if (separator is null)
        {
            return value;
        }

        var index = value.IndexOf(separator.Value, StringComparison.Ordinal);
        return index < 0 ? value : value[..index];
    }

    /// <summary>
    /// Vrai si le motif de preset <paramref name="pattern"/> peut retenir un élément décrit par <paramref name="entry"/> ; faux
    /// pour un motif <c>!</c>, qui ne retire rien.
    /// </summary>
    public static bool Matches(ComponentCatalogEntry entry, string? pattern)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(pattern) || RemovalPatterns.IsKeep(pattern))
        {
            return false;
        }

        var value = pattern.Trim();
        var names = entry.NamePatterns;
        if (entry.Kind == ComponentKind.Package)
        {
            return MatchesPackage(entry, names, value);
        }

        var head = IdentityName(entry.Kind, value);
        if (!Wildcard.HasWildcards(head))
        {
            // Nom concret : il doit être couvert par l'entrée (la suite éventuelle du motif ne change pas le composant).
            return head.Length > 0 && names.Any(n => Wildcard.IsMatch(head, n));
        }

        var headPrefix = PatternOverlap.LiteralPrefix(head);
        foreach (var name in names)
        {
            var namePrefix = PatternOverlap.LiteralPrefix(name);
            if (Wildcard.HasWildcards(name)
                && namePrefix.Length >= 3
                && headPrefix.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase)
                && PatternOverlap.Intersects(head, name))
            {
                return true;
            }
        }

        var suffixes = SuffixesOf(entry.Kind);
        foreach (var concrete in ConcreteNames(entry))
        {
            if (Wildcard.IsMatch(concrete, head) || Wildcard.IsMatch(concrete, value))
            {
                return true;
            }

            if (suffixes.Any(suffix => Wildcard.IsMatch(concrete + suffix, value)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Vrai si une liste de motifs retire l'entrée : un motif la touche et aucun <c>!</c> ne la conserve en entier.</summary>
    public static bool IsRemoved(ComponentCatalogEntry entry, IEnumerable<string?>? patterns) => IsRemoved(entry, RemovalPatterns.Parse(patterns));

    /// <inheritdoc cref="IsRemoved(ComponentCatalogEntry, IEnumerable{string?})"/>
    public static bool IsRemoved(ComponentCatalogEntry entry, RemovalPatterns patterns)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(patterns);
        return patterns.Remove.Any(p => Matches(entry, p)) && !IsKept(entry, patterns);
    }

    /// <summary>
    /// Vrai si les motifs <c>!</c> conservent tout ce que l'entrée décrit (nom, version, architecture et langue quelconques) ;
    /// un motif qui n'en conserve qu'une partie (<c>!Language.Basic~~~fr-FR~*</c>) ne suffit pas.
    /// </summary>
    public static bool IsKept(ComponentCatalogEntry entry, RemovalPatterns patterns)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(patterns);
        var suffixes = SuffixesOf(entry.Kind);
        return patterns.Keep.Count > 0 && entry.NamePatterns.All(name => patterns.Keep.Any(keep =>
            Wildcard.IsMatch(name, keep) || (suffixes.Length > 0 && suffixes.All(suffix => Wildcard.IsMatch(name + suffix, keep)))));
    }

    /// <summary>Entrées qu'une liste de motifs retire.</summary>
    public static IReadOnlyList<TEntry> FindRemovedEntries<TEntry>(IEnumerable<TEntry> entries, IEnumerable<string?>? patterns)
        where TEntry : ComponentCatalogEntry
    {
        ArgumentNullException.ThrowIfNull(entries);
        var set = RemovalPatterns.Parse(patterns);
        return set.IsEmpty ? [] : entries.Where(e => IsRemoved(e, set)).ToList();
    }

    /// <summary>Entrées intégrées d'un type qu'une liste de motifs retire.</summary>
    public static IReadOnlyList<ComponentCatalogEntry> FindRemovedEntries(ComponentKind kind, IEnumerable<string?>? patterns) =>
        FindRemovedEntries(ComponentCatalogs.EntriesFor(kind), patterns);

    /// <summary>Entrées touchées par un motif.</summary>
    public static IReadOnlyList<TEntry> FindEntries<TEntry>(IEnumerable<TEntry> entries, string? pattern)
        where TEntry : ComponentCatalogEntry
    {
        ArgumentNullException.ThrowIfNull(entries);
        return entries.Where(e => Matches(e, pattern)).ToList();
    }

    /// <summary>Entrées intégrées d'un type touchées par un motif.</summary>
    public static IReadOnlyList<ComponentCatalogEntry> FindEntries(ComponentKind kind, string? pattern) =>
        FindEntries(ComponentCatalogs.EntriesFor(kind), pattern);

    /// <summary>
    /// Motifs qui désignent un composant protégé (un résultat par couple motif/entrée, dans l'ordre des motifs puis du
    /// catalogue) ; ceux que conserve un motif <c>!</c> de la liste n'en font pas partie. <paramref name="entries"/> null =
    /// catalogue intégré du type.
    /// </summary>
    public static IReadOnlyList<ProtectedConflict> FindProtectedConflicts(
        ComponentKind kind,
        IEnumerable<string?>? patterns,
        IEnumerable<ComponentCatalogEntry>? entries = null)
    {
        var candidates = (entries ?? ComponentCatalogs.EntriesFor(kind)).Where(e => e.Kind == kind && e.Protected).ToList();
        var result = new List<ProtectedConflict>();
        var set = RemovalPatterns.Parse(patterns);
        candidates.RemoveAll(e => IsKept(e, set));
        foreach (var pattern in set.Remove)
        {
            result.AddRange(candidates.Where(e => Matches(e, pattern)).Select(e => new ProtectedConflict(pattern, e)));
        }

        return result;
    }

    /// <summary>Entrée correspondant à une application listée par DISM (DisplayName ou nom d'identité du PackageName), ou null.</summary>
    public static AppxCatalogEntry? FindEntry(AppxPackageInfo item, AppxCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        var keys = new[] { item.DisplayName, IdentityName(ComponentKind.Appx, item.PackageName ?? string.Empty) };
        return FindByKeys((catalog ?? AppxCatalog.Default).Entries, keys);
    }

    /// <summary>Entrée correspondant à une capacité listée par DISM (nom avant le premier <c>~</c>), ou null.</summary>
    public static CapabilityCatalogEntry? FindEntry(CapabilityInfo item, CapabilityCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        return FindCapability(item.Name, catalog);
    }

    /// <summary>Entrée correspondant à une fonctionnalité listée par DISM (nom exact), ou null.</summary>
    public static FeatureCatalogEntry? FindEntry(FeatureInfo item, FeatureCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        return FindFeature(item.Name, catalog);
    }

    /// <summary>Entrée correspondant à un paquet listé par DISM (identité), ou null.</summary>
    public static PackageCatalogEntry? FindEntry(PackageInfo item, PackageCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        return FindPackage(item.Identity, catalog);
    }

    /// <summary>Entrée d'une application par DisplayName ou PackageName complet, ou null.</summary>
    public static AppxCatalogEntry? FindAppx(string? displayNameOrPackageName, AppxCatalog? catalog = null) =>
        string.IsNullOrWhiteSpace(displayNameOrPackageName)
            ? null
            : FindByKeys((catalog ?? AppxCatalog.Default).Entries, [IdentityName(ComponentKind.Appx, displayNameOrPackageName)]);

    /// <summary>Entrée d'une capacité par identité (ou nom avant le premier <c>~</c>), ou null.</summary>
    public static CapabilityCatalogEntry? FindCapability(string? identity, CapabilityCatalog? catalog = null) =>
        string.IsNullOrWhiteSpace(identity)
            ? null
            : FindByKeys((catalog ?? CapabilityCatalog.Default).Entries, [IdentityName(ComponentKind.Capability, identity)]);

    /// <summary>Entrée d'une fonctionnalité par nom exact, ou null.</summary>
    public static FeatureCatalogEntry? FindFeature(string? featureName, FeatureCatalog? catalog = null) =>
        string.IsNullOrWhiteSpace(featureName) ? null : FindByKeys((catalog ?? FeatureCatalog.Default).Entries, [featureName.Trim()]);

    /// <summary>Entrée d'un paquet par identité complète, ou null.</summary>
    public static PackageCatalogEntry? FindPackage(string? identity, PackageCatalog? catalog = null) =>
        string.IsNullOrWhiteSpace(identity) ? null : FindByKeys((catalog ?? PackageCatalog.Default).Entries, [identity.Trim()]);

    /// <summary>Vrai si un nom concret appartient à l'entrée (validation des exemples du catalogue).</summary>
    internal static bool SampleBelongsTo(ComponentCatalogEntry entry, string sample) =>
        entry.NamePatterns.Any(n => Wildcard.IsMatch(sample, n));

    private static bool MatchesPackage(ComponentCatalogEntry entry, IReadOnlyList<string> names, string pattern)
    {
        if (!Wildcard.HasWildcards(pattern))
        {
            return names.Any(n => Wildcard.IsMatch(pattern, n));
        }

        var patternPrefix = PatternOverlap.LiteralPrefix(pattern);
        foreach (var name in names)
        {
            var namePrefix = PatternOverlap.LiteralPrefix(name);
            if (namePrefix.Length >= 3
                && patternPrefix.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase)
                && PatternOverlap.Intersects(pattern, name))
            {
                return true;
            }
        }

        return ConcreteNames(entry).Any(s => Wildcard.IsMatch(s, pattern));
    }

    private static IEnumerable<string> ConcreteNames(ComponentCatalogEntry entry) =>
        entry.NamePatterns.Where(n => !Wildcard.HasWildcards(n))
            .Concat(entry.Samples.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private static TEntry? FindByKeys<TEntry>(IReadOnlyList<TEntry> entries, IReadOnlyList<string?> keys)
        where TEntry : ComponentCatalogEntry
    {
        var values = keys.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k!.Trim()).ToList();
        if (values.Count == 0)
        {
            return null;
        }

        // Nom exact d'abord, famille (jokers) ensuite : Microsoft.VCLibs.140.00 → appx-framework-vclibs.
        return entries.FirstOrDefault(e => e.NamePatterns.Any(n => !Wildcard.HasWildcards(n) && values.Any(v => v.Equals(n, StringComparison.OrdinalIgnoreCase))))
            ?? entries.FirstOrDefault(e => e.NamePatterns.Any(n => values.Any(v => Wildcard.IsMatch(v, n))));
    }

    private static string[] SuffixesOf(ComponentKind kind) => kind switch
    {
        ComponentKind.Appx => AppxSuffixes,
        ComponentKind.Capability => CapabilitySuffixes,
        _ => [],
    };

    private static char? Separator(ComponentKind kind) => kind switch
    {
        ComponentKind.Appx => '_',
        ComponentKind.Capability => '~',
        _ => null,
    };

    private static string[] BuildAppxSuffixes()
    {
        // Name_Version_Architecture_ResourceId_PublisherId ; éditeurs Microsoft (Store et applications système).
        var result = new List<string>();
        foreach (var publisher in new[] { "8wekyb3d8bbwe", "cw5n1h2txyewy" })
        {
            foreach (var architecture in new[] { "neutral", "x64", "x86", "arm64" })
            {
                result.Add($"_1.0.0.0_{architecture}__{publisher}");
                result.Add($"_1.0.0.0_{architecture}_~_{publisher}");
            }

            result.Add($"_1.0.0.0_neutral_neutral_{publisher}");
        }

        return [.. result];
    }
}
