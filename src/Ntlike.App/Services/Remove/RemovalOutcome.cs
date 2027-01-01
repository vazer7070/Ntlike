using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Dependencies;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services.Remove;

/// <summary>
/// Retraits que fera la construction, d'après <see cref="EffectiveRemovals"/> : les pages montrent le même résultat que le plan.
/// </summary>
public sealed class RemovalOutcome
{
    private readonly Dictionary<RemovalList, RemovalRules> _rules = [];
    private readonly Dictionary<RemovalList, HashSet<string>> _patterns = [];
    private readonly Dictionary<DependencyItem, bool> _removed = [];
    private readonly RemovalLevel _level;
    private readonly bool _isGuarded;
    private Func<DependencyItem, bool>? _isRemoved;
    private Func<DependencyLink, bool>? _isCut;

    /// <param name="services">Services de l'image montée, ou null.</param>
    public RemovalOutcome(Preset preset, BundleCatalog bundles, ServiceNeeds? services = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        Removals = EffectiveRemovals.Of(preset, bundles, services: services);
        _level = preset.Components.Level;
        _isGuarded = Removals.Functions.Count > 0 || _level != RemovalLevel.Unlimited;
    }

    public EffectiveRemovals Removals { get; }

    /// <summary>« Exclu : natif ».</summary>
    public string Excluded => $"Exclu : {EffectiveRemovals.LabelOf(_level).ToLowerInvariant()}";

    /// <summary>Vrai si le preset retire l'élément, ou désactive le service.</summary>
    public bool IsRemoved(DependencyItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!_removed.TryGetValue(item, out var removed))
        {
            _isRemoved ??= DependencyGraph.RemovedBy(Removals);
            _removed.Add(item, removed = _isRemoved(item));
        }

        return removed;
    }

    /// <summary>Vrai si le preset retire cette dépendance d'un service.</summary>
    public bool IsCut(DependencyLink link) => (_isCut ??= ServiceDependencies.CutBy(Removals.Preset))(link);

    /// <summary>Vrai si rien n'empêche ce retrait : ni le niveau, ni une fonction protégée.</summary>
    public bool CanRemove(DependencyItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.List is { } list && EffectiveRemovals.Allows(_level, list)
            && !EffectiveRemovals.PatternsOf(Removals.Preset, list).Any(p => RemovalListEditor.Unit(item.Name).Matches(p.Pattern))
            && ReasonFor(list, p => RemovalListEditor.Unit(item.Name).Matches(p)) is null;
    }

    /// <summary>Sort d'une ligne dont <paramref name="asked"/> est le sort demandé.</summary>
    public RemovalVerdict Apply(RemovalVerdict asked, RemovalTarget target, RemovalList list)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Apply(asked, list, rules => RemovalListEditor.Evaluate(target, rules), pattern => target.Units.Any(u => u.Matches(pattern)));
    }

    /// <summary>Sort d'un fichier ou d'un dossier.</summary>
    public RemovalVerdict Apply(RemovalVerdict asked, string path) => Apply(
        asked,
        RemovalList.Paths,
        rules => PathRemovals.Evaluate(path, rules),
        pattern => PathRemovals.Designates(pattern, path) || PathRemovals.Designates(path, pattern));

    /// <summary>Raison pour laquelle un service désactivé par un ensemble ne l'est pas, ou null.</summary>
    public string? KeptService(string name) =>
        Removals.Kept.FirstOrDefault(k => k.List == RemovalList.Services && string.Equals(k.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } kept ? For(kept.Function)
        : Removals.Excluded.Any(e => e.List == RemovalList.Services && string.Equals(e.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) ? Excluded
        : null;

    /// <summary>Raison pour laquelle un élément d'un ensemble reste, en entier ou en partie, ou null.</summary>
    public string? ReasonOf(BundleLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (!_isGuarded)
        {
            return null;
        }

        if (line.Value is { } value)
        {
            return Removals.Functions.FirstOrDefault(f => f.Needs(value)) is { } function ? For(function)
                : Removals.Excluded.Any(e => e.List is null && e.Name == line.Text) ? Excluded
                : null;
        }

        return line.IsDisabledService ? KeptService(line.Text) : line.Removal is { } list ? KeptPattern(list, line.Text) : null;
    }

    /// <summary>Vrai si rien de l'élément d'un ensemble n'est fait, sans que l'utilisateur l'ait conservé.</summary>
    public bool IsLeft(BundleLine line) =>
        ReasonOf(line) is not null && !(line.Removal is { } list && PatternsOf(list).Contains(line.Text));

    /// <summary>Raison pour laquelle un motif d'un ensemble n'est pas suivi en entier, ou null.</summary>
    private string? KeptPattern(RemovalList list, string pattern)
    {
        return Removals.Kept.FirstOrDefault(k => k.List == list && IsSame(k.Removal)) is { } kept ? For(kept.Function)
            : Removals.Excluded.Any(e => e.List == list && IsSame(e.Removal)) ? Excluded
            : null;

        bool IsSame(string? removal) => string.Equals(removal?.TrimStart('\\'), pattern.Trim().TrimStart('\\'), StringComparison.OrdinalIgnoreCase);
    }

    private HashSet<string> PatternsOf(RemovalList list)
    {
        if (!_patterns.TryGetValue(list, out var patterns))
        {
            _patterns.Add(list, patterns = new HashSet<string>(RemovalPatterns.Normalize(RemovalLists.Of(Removals.Preset, list)), StringComparer.OrdinalIgnoreCase));
        }

        return patterns;
    }

    /// <summary>Raison pour laquelle une option (<see cref="EffectiveRemovals.TrimOption"/>…) n'est pas suivie, ou null.</summary>
    public string? KeptOption(string option) => Removals.Kept.FirstOrDefault(k => k.Removal == option) is { } kept ? For(kept.Function) : null;

    private static string For(ProtectedFunction function) => $"Conservé pour {function.Purpose}";

    private RemovalVerdict Apply(RemovalVerdict asked, RemovalList list, Func<RemovalRules, RemovalVerdict> evaluate, Func<string, bool> matches)
    {
        if (!_isGuarded || asked.State is RemovalState.None or RemovalState.Kept)
        {
            return asked;
        }

        if (!_rules.TryGetValue(list, out var rules))
        {
            _rules.Add(list, rules = new RemovalRules(RemovalLists.Of(Removals.Preset, list), []));
        }

        var state = evaluate(rules).State;
        if (state == asked.State)
        {
            return asked;
        }

        var reason = ReasonFor(list, matches);
        return state == RemovalState.Partial
            ? asked with { State = state, Reason = reason }
            : new RemovalVerdict(reason is null ? RemovalState.None : RemovalState.Kept, asked.Pattern, asked.Bundle, reason ?? Excluded);
    }

    private string? ReasonFor(RemovalList list, Func<string, bool> matches) =>
        Removals.Functions.FirstOrDefault(f => f.Of(list).Any(matches) || (list == RemovalList.Paths && f.Folders.Any(matches))) is { } function ? For(function) : null;
}
