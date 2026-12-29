using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.ViewModels.Shared;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Lignes affichées.</summary>
public enum ContentFilter
{
    All,
    Changed,
    Added,
    Removed,

    /// <summary>Présentes ou activées dans l'image.</summary>
    Present,

    /// <summary>Absentes de l'image ou désactivées.</summary>
    Absent,

    /// <summary>Avec un problème ou un risque.</summary>
    Attention,
    Favorites,

    /// <summary>Choix que l'image n'a pas encore.</summary>
    Different,
}

/// <summary>
/// Liste du contenu de l'image et du catalogue : recherche, filtre, groupes et sélection multiple. Les pages fournissent les
/// lignes, appliquent les choix au preset (<c>apply</c>) et mettent leur état à jour.
/// </summary>
public sealed partial class ContentListViewModel : ObservableObject
{
    private readonly Action<IReadOnlyList<ContentRow>, RowAction> _apply;
    private readonly Dictionary<string, ContentRow> _groupRows = new(StringComparer.CurrentCultureIgnoreCase);
    private readonly HashSet<string> _expanded = new(StringComparer.CurrentCultureIgnoreCase);
    private readonly HashSet<string> _collapsedInSearch = new(StringComparer.CurrentCultureIgnoreCase);
    private IReadOnlyList<ContentRow> _all = [];
    private bool _isLoadingGroups;

    /// <param name="apply">Écrit un choix dans le preset pour les lignes données (jamais des groupes).</param>
    /// <param name="allGroups">Entrée du filtre de groupe qui affiche tout.</param>
    public ContentListViewModel(Action<IReadOnlyList<ContentRow>, RowAction> apply, string allGroups)
    {
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        AllGroups = allGroups;
        _selectedGroup = allGroups;
        Groups = [allGroups];
    }

    /// <summary>Entrée du filtre de groupe qui affiche tout.</summary>
    public string AllGroups { get; }

    public required IReadOnlyList<Choice<ContentFilter>> Filters { get; init; }

    public required FavoriteList Favorites { get; init; }

    /// <summary>Texte affiché quand la liste est vide.</summary>
    public string EmptyText { get; init; } = "Aucun élément";

    /// <summary>Lignes visibles, groupes compris.</summary>
    public RowCollection<ContentRow> Rows { get; } = [];

    /// <summary>Toutes les lignes, sans filtre ni groupe.</summary>
    public IReadOnlyList<ContentRow> AllRows => _all;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private ContentFilter _filter = ContentFilter.All;

    /// <summary>Groupes présents, précédés de <see cref="AllGroups"/>.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _groups;

    private string _selectedGroup;

    public string SelectedGroup
    {
        get => _selectedGroup;
        set
        {
            // Une liste déroulante propose null quand ses éléments changent.
            if (!_isLoadingGroups && !string.IsNullOrEmpty(value) && SetProperty(ref _selectedGroup, value))
            {
                FilterChanged();
            }
        }
    }

    /// <summary>Range les lignes par groupe.</summary>
    [ObservableProperty]
    private bool _isGrouped;

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedWarning))]
    [NotifyCanExecuteChangedFor(nameof(AddCommand), nameof(RemoveCommand), nameof(ResetCommand), nameof(ToggleAddCommand), nameof(ToggleRemoveCommand))]
    private IReadOnlyList<ContentRow> _selection = [];

    /// <summary>Problème ou risque de la seule ligne sélectionnée, ou null.</summary>
    public string? SelectedWarning => Selection is [{ Warning: { } warning }] ? warning : null;

    /// <summary>Remplace les lignes.</summary>
    internal void SetRows(IEnumerable<ContentRow> rows)
    {
        _all = rows.ToList();
        foreach (var row in _all)
        {
            row.Owner = this;
        }

        var names = _all.Select(r => r.Group).OfType<string>().Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        _isLoadingGroups = true;
        Groups = [AllGroups, .. names];
        _isLoadingGroups = false;
        if (!Groups.Contains(_selectedGroup, StringComparer.CurrentCultureIgnoreCase))
        {
            _selectedGroup = AllGroups;
        }

        OnPropertyChanged(nameof(SelectedGroup));
        ApplyFilter();
    }

    /// <summary>Les choix des lignes ont changé. Les lignes restent en place jusqu'au prochain filtre.</summary>
    internal void Refresh()
    {
        foreach (var group in _groupRows.Values)
        {
            group.RefreshGroup();
        }

        OnPropertyChanged(nameof(SelectedWarning));
    }

    internal ContentRow? Find(string name) => _all.FirstOrDefault(r => r.Names.Contains(name, StringComparer.OrdinalIgnoreCase));

    /// <summary>Case d'une ligne : le choix vaut pour toute la sélection si la ligne en fait partie.</summary>
    internal void Toggle(ContentRow row, RowAction action) => Apply(Selection.Contains(row) ? Selection : [row], action);

    internal bool IsExpanded(ContentRow group) =>
        IsFiltered ? !_collapsedInSearch.Contains(group.Name) : _expanded.Contains(group.Name);

    internal void SetExpanded(ContentRow group, bool value)
    {
        var (names, isListed) = IsFiltered ? (_collapsedInSearch, !value) : (_expanded, value);
        if (isListed ? names.Add(group.Name) : names.Remove(group.Name))
        {
            ApplyFilter();
        }
    }

    private bool HasSelection() => Selection.Count > 0;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Add() => Apply(Selection, RowAction.Add);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove() => Apply(Selection, RowAction.Remove);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Reset() => Apply(Selection, RowAction.Reset);

    /// <summary>Espace : ajoute la sélection, ou la laisse si elle l'est déjà.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleAdd() => Apply(Selection, Selection[0].IsAdded == true ? RowAction.Reset : RowAction.Add);

    /// <summary>Espace : retire la sélection, ou la laisse si elle l'est déjà.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleRemove() => Apply(Selection, Selection[0].IsRemoved == true ? RowAction.Reset : RowAction.Remove);

    partial void OnSearchTextChanged(string value) => FilterChanged();

    partial void OnFilterChanged(ContentFilter value) => FilterChanged();

    partial void OnIsGroupedChanged(bool value) => ApplyFilter();

    /// <summary>Montre un élément, quels que soient les filtres en cours.</summary>
    internal bool Show(string text)
    {
        (Filter, SelectedGroup, SearchText) = (ContentFilter.All, AllGroups, text);
        return true;
    }

    private bool IsFiltered => SearchText.Trim().Length > 0 || Filter != ContentFilter.All || SelectedGroup != AllGroups;

    private void FilterChanged()
    {
        _collapsedInSearch.Clear();
        ApplyFilter();
    }

    private void Apply(IReadOnlyList<ContentRow> rows, RowAction action)
    {
        var items = rows.SelectMany(r => r.IsGroup ? r.Children : [r]).Distinct().ToList();
        if (items.Count > 0)
        {
            _apply(items, action);
        }
    }

    private void ApplyFilter()
    {
        var terms = ChecklistViewModel.Fold(SearchText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var visible = _all.Where(IsShown).Where(r => terms.All(t => r.SearchKey.Contains(t, StringComparison.Ordinal))).ToList();
        _groupRows.Clear();
        foreach (var row in _all)
        {
            row.IsNested = IsGrouped;
        }

        if (!IsGrouped)
        {
            Rows.Replace(visible);
            return;
        }

        var result = new List<ContentRow>();
        foreach (var children in visible.GroupBy(r => r.Group ?? string.Empty, StringComparer.CurrentCultureIgnoreCase).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            // La même ligne de groupe est conservée : la sélection de la vue aussi.
            var group = Rows.FirstOrDefault(r => r.IsGroup && r.Name.Equals(children.Key, StringComparison.CurrentCultureIgnoreCase))
                ?? new ContentRow([children.Key], children.Key) { IsGroup = true, Owner = this };
            group.Children = children.ToList();
            _groupRows[children.Key] = group;
            result.Add(group);
            if (IsExpanded(group))
            {
                result.AddRange(group.Children);
            }
        }

        Rows.Replace(result);
        Refresh();
    }

    private bool IsShown(ContentRow row) =>
        (SelectedGroup == AllGroups || SelectedGroup.Equals(row.Group, StringComparison.CurrentCultureIgnoreCase))
        && Filter switch
        {
            ContentFilter.Changed => row.Choice != RowChoice.None,
            ContentFilter.Added => row.IsAdded == true,
            ContentFilter.Removed => row.IsRemoved == true,
            ContentFilter.Present => row.IsPresent,
            ContentFilter.Absent => !row.IsPresent,
            ContentFilter.Attention => row.Warning is not null,
            ContentFilter.Favorites => Favorites.Contains(row.Id),
            ContentFilter.Different => row.IsPresent ? row.IsRemoved == true : row.IsAdded == true,
            _ => true,
        };
}
