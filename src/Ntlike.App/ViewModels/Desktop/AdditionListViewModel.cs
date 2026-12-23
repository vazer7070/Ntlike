using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Remove;
using Ntlike.App.ViewModels.Shared;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Bouton d'ajout d'une liste.</summary>
public sealed record ListAction(string Label, ICommand Command, string? ToolTip = null);

/// <summary>Accès d'une liste d'ajouts au preset, relu à chaque opération.</summary>
/// <param name="Load">Objets du preset, dans l'ordre.</param>
/// <param name="Create">Ligne d'un objet.</param>
/// <param name="Store">Réécrit la liste.</param>
public sealed record AdditionSource(Func<IReadOnlyList<object>> Load, Func<object, AdditionRowViewModel> Create, Action<IReadOnlyList<object>> Store)
{
    public static AdditionSource Of<T>(Func<List<T>> list, Func<T, AdditionRowViewModel> create)
        where T : class => new(
        () => list().Where(i => i is not null).ToList(),
        model => create((T)model),
        models =>
        {
            var target = list();
            target.Clear();
            target.AddRange(models.Cast<T>());
        });
}

/// <summary>Liste d'ajouts du preset : ajout, copie, ordre, retrait, recherche ; l'élément choisi se modifie à côté.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.AdditionListView</c>.</remarks>
public sealed partial class AdditionListViewModel : ObservableObject
{
    private readonly AdditionSource _source;
    private readonly Action _changed;
    private readonly List<AdditionRowViewModel> _items = [];

    /// <param name="changed">Appelé après chaque modification du preset.</param>
    public AdditionListViewModel(string title, string emptyText, AdditionSource source, Action changed)
    {
        Title = title;
        EmptyText = emptyText;
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    public string Title { get; }

    /// <summary>Titre de l'onglet, avec le nombre d'éléments.</summary>
    public string Header => _items.Count == 0 ? Title : $"{Title} ({_items.Count})";

    public string EmptyText { get; }

    /// <summary>Titres des colonnes ; la troisième n'est affichée que si elle a un titre.</summary>
    public string NameHeader { get; init; } = "Nom";

    public string KindHeader { get; init; } = "Type";

    public string? ExtraHeader { get; init; }

    public bool HasExtra => ExtraHeader is not null;

    /// <summary>Faux si aucun élément ne se désactive : la colonne des cases disparaît.</summary>
    public bool CanDisable { get; init; } = true;

    public IReadOnlyList<ListAction> Actions { get; init; } = [];

    /// <summary>Éléments courants à ajouter d'un clic.</summary>
    public IReadOnlyList<Choice<Func<object>>> Templates { get; init; } = [];

    /// <summary>Texte de la liste <see cref="Templates"/>.</summary>
    public string TemplatesText { get; init; } = string.Empty;

    public bool HasTemplates => Templates.Count > 0;

    /// <summary>Ajoute des fichiers déposés ; null si la liste n'en accepte pas.</summary>
    public Action<IReadOnlyList<string>>? AddPaths { get; init; }

    public bool AcceptsPaths => AddPaths is not null;

    /// <summary>Lignes affichées : toutes, ou celles que la recherche désigne.</summary>
    public BulkCollection<AdditionRowViewModel> Rows { get; } = [];

    public int Count => _items.Count;

    /// <summary>Élément modifié à côté de la liste.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DuplicateCommand), nameof(RemoveCommand), nameof(MoveUpCommand), nameof(MoveDownCommand))]
    private AdditionRowViewModel? _selected;

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    private IReadOnlyList<AdditionRowViewModel> _selection = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MoveUpCommand), nameof(MoveDownCommand))]
    private string _search = string.Empty;

    /// <summary>Délai avant l'examen pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan EditDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin des examens en cours.</summary>
    internal Task Inspection => Task.WhenAll(_items.Select(i => i.Inspection));

    internal IReadOnlyList<AdditionRowViewModel> Items => _items;

    /// <summary>Relit le preset ; la sélection est gardée si l'élément existe encore.</summary>
    public void Load()
    {
        var models = _source.Load();
        if (models.Count == _items.Count && models.Zip(_items).All(p => p.Second.Represents(p.First)))
        {
            return;
        }

        CancelInspection();
        var model = Selected?.Model;
        _items.Clear();
        _items.AddRange(models.Select(Create));
        ShowRows();
        Selected = Rows.FirstOrDefault(r => model is not null && r.Represents(model)) ?? Rows.FirstOrDefault();
    }

    /// <summary>Ajoute des objets à la fin et choisit le premier.</summary>
    public IReadOnlyList<AdditionRowViewModel> Add(IEnumerable<object> models)
    {
        ArgumentNullException.ThrowIfNull(models);
        var rows = models.Select(Create).ToList();
        if (rows.Count > 0)
        {
            Search = string.Empty;
            _items.AddRange(rows);
            Store();
            Selected = rows[0];
            Inspect(rows);
        }

        return rows;
    }

    internal void InspectAll(TimeSpan delay = default) => Inspect(_items, delay);

    internal void CancelInspection() => _items.ForEach(i => i.CancelInspection());

    internal void OnSessionChanged() => _items.ForEach(i => i.OnSessionChanged());

    private bool HasSelection => Selected is not null;

    private bool CanMoveUp => Search.Length == 0 && Selected is { } item && _items.IndexOf(item) > 0;

    private bool CanMoveDown => Search.Length == 0 && Selected is { } item && _items.IndexOf(item) is >= 0 and var index && index < _items.Count - 1;

    [RelayCommand]
    private void AddTemplate(Choice<Func<object>>? template)
    {
        if (template is not null)
        {
            Add([template.Value()]);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Duplicate()
    {
        if (Selected is { } item)
        {
            var copy = Create(item.CloneModel());
            _items.Insert(_items.IndexOf(item) + 1, copy);
            Store();
            Selected = copy;
            Inspect([copy]);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove()
    {
        RemoveRows(Selection.Where(_items.Contains).ToList() is { Count: > 0 } several ? several : Selected is { } item ? [item] : []);
    }

    internal void RemoveRows(IReadOnlyList<AdditionRowViewModel> removed)
    {
        var index = Rows.ToList().FindIndex(removed.Contains);
        foreach (var row in removed)
        {
            row.CancelInspection();
            _items.Remove(row);
        }

        Selection = [];
        Store();
        Selected = Rows.Count == 0 ? null : Rows[Math.Clamp(index, 0, Rows.Count - 1)];
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => Move(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => Move(1);

    private void Move(int delta)
    {
        if (Selected is not { } item)
        {
            return;
        }

        var index = _items.IndexOf(item);
        _items.RemoveAt(index);
        _items.Insert(index + delta, item);
        Store();
        Selected = item;
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
    }

    private AdditionRowViewModel Create(object model)
    {
        var row = _source.Create(model);
        row.Edited = () =>
        {
            _source.Store(_items.Select(i => i.Model).ToList());
            _changed();
            Inspect([row], EditDelay);
        };
        return row;
    }

    private static void Inspect(IEnumerable<AdditionRowViewModel> rows, TimeSpan delay = default)
    {
        foreach (var row in rows.ToList())
        {
            _ = row.InspectAsync(delay);
        }
    }

    private void Store()
    {
        _source.Store(_items.Select(i => i.Model).ToList());
        ShowRows();
        _changed();
    }

    private void ShowRows()
    {
        var search = Search.Trim();
        Rows.ReplaceAll(search.Length == 0 ? _items : _items.Where(i => i.Matches(search)));
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(Count));
    }

    partial void OnSearchChanged(string value)
    {
        ShowRows();
        if (Selected is null || !Rows.Contains(Selected))
        {
            Selected = Rows.FirstOrDefault();
        }
    }
}
