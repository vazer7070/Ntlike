using Ntlike.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Linux.Packages;

/// <summary>Paquets montrés.</summary>
public enum LinuxPackageFilter
{
    All,
    Applications,

    /// <summary>Demandés, et non venus comme dépendance.</summary>
    Asked,
    Automatic,
    Kernels,
    Languages,
    Libraries,

    /// <summary>Retirés, et gardés ou retenus par le preset.</summary>
    Modified,
    Favorites,

    /// <summary>Ce qui part de l'image.</summary>
    Different,
}

/// <summary>Paquets de l'image : ce qui part, et ce que le choix emporterait avant de le faire.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Packages.LinuxInstalledView</c>.</remarks>
public sealed partial class LinuxInstalledViewModel : ObservableObject
{
    private readonly LinuxPackageChoices _choices;
    private readonly LatestTask _rowsTask = new();
    private readonly LatestTask _previewTask = new();
    private List<LinuxPackageRow> _allRows = [];
    private bool _isLoading;

    public LinuxInstalledViewModel(LinuxPackageChoices choices)
    {
        _choices = choices ?? throw new ArgumentNullException(nameof(choices));
        choices.Loaded += (_, _) => _ = _rowsTask.Start(LoadAsync);
        choices.EffectChanged += (_, _) => ShowEffect();
        choices.OptionsChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(RemoveUnused));
            OnPropertyChanged(nameof(KeepConfiguration));
        };
        choices.PropertyChanged += (_, _) => ShowState();
    }

    public bool IsBusy => _choices.IsBusy || _isLoading;

    public string EmptyText => _choices.Inventory is { Packages.Count: > 0 } && !IsBusy ? "Aucun paquet" : IsBusy && _choices.Inventory is not null ? string.Empty : _choices.EmptyText;

    public IReadOnlyList<Choice<LinuxPackageFilter>> Filters { get; } = ListFilters.With(
    [
        new(LinuxPackageFilter.All, "Tout"),
        new(LinuxPackageFilter.Applications, "Applications"),
        new(LinuxPackageFilter.Asked, "Demandés"),
        new(LinuxPackageFilter.Automatic, "Automatiques"),
        new(LinuxPackageFilter.Kernels, "Noyaux"),
        new(LinuxPackageFilter.Languages, "Langues"),
        new(LinuxPackageFilter.Libraries, "Bibliothèques"),
    ], LinuxPackageFilter.Modified, LinuxPackageFilter.Favorites, LinuxPackageFilter.Different);

    public FavoriteList Favorites => _choices.Session.Favorites["linux-packages"];

    [ObservableProperty]
    private LinuxPackageFilter _filter;

    [ObservableProperty]
    private string _searchText = string.Empty;

    public BulkCollection<LinuxPackageRow> Rows { get; } = [];

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand), nameof(RemoveAloneCommand), nameof(KeepCommand), nameof(RestoreCommand), nameof(ToggleSelectionCommand))]
    private IReadOnlyList<LinuxPackageRow> _selection = [];

    /// <summary>« 45 paquets retirés — 1,2 Go ».</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>Ce que le retrait de la sélection ajouterait : « 17 autres partiraient : a, b… — 234 Mo ».</summary>
    [ObservableProperty]
    private string _preview = string.Empty;

    /// <summary>Tous les paquets de <see cref="Preview"/>, un par ligne ; null s'il n'y en a pas.</summary>
    [ObservableProperty]
    private string? _previewDetail;

    /// <summary>Conséquence grave du retrait de la sélection, ou null.</summary>
    [ObservableProperty]
    private string? _danger;

    public bool RemoveUnused
    {
        get => Options.Packages.RemoveUnused;
        set => Set(Options.Packages.RemoveUnused, value, v => Options.Packages.RemoveUnused = v);
    }

    public bool KeepConfiguration
    {
        get => Options.Packages.KeepConfiguration;
        set => Set(Options.Packages.KeepConfiguration, value, v => Options.Packages.KeepConfiguration = v);
    }

    internal IReadOnlyList<LinuxPackageRow> AllRows => _allRows;

    internal Task Completion => Task.WhenAll(_rowsTask.Completion, _previewTask.Completion);

    private LinuxOptions Options => _choices.Session.Preset.Linux;

    private bool HasSelection => Selection.Count > 0 && _choices.Target is not null;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove() => Edit(LinuxPackageEdits.Remove, Selection);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void RemoveAlone() => Edit(LinuxPackageEdits.RemoveAlone, Selection);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Keep() => Edit(LinuxPackageEdits.Keep, Selection);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Restore() => Edit(LinuxPackageEdits.Restore, Selection);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleSelection() => Edit(Selection.All(r => r.IsRemoved) ? LinuxPackageEdits.Restore : LinuxPackageEdits.Remove, Selection);

    /// <summary>Case d'une ligne : agit sur toute la sélection si la ligne en fait partie.</summary>
    private void Choose(LinuxPackageRow row, bool isRemoved) =>
        Edit(isRemoved ? LinuxPackageEdits.Remove : LinuxPackageEdits.Restore, Selection.Contains(row) ? Selection : [row]);

    private void Edit(Action<LinuxOptions, LinuxPackageTarget, IReadOnlyCollection<string>> edit, IReadOnlyList<LinuxPackageRow> rows)
    {
        if (_choices.Target is { } target && rows.Count > 0)
        {
            edit(Options, target, Names(rows));
            _choices.Changed();
        }
    }

    private void Set(bool current, bool value, Action<bool> write)
    {
        if (current != value)
        {
            write(value);
            _choices.Changed();
        }
    }

    private async Task LoadAsync(CancellationToken token)
    {
        var rows = new List<LinuxPackageRow>();
        _isLoading = true;
        ShowState();
        if (_choices is { Inventory: { } inventory, Target: { } target })
        {
            var applications = inventory.Applications.Where(a => a.Package is not null && !a.IsHidden).ToLookup(a => a.Package, a => a.Name, StringComparer.Ordinal);
            rows = await Task.Run(() => inventory.Packages.Select(p => new LinuxPackageRow(
                p,
                applications.Contains(p.Name) ? string.Join(", ", applications[p.Name].Distinct(StringComparer.Ordinal)) : null,
                LinuxPackageModule.Dangers(p.Name, target.Family, target.Distribution).ToList(),
                Choose)).ToList(), token);
            token.ThrowIfCancellationRequested();
        }

        (_allRows, _isLoading) = (rows, false);
        Selection = [];
        ShowEffect();
        ShowRows();
        ShowState();
    }

    private void ShowState()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(EmptyText));
    }

    private void ShowEffect()
    {
        if (_choices.Target is { } target)
        {
            var (effect, request) = (_choices.Effect, _choices.Request);
            var fates = new Dictionary<string, LinuxPackageFate>(StringComparer.Ordinal);
            Add(effect.Asked, LinuxPackageFate.Removed);
            Add(effect.Alone, LinuxPackageFate.Alone);
            Add(effect.Dependents, LinuxPackageFate.Dependent);
            Add(effect.Unused, LinuxPackageFate.Unused);
            Add(request is null ? [] : target.Graph.Choose(request.Keep, request.Languages), LinuxPackageFate.Kept);
            Add(Options.Packages.Hold.Select(h => h?.Split('=')[0].Trim() ?? string.Empty), LinuxPackageFate.Held);
            foreach (var row in _allRows)
            {
                var fate = fates.GetValueOrDefault(row.Name);
                row.Show(fate, Text(row, fate, fates));
            }

            Summary = effect.Count == 0 ? $"{_allRows.Count} paquets — {FrenchFormat.Size(_allRows.Sum(r => r.Size))}" : $"{Count(effect.Count, "paquet retiré", "paquets retirés")} — {FrenchFormat.Size(effect.Size)}";

            void Add(IEnumerable<string> names, LinuxPackageFate fate)
            {
                foreach (var name in names)
                {
                    fates.TryAdd(name, fate);
                }
            }
        }
        else
        {
            Summary = string.Empty;
        }

        if (Filter is LinuxPackageFilter.Modified or LinuxPackageFilter.Different)
        {
            ShowRows();
        }

        _ = _previewTask.Start(PreviewAsync);
    }

    private static string Text(LinuxPackageRow row, LinuxPackageFate fate, Dictionary<string, LinuxPackageFate> fates)
    {
        return fate switch
        {
            LinuxPackageFate.Removed => "Retiré",
            LinuxPackageFate.Alone => "Retiré seul",
            LinuxPackageFate.Dependent => row.Package.Depends.FirstOrDefault(g => g.All(IsGone)) is { Count: > 0 } missing ? $"Avec {missing[0]}" : "Retiré",
            LinuxPackageFate.Unused => "Inutile",
            LinuxPackageFate.Kept => "Gardé",
            LinuxPackageFate.Held => "Retenu",
            _ => string.Empty,
        };

        bool IsGone(string name) => fates.GetValueOrDefault(name) is LinuxPackageFate.Removed or LinuxPackageFate.Dependent;
    }

    /// <summary>Effet qu'aurait « Retirer » sur la sélection.</summary>
    private async Task PreviewAsync(CancellationToken token)
    {
        var selected = Selection.Where(r => !r.IsRemoved).ToList();
        if (_choices.Target is not { } target || selected.Count == 0)
        {
            (Preview, PreviewDetail, Danger) = (string.Empty, null, null);
            return;
        }

        var (options, current, names) = (NtlikeJson.Clone(Options), _choices.Effect, Names(selected));
        var effect = await Task.Run(() =>
        {
            LinuxPackageEdits.Remove(options, target, names);
            return target.Effect(options);
        }, token);
        token.ThrowIfCancellationRequested();
        var others = effect.All.Except(current.All, StringComparer.Ordinal).Except(names, StringComparer.Ordinal).ToList();
        var size = FrenchFormat.Size(effect.Size - current.Size);
        Preview = others.Count == 0 ? $"{Count(names.Count, "paquet", "paquets")} — {size}"
            : $"{size}, avec {Count(others.Count, "autre paquet", "autres paquets")} : {string.Join(", ", others.Take(40))}{(others.Count > 40 ? "…" : string.Empty)}";
        PreviewDetail = others.Count == 0 ? null : string.Join(Environment.NewLine, others.Chunk(4).Take(30).Select(c => string.Join(", ", c))) + (others.Count > 120 ? "…" : string.Empty);
        var leaving = others.Concat(names).ToHashSet(StringComparer.Ordinal);
        Danger = _allRows.Where(r => r.Danger is not null && leaving.Contains(r.Name)).MaxBy(r => r.Danger!.Risk) is { Danger: { } danger } row ? $"{row.Name} : {danger.Notes}" : null;
    }

    private void ShowRows()
    {
        var search = ChecklistViewModel.Fold(SearchText.Trim());
        Rows.ReplaceAll(_allRows.Where(r => Shows(r) && (search.Length == 0 || r.Matches(search))));
        OnPropertyChanged(nameof(EmptyText));
    }

    private bool Shows(LinuxPackageRow row) => Filter switch
    {
        LinuxPackageFilter.Applications => row.Kinds.HasFlag(LinuxPackageKind.Application),
        LinuxPackageFilter.Asked => !row.Package.IsAutomatic,
        LinuxPackageFilter.Automatic => row.Package.IsAutomatic,
        LinuxPackageFilter.Kernels => row.Kinds.HasFlag(LinuxPackageKind.Kernel),
        LinuxPackageFilter.Languages => row.Kinds.HasFlag(LinuxPackageKind.Language),
        LinuxPackageFilter.Libraries => row.Kinds.HasFlag(LinuxPackageKind.Library),
        LinuxPackageFilter.Modified => row.Fate != LinuxPackageFate.Stays,
        LinuxPackageFilter.Favorites => Favorites.Contains(row.Name),
        LinuxPackageFilter.Different => row.IsRemoved,
        _ => true,
    };

    private static HashSet<string> Names(IEnumerable<LinuxPackageRow> rows) => rows.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);

    private static string Count(int count, string one, string many) => $"{count.ToString("#,##0", FrenchFormat.Culture)} {(count > 1 ? many : one)}";

    partial void OnFilterChanged(LinuxPackageFilter value) => ShowRows();

    partial void OnSearchTextChanged(string value) => ShowRows();

    partial void OnSelectionChanged(IReadOnlyList<LinuxPackageRow> value) => _ = _previewTask.Start(PreviewAsync);
}
