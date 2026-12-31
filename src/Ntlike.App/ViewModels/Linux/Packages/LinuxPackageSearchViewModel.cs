using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Downloads;
using Ntlike.Core.Linux.Packages;

namespace Ntlike.App.ViewModels.Linux.Packages;

/// <summary>Paquet des dépôts, à cocher.</summary>
public sealed partial class LinuxAvailablePackageRow(LinuxAvailablePackage package, Action<LinuxAvailablePackageRow> changed) : ObservableObject
{
    [ObservableProperty]
    private bool _isChecked;

    /// <summary>Déjà dans le preset.</summary>
    [ObservableProperty]
    private bool _isAdded;

    public LinuxAvailablePackage Package { get; } = package;

    public string Name => Package.Name;

    public string Version => Package.Version;

    /// <summary>Ordre de la colonne : les nombres comme des nombres.</summary>
    public NaturalText? VersionOrder => NaturalText.Of(Version);

    public string Section => Package.Section;

    public string Summary => Package.Summary;

    /// <summary>Place prise une fois installé, en octets.</summary>
    public long Size => Package.Size;

    public string? SizeText => Package.Size > 0 ? DownloadText.Size(Package.Size) : null;

    partial void OnIsCheckedChanged(bool value) => changed(this);
}

/// <summary>Recherche dans les dépôts de l'image, par-dessus la page qui l'ouvre.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Packages.LinuxPackageSearchView</c>.</remarks>
public sealed partial class LinuxPackageSearchViewModel : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly LatestTask _search = new();
    private readonly LatestTask _load = new();
    private readonly List<LinuxAvailablePackageRow> _checked = [];
    private Dictionary<string, LinuxAvailablePackageRow> _rows = [];
    private LinuxPackageIndex? _index;
    private Action<IReadOnlyList<LinuxAvailablePackage>> _add = _ => { };
    private Func<string, bool> _isAdded = _ => false;

    public LinuxPackageSearchViewModel(ProjectSession session, LinuxAvailablePackages source)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        Source = source ?? throw new ArgumentNullException(nameof(source));
        source.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(source.IsReading) or nameof(source.Error))
            {
                RefreshCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(EmptyText));
            }
        };
        source.Changed += (_, _) => Load();
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ProjectSession.LinuxImage))
            {
                Close();
                RefreshCommand.NotifyCanExecuteChanged();
            }
        };
        session.PresetReplaced += (_, _) => Close();
    }

    /// <summary>Lecture des dépôts.</summary>
    public LinuxAvailablePackages Source { get; }

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _searchText = string.Empty;

    public BulkCollection<LinuxAvailablePackageRow> Rows { get; } = [];

    /// <summary>« 82 107 paquets, lus le 24/12/2026 04:20 » ; null tant que rien n'est lu.</summary>
    public string? Status => _index is not { } index ? null : string.Create(
        CultureInfo.GetCultureInfo("fr-FR"), $"{index.Packages.Count:N0} paquets{(index.IsPartial ? " (liste incomplète)" : string.Empty)}, lus le {index.Date.LocalDateTime:g}");

    public string EmptyText => _session.LinuxImage is null ? "Aucune image" : Source.IsReading ? string.Empty : _index is null ? "Dépôts non lus" : "Aucun paquet";

    public string AddText => _checked.Count > 1 ? $"Ajouter ({_checked.Count})" : "Ajouter";

    /// <summary>Fin de la lecture et de la recherche en cours.</summary>
    internal Task Completion => Task.WhenAll(_load.Completion, _search.Completion);

    private bool CanAdd => _checked.Count > 0;

    private bool CanRefresh => _session.LinuxImage is not null && !Source.IsReading;

    /// <summary>Ouvre la recherche ; la première fois, les dépôts sont lus.</summary>
    /// <param name="text">Recherche proposée.</param>
    /// <param name="isAdded">Paquet déjà choisi.</param>
    /// <param name="add">Reçoit les paquets cochés.</param>
    public Task OpenAsync(string? text, Func<string, bool> isAdded, Action<IReadOnlyList<LinuxAvailablePackage>> add)
    {
        (_isAdded, _add) = (isAdded, add);
        Uncheck();
        SearchText = text?.Trim() ?? string.Empty;
        IsOpen = true;
        return _load.Start(async token =>
        {
            var index = await Source.FindAsync();
            token.ThrowIfCancellationRequested();
            Show(index);
            if (index is null && CanRefresh)
            {
                await Source.ReadAsync();
            }
        });
    }

    [RelayCommand]
    private void Close()
    {
        IsOpen = false;
        _load.Cancel();
        _search.Cancel();
        Source.Cancel();
        Uncheck();
    }

    /// <summary>Lit de nouveau les dépôts.</summary>
    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() => Source.ReadAsync();

    [RelayCommand]
    private void CancelReading() => Source.Cancel();

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        var packages = _checked.ConvertAll(r => r.Package);
        Close();
        _add(packages);
    }

    /// <summary>Double-clic sur une ligne : elle est ajoutée avec celles qui sont cochées.</summary>
    [RelayCommand]
    private void AddRow(LinuxAvailablePackageRow? row)
    {
        if (row is not null)
        {
            row.IsChecked = true;
            Add();
        }
    }

    private void Load()
    {
        if (IsOpen)
        {
            _ = _load.Start(async token =>
            {
                var index = await Source.FindAsync();
                token.ThrowIfCancellationRequested();
                Show(index);
            });
        }
    }

    private void Show(LinuxPackageIndex? index)
    {
        if (!ReferenceEquals(index, _index))
        {
            var names = _checked.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
            _index = index;
            _checked.Clear();
            _rows = index?.Packages.ToDictionary(p => p.Name, p => new LinuxAvailablePackageRow(p, OnChecked), StringComparer.Ordinal) ?? [];
            foreach (var row in names.Select(_rows.GetValueOrDefault).OfType<LinuxAvailablePackageRow>())
            {
                row.IsChecked = true;
            }

            OnChecked(null);
        }

        foreach (var row in _rows.Values)
        {
            row.IsAdded = _isAdded(row.Name);
        }

        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(EmptyText));
        StartSearch();
    }

    private void StartSearch() => _ = _search.Start(async token =>
    {
        var (index, rows, text) = (_index, _rows, SearchText);
        var found = index is null ? [] : await Task.Run(() => index.Search(text).Select(p => rows[p.Name]).ToList(), token);
        token.ThrowIfCancellationRequested();
        Rows.ReplaceAll(found);
        OnPropertyChanged(nameof(EmptyText));
    });

    private void OnChecked(LinuxAvailablePackageRow? row)
    {
        if (row is { IsChecked: true })
        {
            _checked.Add(row);
        }
        else if (row is not null)
        {
            _checked.Remove(row);
        }

        OnPropertyChanged(nameof(AddText));
        AddCommand.NotifyCanExecuteChanged();
    }

    private void Uncheck()
    {
        foreach (var row in _checked.ToList())
        {
            row.IsChecked = false;
        }
    }

    partial void OnSearchTextChanged(string value) => StartSearch();
}
