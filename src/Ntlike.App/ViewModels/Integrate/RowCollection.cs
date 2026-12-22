using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Collection affichée dont tout le contenu est remplacé en une seule notification (plusieurs centaines de lignes).</summary>
public sealed class RowCollection<T> : ObservableCollection<T>
{
    internal void Replace(IReadOnlyList<T> items)
    {
        if (items.SequenceEqual(Items))
        {
            return;
        }

        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
