using CommunityToolkit.Mvvm.ComponentModel;

namespace Ntlike.App.ViewModels.PostSetup;

/// <summary>Propriétés communes de plusieurs éléments sélectionnés ; une valeur différente d'un élément à l'autre reste vide.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.PostSetup.BatchEditView</c>.</remarks>
public sealed class BatchEditViewModel : ObservableObject
{
    private readonly IReadOnlyList<StagedItemViewModel> _items;
    private readonly List<IExecutedItem> _executed;
    private readonly Action<int> _restage;

    internal BatchEditViewModel(IReadOnlyList<StagedItemViewModel> items, Action<int> restage)
    {
        _items = items;
        _executed = items.OfType<IExecutedItem>().ToList();
        _restage = restage;
        Timeout = _executed.Count == items.Count
            ? new("Délai (minutes)", () => Common(_executed, i => i.Timeout.Text), SetTimeout, () => { }) { ToolTip = "0 : illimité" }
            : null;
    }

    internal IReadOnlyList<StagedItemViewModel> Items => _items;

    public string Title => $"{_items.Count} éléments";

    public string StageLabel => _items[0].StageCaption;

    public IReadOnlyList<string> Stages => _items[0].StageLabels;

    /// <summary>Moment commun ; -1 si les éléments en ont plusieurs.</summary>
    public int StageIndex
    {
        get => _items.All(i => i.StageRank == _items[0].StageRank) ? _items[0].StageRank : -1;
        set
        {
            if (value >= 0 && value != StageIndex)
            {
                _restage(value);
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Délai commun ; null si des éléments n'en ont pas.</summary>
    public TextFieldViewModel? Timeout { get; }

    public bool CanDisable => _items.All(i => i.CanDisable);

    public bool? Enabled
    {
        get => Common<StagedItemViewModel, bool?>(_items, i => i.Enabled);
        set => Set(_items, value, (i, v) => i.Enabled = v);
    }

    public bool? ContinueOnError
    {
        get => Common<IExecutedItem, bool?>(_executed, i => i.ContinueOnError);
        set => Set(_executed, value, (i, v) => i.ContinueOnError = v);
    }

    /// <summary>Relit les éléments, modifiés ailleurs que dans ce panneau (case de la liste).</summary>
    internal void Refresh()
    {
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(ContinueOnError));
        OnPropertyChanged(nameof(StageIndex));
    }

    private static T? Common<TItem, T>(IReadOnlyList<TItem> items, Func<TItem, T> value)
    {
        if (items.Count == 0)
        {
            return default;
        }

        var first = value(items[0]);
        return items.All(i => EqualityComparer<T>.Default.Equals(value(i), first)) ? first : default;
    }

    private void Set<TItem>(IReadOnlyList<TItem> items, bool? value, Action<TItem, bool> set, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        if (value is not { } state)
        {
            return;
        }

        foreach (var item in items)
        {
            set(item, state);
        }

        OnPropertyChanged(property);
    }

    /// <summary>La saisie est vérifiée une fois, puis écrite par le champ de chaque élément.</summary>
    private string? SetTimeout(string text) => TextFieldViewModel.Number(_ =>
    {
        foreach (var item in _executed)
        {
            item.Timeout.Text = text.Trim();
        }
    })(text);
}
