using CommunityToolkit.Mvvm.ComponentModel;

namespace Ntlike.App.ViewModels.PostSetup;

/// <summary>Propriétés communes de plusieurs éléments sélectionnés ; une valeur différente d'un élément à l'autre reste vide.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.PostSetup.BatchEditView</c>.</remarks>
public sealed class BatchEditViewModel : ObservableObject
{
    private readonly IReadOnlyList<StagedItemViewModel> _items;
    private readonly Action<int> _restage;

    internal BatchEditViewModel(IReadOnlyList<StagedItemViewModel> items, Action<int> restage)
    {
        _items = items;
        _restage = restage;
        Timeout = new("Délai (minutes)", () => Common(i => i.Timeout.Text), SetTimeout, () => { }) { ToolTip = "0 : illimité" };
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

    public TextFieldViewModel Timeout { get; }

    public bool? Enabled
    {
        get => Common<bool?>(i => i.Enabled);
        set => Set(value, (i, v) => i.Enabled = v);
    }

    public bool? ContinueOnError
    {
        get => Common<bool?>(i => i.ContinueOnError);
        set => Set(value, (i, v) => i.ContinueOnError = v);
    }

    /// <summary>Relit les éléments, modifiés ailleurs que dans ce panneau (case de la liste).</summary>
    internal void Refresh()
    {
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(ContinueOnError));
        OnPropertyChanged(nameof(StageIndex));
    }

    private T? Common<T>(Func<StagedItemViewModel, T> value)
    {
        var first = value(_items[0]);
        return _items.All(i => EqualityComparer<T>.Default.Equals(value(i), first)) ? first : default;
    }

    private void Set(bool? value, Action<StagedItemViewModel, bool> set, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        if (value is not { } state)
        {
            return;
        }

        foreach (var item in _items)
        {
            set(item, state);
        }

        OnPropertyChanged(property);
    }

    /// <summary>La saisie est vérifiée une fois, puis écrite par le champ de chaque élément.</summary>
    private string? SetTimeout(string text) => TextFieldViewModel.Number(_ =>
    {
        foreach (var item in _items)
        {
            item.Timeout.Text = text.Trim();
        }
    })(text);
}
