using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Components;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Tâches affichées.</summary>
public enum TaskFilter
{
    All,
    Active,
    Removed,
    Disabled,
    Kept,
    Modified,
    Favorites,

    /// <summary>Choix que l'image n'a pas encore.</summary>
    Different,
}

/// <summary>Tâches planifiées : retirer, désactiver, activer ou conserver celles de l'image, en créer.</summary>
public sealed partial class TasksViewModel : PageViewModel, ITaskOwner
{
    private const string TasksPath = "additions.tasks";

    private readonly RemovalCatalogs _catalogs;
    private readonly PresetSectionValidator _validator;
    private readonly PresetPathResolver _paths;
    private readonly IDialogService _dialogs;
    private readonly LatestTask _loading = new();
    private IReadOnlyList<TaskRow> _roots = [];
    private List<TaskRow> _all = [];
    private bool _hasImageTasks;
    private bool _isActive;
    private bool _isExpanding;
    private bool _isStale = true;

    public TasksViewModel(
        ProjectSession session,
        RemovalCatalogs catalogs,
        PresetSectionValidator validator,
        PresetPathResolver paths,
        IDialogService dialogs,
        IMessenger messenger)
        : base(session)
    {
        _catalogs = catalogs ?? throw new ArgumentNullException(nameof(catalogs));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        ImageStatus = new ImageStatusViewModel(session, messenger);
        Patterns = new PatternListViewModel(
        [
            Source("Retirer", "components.removeTasks", () => Session.Preset.Components.RemoveTasks),
            Source("Désactiver", "components.disableTasks", () => Session.Preset.Components.DisableTasks),
            Source("Activer", "components.enableTasks", () => Session.Preset.Components.EnableTasks),
        ], validator, OnPatternsChanged);
        ReloadWithPreset(Refresh);
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProjectSession.Mounted))
            {
                Invalidate();
            }
        };
        messenger.Register<TasksViewModel, ImageContentsChanged>(this, static (page, _) => page.Invalidate());
        BuildTree(null);
        LoadAdditions();

        PatternSource Source(string label, string path, Func<List<string>> list) =>
            new(label, path, list, @"\Microsoft\Windows\Maps\*", (pattern, _) => Task.FromResult(CountMatches(pattern)));
    }

    public override string Title => "Tâches planifiées";

    public override string Glyph => "\uE787";

    public override NavGroup Group => NavGroup.Remove;

    public override int Order => 20;

    public ImageStatusViewModel ImageStatus { get; }

    /// <summary>Onglet : 0 tâches de l'image, 1 motifs, 2 tâches à créer.</summary>
    [ObservableProperty]
    private int _selectedTab;

    public IReadOnlyList<Choice<TaskFilter>> Filters { get; } = ListFilters.With(
    [
        new(TaskFilter.All, "Toutes"),
        new(TaskFilter.Active, "Actives"),
        new(TaskFilter.Removed, "Retirées"),
        new(TaskFilter.Disabled, "Désactivées"),
        new(TaskFilter.Kept, "Conservées"),
    ], TaskFilter.Modified, TaskFilter.Favorites, TaskFilter.Different, isFeminine: true);

    public FavoriteList Favorites => Session.Favorites["tasks"];

    [ObservableProperty]
    private TaskFilter _filter = TaskFilter.All;

    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>Dossiers et tâches visibles, dans l'ordre de l'arborescence.</summary>
    public BulkCollection<TaskRow> Rows { get; } = [];

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    [NotifyCanExecuteChangedFor(nameof(DisableCommand))]
    [NotifyCanExecuteChangedFor(nameof(EnableCommand))]
    [NotifyCanExecuteChangedFor(nameof(KeepCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleSelectionCommand))]
    private IReadOnlyList<TaskRow> _selection = [];

    /// <summary>« 4 tâches retirées, 1 désactivée ».</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>Lecture impossible, ou null.</summary>
    [ObservableProperty]
    private string? _error;

    public PatternListViewModel Patterns { get; }

    /// <summary>Tâches à créer.</summary>
    public ObservableCollection<TaskAdditionRow> Additions { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveAdditionCommand))]
    [NotifyCanExecuteChangedFor(nameof(DuplicateAdditionCommand))]
    private TaskAdditionRow? _selectedAddition;

    /// <summary>Fin de la lecture en cours.</summary>
    internal Task Loading => _loading.Completion;

    /// <summary>Tous les dossiers et tâches, sans filtre.</summary>
    internal IReadOnlyList<TaskRow> AllRows => _all;

    public override async Task OnActivatedAsync()
    {
        _isActive = true;
        Refresh();
        if (_isStale)
        {
            await _loading.Start(token => LoadAsync(refresh: false, token));
        }
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        _loading.Cancel();
        Patterns.Cancel();
    }

    [RelayCommand]
    private Task Reload() => _loading.Start(token => LoadAsync(refresh: true, token));

    private bool HasSelection() => Selection.Count > 0;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove() => Edit(Selection, RemovalListEditor.Remove, null, RemovalListEditor.Restore);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Disable() => Edit(Selection, null, RemovalListEditor.Remove, RemovalListEditor.Restore);

    /// <summary>Active les tâches ; ce qui les retire ou les désactive est levé.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Enable() => Edit(Selection, RemovalListEditor.Restore, RemovalListEditor.Restore, RemovalListEditor.Remove);

    /// <summary>Protège les tâches du retrait, et de la désactivation si un motif ou un ensemble les désactive.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Keep()
    {
        var disabled = Selection.Where(r => r.Disabling != RemovalState.None).ToList();
        Edit(Selection, RemovalListEditor.KeepAll, null, changed: Edit(disabled, null, RemovalListEditor.KeepAll, notify: false));
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Restore() => Edit(Selection, RemovalListEditor.Restore, RemovalListEditor.Restore, RemovalListEditor.Restore);

    /// <summary>Espace : retire la sélection, ou la rétablit si elle l'est déjà.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleSelection() => ((ITaskOwner)this).ToggleRemoved(Selection[0]);

    [RelayCommand]
    private void ExpandAll() => SetExpanded(_ => true);

    [RelayCommand]
    private void CollapseAll() => SetExpanded(_ => false);

    [RelayCommand]
    private void AddTask() => AddAdditions([new ScheduledTaskAddition { Name = UniqueName(@"\Nouvelle tâche") }]);

    /// <summary>Ajoute une tâche par fichier XML choisi, nommée d'après le fichier.</summary>
    [RelayCommand]
    private void ImportTasks() => AddAdditions(_dialogs.OpenFiles("Tâches exportées", TaskAdditionRow.XmlFilter, _paths.PresetDirectory)
        .Select(f => new ScheduledTaskAddition { Name = '\\' + WinPath.GetFileNameWithoutExtension(f), XmlFile = _paths.ToPortablePath(f) }).ToList());

    private bool HasAddition() => SelectedAddition is not null;

    [RelayCommand(CanExecute = nameof(HasAddition))]
    private void DuplicateAddition()
    {
        if (SelectedAddition?.Task is { } task)
        {
            AddAdditions(
            [
                new ScheduledTaskAddition
                {
                    Name = UniqueName(task.Name),
                    XmlFile = task.XmlFile,
                    Program = task.Program,
                    Arguments = task.Arguments,
                    Trigger = task.Trigger,
                    Time = task.Time,
                    RunAs = task.RunAs,
                    HighestPrivileges = task.HighestPrivileges,
                    Enabled = task.Enabled,
                },
            ]);
        }
    }

    [RelayCommand(CanExecute = nameof(HasAddition))]
    private void RemoveAddition()
    {
        if (SelectedAddition is not { } row)
        {
            return;
        }

        var index = Additions.IndexOf(row);
        Session.Preset.Additions.Tasks.Remove(row.Task);
        Additions.Remove(row);
        SelectedAddition = Additions.Count == 0 ? null : Additions[Math.Min(index, Additions.Count - 1)];
        OnAdditionsChanged();
    }

    void ITaskOwner.ToggleRemoved(TaskRow row) =>
        Edit(Selection.Contains(row) ? Selection : [row], row.IsRemovalAsked ? RemovalListEditor.Restore : RemovalListEditor.Remove, null, row.IsRemovalAsked ? null : RemovalListEditor.Restore);

    void ITaskOwner.ToggleDisabled(TaskRow row) =>
        Edit(Selection.Contains(row) ? Selection : [row], null, row.IsDisablingAsked ? RemovalListEditor.Restore : RemovalListEditor.Remove, row.IsDisablingAsked ? null : RemovalListEditor.Restore);

    void ITaskOwner.OnExpandedChanged()
    {
        if (!_isExpanding)
        {
            ApplyFilter();
        }
    }

    partial void OnSelectedTabChanged(int value) => Patterns.IsVisible = value == 1;

    partial void OnFilterChanged(TaskFilter value) => ApplyFilter();

    public override bool ShowItem(string path, string text)
    {
        (SelectedTab, Filter, SearchText) = (0, TaskFilter.All, text);
        return true;
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    /// <param name="removal">Modification de <c>removeTasks</c>, ou null.</param>
    /// <param name="disabling">Modification de <c>disableTasks</c>, ou null.</param>
    /// <param name="enabling">Modification de <c>enableTasks</c>, ou null.</param>
    private bool Edit(
        IReadOnlyList<TaskRow> rows,
        Func<List<string>, IReadOnlyList<RemovalTarget>, IReadOnlyList<RemovalUnit>, IReadOnlyList<BundlePatterns>, bool>? removal,
        Func<List<string>, IReadOnlyList<RemovalTarget>, IReadOnlyList<RemovalUnit>, IReadOnlyList<BundlePatterns>, bool>? disabling,
        Func<List<string>, IReadOnlyList<RemovalTarget>, IReadOnlyList<RemovalUnit>, IReadOnlyList<BundlePatterns>, bool>? enabling = null,
        bool notify = true,
        bool changed = false)
    {
        // Le motif d'un dossier couvre déjà ce qu'il contient.
        var targets = rows.Where(r => !Ancestors(r).Any(rows.Contains)).Select(r => r.Target).ToList();
        var universe = _all.Where(r => !r.IsFolder).SelectMany(r => r.Target.Units).ToList();
        var active = _catalogs.Active(Session.Preset);
        var components = Session.Preset.Components;
        changed |= removal?.Invoke(components.RemoveTasks, targets, universe, RemovalCatalogs.PatternsOf(active, b => b.RemoveTasks)) == true;
        changed |= disabling?.Invoke(components.DisableTasks, targets, universe, RemovalCatalogs.PatternsOf(active, b => b.DisableTasks)) == true;
        changed |= enabling?.Invoke(components.EnableTasks, targets, universe, []) == true;
        if (changed && notify)
        {
            OnPatternsChanged();
        }

        return changed;
    }

    private static IEnumerable<TaskRow> Ancestors(TaskRow row)
    {
        for (var parent = row.Parent; parent is not null; parent = parent.Parent)
        {
            yield return parent;
        }
    }

    private void OnPatternsChanged()
    {
        Session.MarkDirty();
        RefreshChoices();
    }

    /// <summary>Relit le preset.</summary>
    private void Refresh()
    {
        if (!_hasImageTasks)
        {
            BuildTree(null);
        }

        RefreshChoices();
        ApplyFilter();
        LoadAdditions();
    }

    private void Invalidate()
    {
        _isStale = true;
        if (_isActive)
        {
            _ = _loading.Start(token => LoadAsync(refresh: false, token));
        }
    }

    private async Task LoadAsync(bool refresh, CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            Error = null;
            IReadOnlyList<ImageTaskInfo>? tasks = null;
            if (Session.Mounted is { } image)
            {
                try
                {
                    tasks = await Session.Contents.GetTasksAsync(image, refresh, cancellationToken);
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    Error = RemoveText.Of(ex);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            BuildTree(tasks);
            _isStale = false;
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested || !_isActive)
            {
                IsBusy = false;
            }
        }
    }

    /// <param name="tasks">Tâches de l'image, ou null : tâches connues, celles des ensembles et celles citées par le preset.</param>
    private void BuildTree(IReadOnlyList<ImageTaskInfo>? tasks)
    {
        _hasImageTasks = tasks is not null;
        var expanded = _all.Where(r => r.IsExpanded).Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var isFirst = _all.Count == 0;
        _roots = TaskTree.Build(this, tasks ?? KnownPaths().Select(p => new ImageTaskInfo(p)), tasks is not null);
        _all = Flatten(_roots).ToList();
        SetExpanded(r => isFirst ? r.Level < 2 : expanded.Contains(r.Path));
        RefreshChoices();
    }

    private IEnumerable<string> KnownPaths()
    {
        var components = Session.Preset.Components;
        return KnownTasks.Paths
            .Concat(_catalogs.Bundles.Entries.SelectMany(b => b.RemoveTasks.Concat(b.DisableTasks)))
            .Concat(components.RemoveTasks)
            .Concat(components.DisableTasks)
            .Concat(components.EnableTasks)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(RemovalPatterns.Bare)
            .Where(p => p.StartsWith('\\') && !Wildcard.HasWildcards(p));
    }

    private static IEnumerable<TaskRow> Flatten(IEnumerable<TaskRow> rows) => rows.SelectMany(r => Flatten(r.Children).Prepend(r));

    private void SetExpanded(Func<TaskRow, bool> isExpanded)
    {
        _isExpanding = true;
        foreach (var row in _all.Where(r => r.IsFolder))
        {
            row.IsExpanded = isExpanded(row);
        }

        _isExpanding = false;
        ApplyFilter();
    }

    private void RefreshChoices()
    {
        var active = _catalogs.Active(Session.Preset);
        var components = Session.Preset.Components;
        var removal = new RemovalRules(components.RemoveTasks, RemovalCatalogs.PatternsOf(active, b => b.RemoveTasks));
        var disabling = new RemovalRules(components.DisableTasks, RemovalCatalogs.PatternsOf(active, b => b.DisableTasks));
        var enabling = new RemovalRules(components.EnableTasks, []);
        var outcome = new RemovalOutcome(Session.Preset, _catalogs.Bundles);
        foreach (var row in _all)
        {
            row.SetVerdicts(
                outcome.Apply(RemovalListEditor.Evaluate(row.Target, removal), row.Target, RemovalList.Tasks),
                outcome.Apply(RemovalListEditor.Evaluate(row.Target, disabling), row.Target, RemovalList.DisabledTasks),
                RemovalListEditor.Evaluate(row.Target, enabling));
        }

        var tasks = _all.Where(r => !r.IsFolder).ToList();
        var removed = tasks.Count(r => r.Removal == RemovalState.Removed);
        var disabled = tasks.Count(r => r.Disabling == RemovalState.Removed && r.Removal != RemovalState.Removed);
        var enabled = tasks.Count(r => r.IsEnabling);
        Summary = $"{RemoveText.Count(removed, "tâche retirée", "tâches retirées")}, {RemoveText.Count(disabled, "désactivée", "désactivées")}"
            + (enabled == 0 ? string.Empty : $", {RemoveText.Count(enabled, "activée", "activées")}");
        Patterns.Refresh();
    }

    private void ApplyFilter()
    {
        var terms = ChecklistViewModel.Fold(SearchText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var isFiltered = terms.Length > 0 || Filter != TaskFilter.All;
        Rows.ReplaceAll(Visible(_roots));

        List<TaskRow> Visible(IEnumerable<TaskRow> rows)
        {
            var result = new List<TaskRow>();
            foreach (var row in rows)
            {
                if (!row.IsFolder)
                {
                    if (!isFiltered || (Passes(row) && row.MatchesSearch(terms)))
                    {
                        result.Add(row);
                    }

                    continue;
                }

                // Pendant une recherche, seuls les dossiers utiles restent, ouverts.
                var children = isFiltered || row.IsExpanded ? Visible(row.Children) : [];
                if (!isFiltered || children.Count > 0)
                {
                    result.Add(row);
                    result.AddRange(children);
                }
            }

            return result;
        }
    }

    private bool Passes(TaskRow row) => Filter switch
    {
        TaskFilter.Active => row.Task!.Enabled,
        TaskFilter.Removed => row.Removal == RemovalState.Removed,
        TaskFilter.Disabled => row.Disabling == RemovalState.Removed,
        TaskFilter.Kept => row.IsKept,
        TaskFilter.Modified => row.Removal != RemovalState.None || row.Disabling != RemovalState.None || row.IsEnabling,
        TaskFilter.Favorites => Favorites.Contains(row.Path),
        TaskFilter.Different => _hasImageTasks && (row.Removal == RemovalState.Removed || (row.Disabling == RemovalState.Removed && row.Task!.Enabled) || (row.IsEnabling && !row.Task!.Enabled)),
        _ => true,
    };

    private int? CountMatches(string pattern) =>
        _hasImageTasks ? _all.Where(r => !r.IsFolder).Count(r => r.Target.Units[0].Matches(pattern)) : null;

    private void LoadAdditions()
    {
        var tasks = Session.Preset.Additions.Tasks;
        if (!tasks.SequenceEqual(Additions.Select(r => r.Task)))
        {
            Additions.Clear();
            foreach (var task in tasks)
            {
                Additions.Add(CreateRow(task));
            }

            SelectedAddition = Additions.FirstOrDefault();
        }

        CheckAdditions();
    }

    private TaskAdditionRow CreateRow(ScheduledTaskAddition task) => new(task, _dialogs, _paths, OnAdditionsChanged);

    private void AddAdditions(IReadOnlyList<ScheduledTaskAddition> tasks)
    {
        if (tasks.Count == 0)
        {
            return;
        }

        foreach (var task in tasks)
        {
            Session.Preset.Additions.Tasks.Add(task);
            Additions.Add(CreateRow(task));
        }

        SelectedAddition = Additions[^1];
        OnAdditionsChanged();
    }

    private void OnAdditionsChanged()
    {
        Session.MarkDirty();
        CheckAdditions();
    }

    private void CheckAdditions()
    {
        var issues = _validator.Validate(TasksPath);
        for (var i = 0; i < Additions.Count; i++)
        {
            var path = $"{TasksPath}[{i}]";
            Additions[i].Problem = Additions[i].FindProblem()
                ?? issues.Where(x => x.Path == path || x.Path!.StartsWith(path + '.', StringComparison.Ordinal)).MaxBy(x => x.Severity)?.Message;
        }
    }

    private string UniqueName(string name)
    {
        var result = name;
        for (var i = 2; Additions.Any(a => string.Equals(a.Name, result, StringComparison.OrdinalIgnoreCase)); i++)
        {
            result = $"{name} {i}";
        }

        return result;
    }
}
