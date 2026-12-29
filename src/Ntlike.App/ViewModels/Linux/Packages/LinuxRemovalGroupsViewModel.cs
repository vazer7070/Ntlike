using Ntlike.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;

namespace Ntlike.App.ViewModels.Linux.Packages;

/// <summary>Groupes montrés.</summary>
public enum LinuxGroupFilter
{
    InImage,
    All,
    Modified,
    Favorites,

    /// <summary>Retraits que l'image n'a pas encore.</summary>
    Different,
}

/// <summary>Groupe du catalogue à retirer.</summary>
public sealed partial class LinuxRemovalGroupRow : ObservableObject
{
    private readonly Func<bool> _read;
    private readonly Action<bool> _write;
    private readonly string _search;

    internal LinuxRemovalGroupRow(LinuxRemovalGroup group, Func<bool> read, Action<bool> write)
    {
        Group = group;
        _read = read;
        _write = write;
        _search = ChecklistViewModel.Fold($"{group.Id} {group.Name} {group.Category} {group.Notes}");
    }

    public LinuxRemovalGroup Group { get; }

    public string Name => Group.Name;

    public string Category => Group.Category ?? string.Empty;

    public RiskLevel Risk => Group.Risk;

    public string? Notes => Group.Notes;

    /// <summary>Paquets qui partiraient, ou null si l'image n'est pas lue.</summary>
    [ObservableProperty]
    private int? _count;

    /// <summary>Place libérée : paquets, fichiers et snaps.</summary>
    [ObservableProperty]
    private long? _size;

    /// <summary>Noms des paquets, des snaps et des chemins.</summary>
    [ObservableProperty]
    private string _content = string.Empty;

    /// <summary>Présent dans l'image, ou image inconnue.</summary>
    [ObservableProperty]
    private bool _isInImage = true;

    [ObservableProperty]
    private bool _isExpanded;

    public bool IsRemoved
    {
        get => _read();
        set
        {
            if (value != _read())
            {
                _write(value);
            }
        }
    }

    internal bool Matches(string foldedSearch) => _search.Contains(foldedSearch, StringComparison.Ordinal);

    internal void Reload() => OnPropertyChanged(nameof(IsRemoved));
}

/// <summary>Groupes à retirer, avec leur place dans l'image.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Packages.LinuxRemovalGroupsView</c>.</remarks>
public sealed partial class LinuxRemovalGroupsViewModel : ObservableObject
{
    private readonly LinuxPackageChoices _choices;
    private readonly LatestTask _measure = new();
    private List<LinuxRemovalGroupRow> _allRows = [];

    public LinuxRemovalGroupsViewModel(LinuxPackageChoices choices)
    {
        _choices = choices ?? throw new ArgumentNullException(nameof(choices));
        choices.Loaded += (_, _) => _ = _measure.Start(MeasureAsync);
        choices.OptionsChanged += (_, _) => Load();
        Load();
    }

    public IReadOnlyList<Choice<LinuxGroupFilter>> Filters { get; } = ListFilters.With(
        [new(LinuxGroupFilter.InImage, "Dans l'image"), new(LinuxGroupFilter.All, "Tout")],
        LinuxGroupFilter.Modified, LinuxGroupFilter.Favorites, LinuxGroupFilter.Different);

    public FavoriteList Favorites => _choices.Session.Favorites["linux-groups"];

    [ObservableProperty]
    private LinuxGroupFilter _filter;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    public BulkCollection<LinuxRemovalGroupRow> Rows { get; } = [];

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleSelectionCommand))]
    private IReadOnlyList<LinuxRemovalGroupRow> _selection = [];

    internal IReadOnlyList<LinuxRemovalGroupRow> AllRows => _allRows;

    internal Task Completion => _measure.Completion;

    private List<string> Ids => _choices.Session.Preset.Linux.Packages.RemoveGroups;

    private bool HasSelection => Selection.Count > 0;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleSelection() => Write(Selection, !Selection.All(r => r.IsRemoved));

    private void Write(IReadOnlyList<LinuxRemovalGroupRow> rows, bool isRemoved)
    {
        foreach (var id in rows.Select(r => r.Group.Id))
        {
            Ids.RemoveAll(i => i == id);
            if (isRemoved)
            {
                Ids.Add(id);
            }
            else if (id == LinuxRemovalRequest.SnapdGroup)
            {
                _choices.Session.Preset.Linux.Snaps.RemoveSnapd = false;
            }
        }

        _choices.Changed();
    }

    /// <summary>Lignes du catalogue, puis identifiants inconnus écrits dans le preset.</summary>
    private void Load()
    {
        var known = LinuxPackageCatalog.Default.RemovalGroups;
        var unknown = Ids.Where(id => known.All(g => g.Id != id)).Distinct(StringComparer.Ordinal).ToList();
        if (_allRows.Count != known.Count + unknown.Count || !_allRows.Skip(known.Count).Select(r => r.Group.Id).SequenceEqual(unknown))
        {
            _allRows = [.. _allRows.Count == 0 ? known.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).Select(Create) : _allRows.Take(known.Count), .. unknown.Select(id => Create(new LinuxRemovalGroup { Id = id, Name = id }))];
        }

        _allRows.ForEach(r => r.Reload());
        ShowRows();
    }

    private LinuxRemovalGroupRow Create(LinuxRemovalGroup group)
    {
        LinuxRemovalGroupRow? row = null;
        return row = new LinuxRemovalGroupRow(
            group,
            () => Ids.Contains(group.Id) || (group.Id == LinuxRemovalRequest.SnapdGroup && _choices.Session.Preset.Linux.Snaps.RemoveSnapd),
            value => Write(Selection.Contains(row) ? Selection : [row!], value));
    }

    private async Task MeasureAsync(CancellationToken token)
    {
        if (_choices is not { Inventory: { } inventory, Target: { } target })
        {
            foreach (var row in _allRows)
            {
                (row.Count, row.Size, row.Content, row.IsInImage) = (null, null, string.Empty, true);
            }

            ShowRows();
            return;
        }

        IsBusy = true;
        try
        {
            var languages = LinuxRemovalRequest.KeptLanguages(_choices.Session.Preset.Linux);
            var rows = _allRows.ToList();
            var groups = rows.ConvertAll(r => r.Group);
            var files = await _choices.ReadAsync("group-files:" + string.Join(' ', languages), (root, t) => groups.ToDictionary(g => g, g => LinuxFileSizes.Measure(root, g.Exclude.Concat(g.Files), g.Include, languages, t)), token) ?? [];
            var measures = await Task.Run(() => groups.ConvertAll(g => Measure(g, inventory, target, languages, files.GetValueOrDefault(g))), token);
            token.ThrowIfCancellationRequested();
            foreach (var (row, (count, size, content)) in rows.Zip(measures))
            {
                (row.Count, row.Size, row.Content, row.IsInImage) = (count, size, content, size > 0 || count > 0);
            }

            ShowRows();
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    }

    private static (int Count, long Size, string Content) Measure(LinuxRemovalGroup group, LinuxPackageInventory inventory, LinuxPackageTarget target, IReadOnlyList<string> languages, long files)
    {
        if (!group.AppliesTo(target.Family, target.Distribution, target.Architecture))
        {
            return default;
        }

        var effect = target.Graph.Effect(target.Graph.Choose(group.Patterns(target.Family, target.Distribution), languages));

        // « * » : leur dossier fait partie des fichiers du groupe.
        var snaps = group.Snaps.Contains("*") ? [] : inventory.Snaps.Where(s => group.Snaps.Contains(s.Name)).ToList();
        var flatpaks = group.Flatpaks.Contains("*") ? [] : inventory.Flatpaks.Where(f => group.Flatpaks.Contains(f.Id)).ToList();
        var content = effect.All.Concat(snaps.Select(s => $"{s.Name} (snap)")).Concat(flatpaks.Select(f => f.Id)).Concat(files > 0 ? group.Exclude.Concat(group.Files) : []);
        return (effect.Count, effect.Size + files + snaps.Sum(s => s.Size) + flatpaks.Sum(f => f.Size), string.Join(", ", content));
    }

    private void ShowRows()
    {
        var search = ChecklistViewModel.Fold(SearchText.Trim());
        Rows.ReplaceAll(_allRows.Where(r => Shows(r) && (search.Length == 0 || r.Matches(search))));
    }

    private bool Shows(LinuxRemovalGroupRow row) => Filter switch
    {
        LinuxGroupFilter.All => true,
        LinuxGroupFilter.Modified => row.IsRemoved,
        LinuxGroupFilter.Favorites => Favorites.Contains(row.Group.Id),
        LinuxGroupFilter.Different => row is { IsRemoved: true, IsInImage: true, Count: not null },
        _ => row.IsInImage || row.IsRemoved,
    };

    partial void OnFilterChanged(LinuxGroupFilter value) => ShowRows();

    partial void OnSearchTextChanged(string value) => ShowRows();
}
