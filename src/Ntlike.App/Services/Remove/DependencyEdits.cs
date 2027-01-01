using Ntlike.Core.Components;
using Ntlike.Core.Components.Dependencies;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services.Remove;

/// <summary>Suites données à un retrait dont d'autres éléments ont besoin : les retirer aussi, ou le garder.</summary>
public static class DependencyEdits
{
    /// <summary>Ajoute ces éléments aux listes de retrait du preset.</summary>
    /// <returns>Vrai si le preset a changé.</returns>
    public static bool Remove(Preset preset, IEnumerable<DependencyItem> items, Func<DependencyItem, bool> isRemoved)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(isRemoved);
        var changed = false;
        foreach (var item in items.Where(i => i.List is not null && !isRemoved(i)))
        {
            var list = RemovalLists.Of(preset, item.List!.Value);
            changed |= list.RemoveAll(p => RemovalPatterns.IsKeep(p) && Names(item, p)) > 0;
            if (!list.Exists(p => Names(item, p)))
            {
                list.Add(item.Name);
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>Retire ces dépendances entre services : chacun démarre sans elles.</summary>
    /// <returns>Vrai si le preset a changé.</returns>
    public static bool Cut(Preset preset, IEnumerable<DependencyLink> links)
    {
        ArgumentNullException.ThrowIfNull(links);
        var changed = false;
        foreach (var link in links)
        {
            changed |= ServiceDependencies.Add(preset, link.Item.Name, link.Needs[0].Name);
        }

        return changed;
    }

    /// <summary>Conserve ces éléments : leur propre retrait est annulé, un motif plus large ne les prend plus.</summary>
    /// <param name="isRemoved">Sort d'un élément dans le preset donné, modifications comprises.</param>
    /// <returns>Vrai si le preset a changé.</returns>
    public static bool Keep(Preset preset, IEnumerable<DependencyItem> items, Func<Preset, Func<DependencyItem, bool>> isRemoved)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(isRemoved);
        var kept = items.Where(i => i.List is not null).ToList();
        var changed = false;
        foreach (var item in kept)
        {
            foreach (var list in ListsOf(item))
            {
                changed |= RemovalLists.Of(preset, list).RemoveAll(p => !RemovalPatterns.IsKeep(p) && Names(item, p)) > 0;
            }

            if (item.Kind == DependencyKind.Service)
            {
                changed |= preset.Services.Changes.RemoveAll(c => c is { StartMode: ServiceStartMode.Disabled } && Names(item, c.Name)) > 0;
            }
        }

        // Ce qui part encore est désigné par un motif plus large ou par un ensemble.
        var stillRemoved = isRemoved(preset);
        foreach (var item in kept.Where(stillRemoved).ToList())
        {
            foreach (var list in ListsOf(item))
            {
                RemovalLists.Of(preset, list).Add(RemovalPatterns.ToKeep(item.Name));
            }

            changed = true;
        }

        return changed;
    }

    private static IEnumerable<RemovalList> ListsOf(DependencyItem item) => item.Kind switch
    {
        DependencyKind.Task => [RemovalList.Tasks, RemovalList.DisabledTasks],
        DependencyKind.Driver => [RemovalList.InboxDrivers, RemovalList.Drivers],
        _ => [item.List!.Value],
    };

    private static bool Names(DependencyItem item, string? pattern) =>
        !string.IsNullOrWhiteSpace(pattern) && string.Equals(RemovalPatterns.Bare(pattern).Trim('\\'), item.Name.Trim('\\'), StringComparison.OrdinalIgnoreCase);
}
