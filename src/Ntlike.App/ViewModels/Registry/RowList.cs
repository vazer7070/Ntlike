using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Ntlike.App.ViewModels.Registry;

/// <summary>Lignes d'un tableau, remplacées d'un bloc : un seul événement, même pour les centaines de services d'une image.</summary>
public sealed class RowList<T> : ObservableCollection<T>
{
    /// <summary>Remplace le contenu ; ne fait rien s'il est identique.</summary>
    public bool ReplaceAll(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.SequenceEqual(Items))
        {
            return false;
        }

        CheckReentrancy();
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        return true;
    }
}
