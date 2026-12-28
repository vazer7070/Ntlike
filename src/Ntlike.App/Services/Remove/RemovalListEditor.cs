using System.Collections;
using Ntlike.Core.Components;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Remove;

/// <summary>Sort d'un élément de l'image d'après les listes de retrait du preset.</summary>
public enum RemovalState
{
    /// <summary>Aucun motif ne le vise.</summary>
    None,

    /// <summary>Une partie seulement est retirée.</summary>
    Partial,

    Removed,

    /// <summary>Protégé par un motif <c>!</c>.</summary>
    Kept,
}

/// <summary>Sort d'un élément et motif (ou ensemble) qui en décide.</summary>
/// <param name="Pattern">Motif du preset, sans <c>!</c> ; null si la décision vient d'un ensemble.</param>
/// <param name="Bundle">Nom de l'ensemble, ou null.</param>
/// <param name="Reason">Pourquoi un retrait demandé n'est pas fait (<see cref="RemovalOutcome"/>), ou null.</param>
public readonly record struct RemovalVerdict(RemovalState State, string? Pattern = null, string? Bundle = null, string? Reason = null)
{
    /// <summary>Vrai si le preset demande ce retrait, fait ou non.</summary>
    public bool IsAsked => State == RemovalState.Removed || Reason is not null;
}

/// <summary>Plus petit élément reconnu par les motifs : un paquet, une tâche, une application.</summary>
/// <param name="Name">Motif qui désigne cet élément seul.</param>
/// <param name="Matches">Vrai si un motif (sans <c>!</c>) le désigne.</param>
public sealed record RemovalUnit(string Name, Func<string, bool> Matches)
{
    /// <summary>Noms comparés aux motifs à jokers, ou null si <see cref="Matches"/> suit une autre règle.</summary>
    internal IReadOnlyList<string>? Names { get; init; }
}

/// <summary>Ligne d'une page : ce qu'elle représente et les motifs écrits pour la retirer.</summary>
/// <param name="Patterns">Motifs écrits dans le preset quand la ligne est retirée ou conservée.</param>
/// <param name="Units">Éléments couverts par la ligne (un dossier de tâches en couvre plusieurs).</param>
public sealed record RemovalTarget(IReadOnlyList<string> Patterns, IReadOnlyList<RemovalUnit> Units);

/// <summary>Motifs fournis par un ensemble coché.</summary>
public sealed record BundlePatterns(string Bundle, IReadOnlyList<string> Patterns);

/// <summary>Motifs d'une liste du preset et des ensembles cochés, prêts à être comparés.</summary>
public sealed class RemovalRules
{
    public RemovalRules(IEnumerable<string> own, IEnumerable<BundlePatterns> bundles)
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(bundles);
        foreach (var (pattern, bundle) in own.Select(p => (p, (string?)null))
                     .Concat(bundles.SelectMany(b => b.Patterns.Select(p => (p, (string?)b.Bundle)))))
        {
            if (!string.IsNullOrWhiteSpace(pattern) && RemovalPatterns.Bare(pattern) is { Length: > 0 } body)
            {
                (RemovalPatterns.IsKeep(pattern) ? Kept : Removed).Add(body, bundle);
            }
        }
    }

    internal RuleList Kept { get; } = new();

    internal RuleList Removed { get; } = new();

    /// <summary>Motifs de même effet, dans l'ordre du preset puis des ensembles.</summary>
    internal sealed class RuleList : IReadOnlyCollection<(string Pattern, string? Bundle)>
    {
        private readonly List<(string Pattern, string? Bundle)> _rules = [];
        private readonly WildcardIndex _index = new();

        public int Count => _rules.Count;

        public IEnumerator<(string Pattern, string? Bundle)> GetEnumerator() => _rules.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public void Add(string pattern, string? bundle)
        {
            _rules.Add((pattern, bundle));
            _index.Add(pattern);
        }

        /// <summary>Premier motif qui désigne l'élément, ou null.</summary>
        public (string Pattern, string? Bundle)? Find(RemovalUnit unit)
        {
            var first = -1;
            if (unit.Names is { } names)
            {
                foreach (var name in names)
                {
                    var rank = _index.FirstMatch(name);
                    first = rank >= 0 && (first < 0 || rank < first) ? rank : first;
                }
            }
            else
            {
                first = _rules.FindIndex(r => unit.Matches(r.Pattern));
            }

            return first < 0 ? null : _rules[first];
        }
    }
}

/// <summary>
/// Lecture et modification d'une liste de retrait. Un motif précédé de <c>!</c> conserve ce qu'il désigne, quelle que soit sa
/// position, y compris face à un ensemble.
/// </summary>
public static class RemovalListEditor
{
    /// <summary>Unité dont les noms sont comparés aux motifs à jokers.</summary>
    public static RemovalUnit Unit(string name, params string?[] names)
    {
        var all = names.Prepend(name).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new RemovalUnit(name, pattern => Array.Exists(all, n => Wildcard.IsMatch(n, pattern))) { Names = all };
    }

    /// <summary>Sort d'un élément.</summary>
    public static RemovalVerdict Evaluate(RemovalUnit unit, RemovalRules rules)
    {
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Kept.Find(unit) is { } kept)
        {
            return new RemovalVerdict(RemovalState.Kept, kept.Bundle is null ? kept.Pattern : null, kept.Bundle);
        }

        return rules.Removed.Find(unit) is { } removed
            ? new RemovalVerdict(RemovalState.Removed, removed.Bundle is null ? removed.Pattern : null, removed.Bundle)
            : default;
    }

    /// <summary>Sort d'une ligne : celui de ses éléments s'ils ont tous le même, sinon <see cref="RemovalState.Partial"/>.</summary>
    public static RemovalVerdict Evaluate(RemovalTarget target, RemovalRules rules)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Units.Count == 0)
        {
            return default;
        }

        RemovalVerdict first = default, removed = default;
        var removedCount = 0;
        var keptCount = 0;
        for (var i = 0; i < target.Units.Count; i++)
        {
            var verdict = Evaluate(target.Units[i], rules);
            if (i == 0)
            {
                first = verdict;
            }

            if (verdict.State == RemovalState.Removed)
            {
                removed = removedCount++ == 0 ? verdict : removed;
            }
            else if (verdict.State == RemovalState.Kept)
            {
                keptCount++;
            }
        }

        if (removedCount == target.Units.Count || keptCount == target.Units.Count)
        {
            return first;
        }

        return removedCount > 0 ? removed with { State = RemovalState.Partial } : default;
    }

    /// <summary>Retire les lignes : leurs motifs sont ajoutés, ce qui les conservait est levé (pour elles seules).</summary>
    /// <param name="universe">Tous les éléments connus de la liste : un motif partagé n'est pas perdu pour les autres.</param>
    public static bool Remove(List<string> list, IReadOnlyList<RemovalTarget> targets, IReadOnlyList<RemovalUnit> universe, IReadOnlyList<BundlePatterns> bundles)
    {
        var batch = new Batch(targets, universe);
        var before = Snapshot(list);
        foreach (var pattern in list.Where(p => RemovalPatterns.IsKeep(p) && batch.Designates(p)).ToList())
        {
            list.Remove(pattern);
            AddMissing(list, batch.Others(pattern).Select(u => RemovalPatterns.ToKeep(u.Name)));
        }

        var states = States(list, targets, bundles);
        batch = new Batch(targets.Where(t => states[t] == RemovalState.Partial).ToList(), universe);
        list.RemoveAll(p => !RemovalPatterns.IsKeep(p) && batch.IsExclusive(p));
        AddMissing(list, targets.Where(t => states[t] != RemovalState.Removed).SelectMany(t => t.Patterns));
        return !before.SequenceEqual(list, StringComparer.Ordinal);
    }

    /// <summary>Annule le choix fait sur les lignes ; ce qu'un motif plus large ou un ensemble retire encore est conservé.</summary>
    public static bool Restore(List<string> list, IReadOnlyList<RemovalTarget> targets, IReadOnlyList<RemovalUnit> universe, IReadOnlyList<BundlePatterns> bundles)
    {
        var before = Snapshot(list);
        var states = States(list, targets, bundles);
        var all = new Batch(targets, universe);
        var others = targets.Where(t => states[t] != RemovalState.Kept).ToList();
        var removed = new Batch(others, universe);
        list.RemoveAll(p => RemovalPatterns.IsKeep(p) ? all.IsExclusive(p) : removed.IsExclusive(p));
        states = States(list, others, bundles);
        AddMissing(list, others.Where(t => states[t] is RemovalState.Removed or RemovalState.Partial).SelectMany(t => t.Patterns).Select(RemovalPatterns.ToKeep));
        return !before.SequenceEqual(list, StringComparer.Ordinal);
    }

    /// <summary>Protège les lignes de tout motif et de tout ensemble.</summary>
    public static bool KeepAll(List<string> list, IReadOnlyList<RemovalTarget> targets, IReadOnlyList<RemovalUnit> universe, IReadOnlyList<BundlePatterns> bundles)
    {
        var before = Snapshot(list);
        var batch = new Batch(targets, universe);
        list.RemoveAll(p => !RemovalPatterns.IsKeep(p) && batch.IsExclusive(p));
        var states = States(list, targets, bundles);
        AddMissing(list, targets.Where(t => states[t] != RemovalState.Kept).SelectMany(t => t.Patterns).Select(RemovalPatterns.ToKeep));
        return !before.SequenceEqual(list, StringComparer.Ordinal);
    }

    private static List<string> Snapshot(List<string> list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return list.ToList();
    }

    private static Dictionary<RemovalTarget, RemovalState> States(List<string> list, IReadOnlyList<RemovalTarget> targets, IReadOnlyList<BundlePatterns> bundles)
    {
        var rules = new RemovalRules(list, bundles);
        return targets.Distinct<RemovalTarget>(ReferenceEqualityComparer.Instance)
            .ToDictionary(t => t, t => Evaluate(t, rules).State, (IEqualityComparer<RemovalTarget>)ReferenceEqualityComparer.Instance);
    }

    /// <summary>Lignes modifiées ensemble, face aux autres éléments de la liste.</summary>
    private sealed class Batch
    {
        private readonly HashSet<string> _patterns;
        private readonly List<RemovalUnit> _units;
        private readonly List<RemovalUnit> _others;

        public Batch(IReadOnlyList<RemovalTarget> targets, IReadOnlyList<RemovalUnit> universe)
        {
            ArgumentNullException.ThrowIfNull(targets);
            ArgumentNullException.ThrowIfNull(universe);
            _patterns = targets.SelectMany(t => t.Patterns).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _units = targets.SelectMany(t => t.Units).ToList();
            var names = _units.Select(u => u.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _others = _units.Count == 0 ? [] : universe.Where(u => !names.Contains(u.Name)).ToList();
        }

        public bool Designates(string pattern)
        {
            var body = RemovalPatterns.Bare(pattern);
            return body.Length > 0 && _units.Count > 0 && (_patterns.Contains(body) || _units.Any(u => u.Matches(body)));
        }

        /// <summary>Le motif est celui d'une des lignes, ou ne désigne rien d'autre qu'elles.</summary>
        public bool IsExclusive(string pattern) => Designates(pattern) && (_patterns.Contains(RemovalPatterns.Bare(pattern)) || !Others(pattern).Any());

        /// <summary>Éléments désignés qui n'appartiennent pas aux lignes.</summary>
        public IEnumerable<RemovalUnit> Others(string pattern)
        {
            var body = RemovalPatterns.Bare(pattern);
            return _others.Where(u => u.Matches(body));
        }
    }

    internal static void AddMissing(List<string> list, IEnumerable<string> patterns)
    {
        var known = list.ToHashSet(StringComparer.OrdinalIgnoreCase);
        list.AddRange(patterns.ToList().Where(known.Add));
    }
}
