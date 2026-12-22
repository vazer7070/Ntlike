using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Ntlike.App.ViewModels.Remove;

/// <summary>
/// Collection remplacée d'un bloc. Une petite différence (dossier ouvert ou fermé) est notifiée ligne par ligne, ce qui conserve
/// la sélection ; une grande l'est en une fois, ce qui reste rapide pour des milliers de lignes et conserve le tri.
/// </summary>
public sealed class BulkCollection<T> : ObservableCollection<T>
{
    private const int StepLimit = 300;

    public void ReplaceAll(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var list = items.ToList();
        var comparer = EqualityComparer<T>.Default;
        var start = 0;
        while (start < list.Count && start < Count && comparer.Equals(list[start], this[start]))
        {
            start++;
        }

        var end = 0;
        while (end < list.Count - start && end < Count - start && comparer.Equals(list[^(end + 1)], this[Count - end - 1]))
        {
            end++;
        }

        var removed = Count - start - end;
        var added = list.Count - start - end;
        if (removed + added > StepLimit)
        {
            Reset(list);
            return;
        }

        for (var i = 0; i < removed; i++)
        {
            RemoveAt(start);
        }

        for (var i = 0; i < added; i++)
        {
            Insert(start + i, list[start + i]);
        }
    }

    private void Reset(List<T> list)
    {
        Items.Clear();
        foreach (var item in list)
        {
            Items.Add(item);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
