using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.App.Services.Remove;

/// <summary>Ligne du contenu d'un ensemble.</summary>
/// <param name="List">Liste du preset où un motif <c>!</c> conserve l'élément ; null s'il ne se conserve pas séparément.</param>
/// <param name="Removal">Liste de retrait dont l'élément fait partie, ou null.</param>
public sealed record BundleLine(string Type, string Text, Func<List<string>>? List, RemovalList? Removal = null)
{
    /// <summary>Valeur de registre, ou null.</summary>
    public RegistryOperation? Value { get; init; }

    /// <summary>Vrai pour ce que l'ensemble change lui-même : ni un autre ensemble, ni ce qu'il conserve.</summary>
    public bool IsChange => Removal is not null || IsDisabledService || Value is not null;

    public bool IsDisabledService { get; init; }

    /// <summary>Vrai pour un autre ensemble, retiré avec celui-ci.</summary>
    public bool IsBundle { get; init; }

    public bool IsKept => List?.Invoke().Any(IsOwnKeep) == true;

    public void SetKept(bool kept)
    {
        if (List?.Invoke() is not { } list)
        {
            return;
        }

        if (!kept)
        {
            list.RemoveAll(IsOwnKeep);
        }
        else if (!IsKept)
        {
            list.Add(RemovalPatterns.ToKeep(Text));
        }
    }

    private bool IsOwnKeep(string pattern) =>
        RemovalPatterns.IsKeep(pattern) && string.Equals(RemovalPatterns.Bare(pattern), Text, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Contenu d'un ensemble, dans l'ordre d'intérêt : applications, fichiers, tâches, services, registre.</summary>
public static class BundleContents
{
    public static IReadOnlyList<BundleLine> Describe(RemovalBundle bundle, Func<Preset> preset, BundleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(catalog);
        var lines = new List<BundleLine>();
        lines.AddRange(bundle.Requires.Select(id => new BundleLine("Ensemble", catalog.Find(id)?.Name ?? id, null) { IsBundle = true }));
        foreach (var group in new[] { ComponentGroup.Appx, ComponentGroup.SystemApp, ComponentGroup.Capability, ComponentGroup.Feature, ComponentGroup.Package })
        {
            Add(ComponentGroups.Label(group), ComponentGroups.ListOf(bundle, group), ComponentGroups.RemovalListOf(group));
        }

        Add("Fichier", bundle.RemovePaths, RemovalList.Paths);
        Add("Tâche", bundle.RemoveTasks, RemovalList.Tasks);
        Add("Tâche désactivée", bundle.DisableTasks, RemovalList.DisabledTasks);
        Add("Service", bundle.RemoveServices, RemovalList.Services);
        lines.AddRange(bundle.DisableServices.Select(s => new BundleLine("Service désactivé", s.Trim(), null) { IsDisabledService = true }));
        lines.AddRange(bundle.Registry.Select(o => new BundleLine("Registre", BundleExpansion.NameOf(o), null) { Value = o }));
        return lines;

        void Add(string type, IEnumerable<string> patterns, RemovalList? list) =>
            lines.AddRange(patterns.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => RemovalPatterns.IsKeep(p)
                ? new BundleLine("Conservé", RemovalPatterns.Bare(p), null)
                : new BundleLine(type, p.Trim(), list is { } removal ? () => RemovalLists.Of(preset(), removal) : null, list)));
    }
}
