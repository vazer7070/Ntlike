using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.PostSetup;

namespace Ntlike.App.ViewModels.PostSetup;

/// <summary>
/// Liste dans l'ordre d'exécution, groupée par moment. Déplacer un élément au-delà d'un groupe le fait passer dans le groupe
/// voisin ; le preset est réécrit dans l'ordre affiché.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.PostSetup.StagedListView</c>.</remarks>
public sealed partial class StagedListViewModel : ObservableObject
{
    private readonly Func<IEnumerable<StagedItemViewModel>> _load;
    private readonly Action<IReadOnlyList<StagedItemViewModel>> _store;
    private readonly Action _changed;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MoveUpCommand), nameof(MoveDownCommand), nameof(DuplicateCommand), nameof(RemoveCommand))]
    private StagedItemViewModel? _selected;

    /// <summary>Panneau de droite : l'élément sélectionné, ou les propriétés communes de plusieurs éléments.</summary>
    [ObservableProperty]
    private object? _detail;

    /// <summary>Texte cherché dans le nom, le type et l'origine ; vide, tout est affiché.</summary>
    [ObservableProperty]
    private string _search = string.Empty;

    private IReadOnlyList<StagedItemViewModel> _selection = [];

    /// <param name="load">Éléments du preset, dans l'ordre du fichier.</param>
    /// <param name="store">Réécrit la liste du preset.</param>
    /// <param name="changed">Appelé après chaque modification du preset.</param>
    public StagedListViewModel(string emptyText, Func<IEnumerable<StagedItemViewModel>> load, Action<IReadOnlyList<StagedItemViewModel>> store, Action changed)
    {
        EmptyText = emptyText;
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    public string EmptyText { get; }

    /// <summary>Texte affiché à la place de la liste, ou null.</summary>
    public string? Message => Items.Count == 0 ? EmptyText : Items.Any(i => i.IsMatch) ? null : "Aucun résultat";

    /// <summary>Éléments sélectionnés et affichés, dans l'ordre de la liste.</summary>
    public IReadOnlyList<StagedItemViewModel> Selection => _selection;

    public ObservableCollection<StagedItemViewModel> Items { get; } = new();

    private bool HasSelection => _selection.Count > 0;

    private bool CanMoveUp => Movable(-1).Any();

    private bool CanMoveDown => Movable(1).Any();

    /// <summary>Sélection de la vue ; les éléments masqués par la recherche en sont écartés.</summary>
    public void Select(IEnumerable<StagedItemViewModel> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var chosen = new HashSet<StagedItemViewModel>(items.Where(i => i.IsMatch));
        var selection = Items.Where(chosen.Contains).ToList();
        if (selection.Count > 0 && (Selected is null || !chosen.Contains(Selected)))
        {
            Selected = selection[0];
        }

        SetSelection(selection.Count > 0 || Selected is null ? selection : [Selected]);
    }

    /// <summary>Relit le preset en gardant la sélection.</summary>
    public void Load()
    {
        var model = Selected?.Model;
        var index = Selected is null ? 0 : Items.IndexOf(Selected);
        Items.Clear();
        foreach (var item in _load().OrderBy(i => i.StageRank).ThenBy(i => i.Order))
        {
            item.Attach(OnItemEdited, OnItemRestaged);
            item.IsMatch = Matches(item);
            Items.Add(item);
        }

        RefreshStages();
        Selected = Items.FirstOrDefault(i => ReferenceEquals(i.Model, model)) ?? (Items.Count == 0 ? null : Items[Math.Clamp(index, 0, Items.Count - 1)]);
    }

    /// <summary>Ajoute des éléments à la fin de leur moment et sélectionne le premier.</summary>
    public void Add(IReadOnlyList<StagedItemViewModel> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return;
        }

        // Un ajout masqué par la recherche semblerait perdu.
        Search = string.Empty;
        foreach (var item in items)
        {
            item.Attach(OnItemEdited, OnItemRestaged);
            Items.Insert(EndOfStage(item.StageRank), item);
        }

        Selected = items[0];
        Store();
    }

    /// <summary>Déplace un élément jusqu'à la place d'un autre (glisser).</summary>
    public void MoveTo(StagedItemViewModel item, StagedItemViewModel target)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(target);
        var from = Items.IndexOf(item);
        var to = Items.IndexOf(target);
        if (from < 0 || to < 0 || from == to)
        {
            return;
        }

        var delta = Math.Sign(to - from);
        while (Items.IndexOf(item) != to && CanStep(item, delta))
        {
            Step(item, delta);
        }

        Store();
    }

    /// <summary>Remarques du dernier contrôle.</summary>
    public void SetIssues(IEnumerable<LocatedIssue> issues)
    {
        var byModel = issues.Where(i => i.Model is not null).ToLookup(i => i.Model!, ReferenceEqualityComparer.Instance);
        foreach (var item in Items)
        {
            item.SetIssues(byModel[item.Model]);
        }
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => MoveSelected(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => MoveSelected(1);

    /// <summary>Copie chaque élément sélectionné, juste après lui.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Duplicate()
    {
        var copies = new List<StagedItemViewModel>();
        foreach (var item in _selection)
        {
            var copy = item.Duplicate();
            copy.Attach(OnItemEdited, OnItemRestaged);
            Items.Insert(Items.IndexOf(item) + 1, copy);
            copies.Add(copy);
        }

        if (copies.Count > 0)
        {
            Selected = copies[0];
            Store();
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove()
    {
        if (_selection.Count == 0)
        {
            return;
        }

        var removed = _selection.ToList();
        var index = Items.IndexOf(removed[^1]) + 1 - removed.Count;
        foreach (var item in removed)
        {
            Items.Remove(item);
        }

        // La sélection reste sur un élément affiché.
        Selected = Items.Skip(Math.Max(0, index)).Concat(Items.Take(Math.Max(0, index)).Reverse()).FirstOrDefault(i => i.IsMatch);
        Store();
    }

    /// <summary>Déplace la sélection d'un cran, dans l'ordre affiché.</summary>
    private void MoveSelected(int delta)
    {
        var movable = Movable(delta).ToList();
        foreach (var item in movable)
        {
            // Un voisin masqué par la recherche est franchi avec le suivant.
            bool hidden;
            do
            {
                hidden = !Items[Items.IndexOf(item) + delta].IsMatch;
                Step(item, delta);
            }
            while (hidden && CanStep(item, delta));
        }

        if (movable.Count > 0)
        {
            Store();
        }
    }

    /// <summary>Éléments de la sélection qui ne butent pas contre le bord de la liste, dans l'ordre où les déplacer.</summary>
    private IEnumerable<StagedItemViewModel> Movable(int delta)
    {
        var edge = delta < 0 ? 0 : Items.Count - 1;
        foreach (var item in delta < 0 ? _selection : _selection.Reverse())
        {
            if (Items.IndexOf(item) == edge)
            {
                edge -= delta;
            }
            else
            {
                yield return item;
            }
        }
    }

    private bool CanStep(StagedItemViewModel item, int delta)
    {
        var next = Items.IndexOf(item) + delta;
        return next >= 0 && next < Items.Count;
    }

    /// <summary>Un cran : échange avec le voisin du même moment, ou entrée dans le moment voisin.</summary>
    private void Step(StagedItemViewModel item, int delta)
    {
        var index = Items.IndexOf(item);
        var neighbour = Items[index + delta];
        if (neighbour.StageRank == item.StageRank)
        {
            Items.Move(index, index + delta);
        }
        else
        {
            item.SetStageRank(neighbour.StageRank);
            item.Refresh();
        }
    }

    private int EndOfStage(int rank) => Items.TakeWhile(i => i.StageRank <= rank).Count();

    private void OnItemEdited(StagedItemViewModel item)
    {
        (Detail as BatchEditViewModel)?.Refresh();
        _changed();
    }

    /// <summary>Même moment pour toute la sélection, à la fin de ce moment.</summary>
    private void Restage(int rank)
    {
        foreach (var item in _selection.Where(i => i.StageRank != rank).ToList())
        {
            item.SetStageRank(rank);
            item.Refresh();
            MoveToEndOfStage(item);
        }

        Store();
    }

    private void OnItemRestaged(StagedItemViewModel item)
    {
        if (Items.Contains(item))
        {
            MoveToEndOfStage(item);
            Store();
        }
    }

    private void MoveToEndOfStage(StagedItemViewModel item) =>
        Items.Move(Items.IndexOf(item), Items.Where(i => !ReferenceEquals(i, item)).TakeWhile(i => i.StageRank <= item.StageRank).Count());

    private void Store()
    {
        foreach (var item in Items)
        {
            item.ClearOrder();
        }

        _store(Items);
        RefreshStages();
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        _changed();
    }

    private void RefreshStages()
    {
        int? previous = null;
        foreach (var item in Items)
        {
            item.IsFirstOfStage = item.IsMatch && item.StageRank != previous;
            previous = item.IsMatch ? item.StageRank : previous;
        }

        OnPropertyChanged(nameof(Message));
    }

    private bool Matches(StagedItemViewModel item) =>
        Search.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => item.DisplayName.Contains(word, StringComparison.CurrentCultureIgnoreCase) || item.Summary.Contains(word, StringComparison.CurrentCultureIgnoreCase));

    private void SetSelection(IReadOnlyList<StagedItemViewModel> selection)
    {
        if (!_selection.SequenceEqual(selection))
        {
            _selection = selection;
            OnPropertyChanged(nameof(Selection));
        }

        if (selection.Count < 2)
        {
            Detail = Selected;
        }
        else if (Detail is not BatchEditViewModel batch || !batch.Items.SequenceEqual(selection))
        {
            Detail = new BatchEditViewModel(selection, Restage);
        }

        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        DuplicateCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedChanged(StagedItemViewModel? value)
    {
        value?.OnSelected();

        // Une sélection multiple qui contient l'élément est complétée par la vue.
        SetSelection(value is null ? [] : [value]);
    }

    partial void OnSearchChanged(string value)
    {
        foreach (var item in Items)
        {
            item.IsMatch = Matches(item);
        }

        RefreshStages();
        if (_selection.Any(i => !i.IsMatch))
        {
            Select(_selection);
        }
    }
}
