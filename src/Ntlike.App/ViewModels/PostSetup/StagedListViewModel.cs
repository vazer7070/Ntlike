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

    public ObservableCollection<StagedItemViewModel> Items { get; } = new();

    private bool HasSelection => Selected is not null;

    private bool CanMoveUp => Selected is { } item && CanStep(item, -1);

    private bool CanMoveDown => Selected is { } item && CanStep(item, 1);

    /// <summary>Relit le preset en gardant la sélection.</summary>
    public void Load()
    {
        var model = Selected?.Model;
        var index = Selected is null ? 0 : Items.IndexOf(Selected);
        Items.Clear();
        foreach (var item in _load().OrderBy(i => i.StageRank).ThenBy(i => i.Order))
        {
            item.Attach(OnItemEdited, OnItemRestaged);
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

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Duplicate()
    {
        if (Selected is not { } item)
        {
            return;
        }

        var copy = item.Duplicate();
        copy.Attach(OnItemEdited, OnItemRestaged);
        Items.Insert(Items.IndexOf(item) + 1, copy);
        Selected = copy;
        Store();
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove()
    {
        if (Selected is not { } item)
        {
            return;
        }

        var index = Items.IndexOf(item);
        Items.Remove(item);
        Selected = Items.Count == 0 ? null : Items[Math.Min(index, Items.Count - 1)];
        Store();
    }

    private void MoveSelected(int delta)
    {
        if (Selected is { } item && CanStep(item, delta))
        {
            Step(item, delta);
            Store();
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

    private void OnItemEdited(StagedItemViewModel item) => _changed();

    private void OnItemRestaged(StagedItemViewModel item)
    {
        var index = Items.IndexOf(item);
        if (index < 0)
        {
            return;
        }

        var end = Items.Where(i => !ReferenceEquals(i, item)).TakeWhile(i => i.StageRank <= item.StageRank).Count();
        Items.Move(index, end);
        Store();
    }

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
        for (var i = 0; i < Items.Count; i++)
        {
            Items[i].IsFirstOfStage = i == 0 || Items[i].StageRank != Items[i - 1].StageRank;
        }
    }

    partial void OnSelectedChanged(StagedItemViewModel? value) => value?.OnSelected();
}
