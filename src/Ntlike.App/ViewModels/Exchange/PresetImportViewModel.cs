using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Exchange;

/// <summary>Réglage importé, à cocher.</summary>
public sealed partial class ImportRow : ObservableObject
{
    private readonly Action _changed;

    [ObservableProperty]
    private bool _isChecked;

    internal ImportRow(PresetMergeItem item, bool isChecked, Action changed)
    {
        Item = item;
        _isChecked = isChecked;
        _changed = changed;
    }

    public PresetMergeItem Item { get; }

    public string Name => Item.Name;

    public string ToolTip => ExchangeWindowViewModel.ToolTipOf(Name, Item.Path);

    public string Current => Item.CurrentText ?? string.Empty;

    public string Other => Item.IsRemoval && string.IsNullOrEmpty(Item.OtherText) ? "retiré" : Item.OtherText ?? string.Empty;

    /// <summary>Le preset a déjà choisi une autre valeur.</summary>
    public bool IsConflict => Item.IsConflict;

    internal bool Matches(string search) => ExchangeWindowViewModel.Matches(search, Name, Item.Path, Current, Other);

    partial void OnIsCheckedChanged(bool value) => _changed();
}

/// <summary>Partie du preset à importer.</summary>
public sealed partial class ImportPart : ObservableObject
{
    private readonly PresetPart _part;
    private readonly Func<string, PresetMergeMode, IReadOnlyList<PresetMergeItem>> _read;
    private bool _updating;
    private string _search = string.Empty;

    [ObservableProperty]
    private PresetMergeMode _mode;

    /// <summary>Réglages montrés : tous, ou ceux que la recherche trouve.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChecked))]
    [NotifyPropertyChangedFor(nameof(CountText))]
    [NotifyPropertyChangedFor(nameof(HasConflicts))]
    private IReadOnlyList<ImportRow> _rows = [];

    internal ImportPart(PresetPart part, PresetMergeMode mode, Func<string, PresetMergeMode, IReadOnlyList<PresetMergeItem>> read)
    {
        _part = part;
        _mode = mode;
        _read = read;
        Load();
    }

    public static IReadOnlyList<Choice<PresetMergeMode>> Modes { get; } =
    [
        new(PresetMergeMode.Complete, "Compléter"),
        new(PresetMergeMode.Replace, "Remplacer"),
    ];

    /// <summary>Tous les réglages de la partie, dans l'ordre des pages.</summary>
    public IReadOnlyList<ImportRow> All { get; private set; } = [];

    public string Id => _part.Id;

    public string Title => _part.Title;

    public string CountText => $"{Rows.Count(r => r.IsChecked)}/{Rows.Count}";

    public bool HasConflicts => Rows.Any(r => r.IsConflict);

    /// <summary>Tout, rien, ou une partie (null) des réglages montrés.</summary>
    public bool? IsChecked
    {
        get => Rows.Count > 0 && Rows.All(r => r.IsChecked) ? true : Rows.Any(r => r.IsChecked) ? null : false;
        set
        {
            _updating = true;
            foreach (var row in Rows)
            {
                row.IsChecked = value ?? false;
            }

            _updating = false;
            Refresh();
        }
    }

    partial void OnModeChanged(PresetMergeMode value) => Load();

    /// <summary>En complétant, une valeur déjà choisie dans le preset reste, sauf si on coche l'autre.</summary>
    private void Load()
    {
        All = PresetNames.InPageOrder(_read(Id, Mode), i => i.Path).Select(i => new ImportRow(i, Mode == PresetMergeMode.Replace || !i.IsConflict, Refresh)).ToList();
        Find(_search);
    }

    /// <summary>Ne montre que les réglages trouvés ; tous si la recherche est vide ou trouve la partie elle-même.</summary>
    internal void Find(string search)
    {
        _search = search;
        Rows = string.IsNullOrWhiteSpace(search) || ExchangeWindowViewModel.Matches(search, Title) ? All : All.Where(r => r.Matches(search)).ToList();
    }

    private void Refresh()
    {
        if (!_updating)
        {
            OnPropertyChanged(nameof(IsChecked));
            OnPropertyChanged(nameof(CountText));
        }
    }
}

/// <summary>Fenêtre « Importer » : ce qu'un fichier apporte, réglage par réglage, avant de toucher au preset.</summary>
public sealed partial class PresetImportViewModel : ExchangeWindowViewModel
{
    private readonly Preset _current;
    private readonly IDialogService _dialogs;
    private readonly Func<Task<PresetImport>>? _readWifiKeys;
    private PresetImport _import;

    [ObservableProperty]
    private ImportPart? _selectedPart;

    /// <summary>Nom, chemin ou valeur cherchés dans toutes les parties.</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>Onglet « Remarques » ou « Non repris » ouvert d'office quand il n'y a rien à importer.</summary>
    [ObservableProperty]
    private int _selectedTab;

    /// <param name="import">Contenu lu.</param>
    /// <param name="current">Preset qui le reçoit ; il n'est pas modifié.</param>
    /// <param name="dialogs">Boîtes de dialogue.</param>
    /// <param name="readWifiKeys">Relit la source avec les clés Wi-Fi ; null si elle n'en a pas.</param>
    public PresetImportViewModel(PresetImport import, Preset current, IDialogService dialogs, Func<Task<PresetImport>>? readWifiKeys = null)
    {
        _import = import ?? throw new ArgumentNullException(nameof(import));
        _current = current ?? throw new ArgumentNullException(nameof(current));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _readWifiKeys = readWifiKeys;
        Load();
        _selectedTab = Parts.Count > 0 ? 0 : NotImported.Count > 0 ? 1 : Issues.Count > 0 ? 2 : 0;
    }

    public override string Title => "Importer : " + char.ToLowerInvariant(PresetImport.Label(_import.Kind)[0]) + PresetImport.Label(_import.Kind)[1..];

    public override string Source => _import.Source;

    public ObservableCollection<ImportPart> Parts { get; } = [];

    /// <summary>Parties montrées : toutes, ou celles où la recherche trouve un réglage.</summary>
    public IReadOnlyList<ImportPart> ShownParts { get; private set; } = [];

    /// <summary>La recherche ne trouve rien.</summary>
    public bool IsNotFound => Parts.Count > 0 && ShownParts.Count == 0;

    public bool IsEmpty => Parts.Count == 0;

    public IReadOnlyList<NotImportedItem> NotImported => _import.NotImported;

    public string NotImportedTitle => $"Non repris ({NotImported.Count})";

    public IReadOnlyList<ValidationIssue> Issues => [.. PresetMerger.Check(_current, _import.Preset), .. _import.Issues];

    public string IssuesTitle => $"Remarques ({Issues.Count})";

    /// <summary>La source a des réseaux Wi-Fi dont les clés n'ont pas été lues.</summary>
    public bool CanReadWifiKeys => _readWifiKeys is not null && _import.Preset.Additions.WifiProfiles.Any(p => p.Security != WifiSecurity.Open && p.Key is null);

    /// <summary>Preset complété ; null tant que l'utilisateur n'a pas validé.</summary>
    public PresetMergeResult? Result { get; private set; }

    private void Load()
    {
        var known = Parts.ToDictionary(p => p.Id, StringComparer.Ordinal);
        Parts.Clear();
        var parts = new List<ImportPart>();
        foreach (var part in _import.Parts)
        {
            var mode = known.GetValueOrDefault(part.Id)?.Mode ?? _import.DefaultMode(part.Id);
            var row = new ImportPart(part, mode, (id, m) => PresetMergeSelection.Items(_current, _import.Preset, id, m, _import.Given));
            if (row.All.Count > 0)
            {
                parts.Add(row);
            }
        }

        foreach (var part in PresetNames.InPageOrder(parts, p => p.All[0].Item.Path))
        {
            Parts.Add(part);
        }

        Filter();
    }

    partial void OnSearchTextChanged(string value) => Filter();

    private void Filter()
    {
        var id = SelectedPart?.Id;
        foreach (var part in Parts)
        {
            part.Find(SearchText);
        }

        ShownParts = Parts.Where(p => p.Rows.Count > 0 || string.IsNullOrWhiteSpace(SearchText)).ToList();
        OnPropertyChanged(nameof(ShownParts));
        OnPropertyChanged(nameof(IsNotFound));
        SelectedPart = ShownParts.FirstOrDefault(p => p.Id == id) ?? ShownParts.FirstOrDefault();
    }

    /// <summary>Clés Wi-Fi, seulement à la demande de l'utilisateur.</summary>
    [RelayCommand]
    private async Task ReadWifiKeysAsync()
    {
        if (_readWifiKeys is null)
        {
            return;
        }

        _import = await _readWifiKeys().ConfigureAwait(true);
        Load();
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    private void SaveNotImported()
    {
        if (_dialogs.SaveFile("Enregistrer la liste", "Fichiers texte (*.txt)|*.txt", "Non repris.txt") is not { } path)
        {
            return;
        }

        try
        {
            File.WriteAllLines(path, NotImported.Select(i => i.ToString()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError("Enregistrer la liste", ex.Message);
        }
    }

    [RelayCommand]
    private void Import()
    {
        var modes = Parts.ToDictionary(p => p.Id, p => p.Mode, StringComparer.Ordinal);
        Result = PresetMergeSelection.Merge(_current, _import.Preset, id => modes.GetValueOrDefault(id), Parts.SelectMany(p => p.All).Where(r => r.IsChecked).Select(r => r.Item), _import.Given);
        Accept();
    }
}
