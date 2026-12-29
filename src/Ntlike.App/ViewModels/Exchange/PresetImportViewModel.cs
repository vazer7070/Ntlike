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

    public string Name => ExchangeWindowViewModel.NameOf(Item.Part, Item.Path, Item.Item);

    public string ToolTip => ExchangeWindowViewModel.ToolTipOf(Item.Path);

    public string Current => ExchangeWindowViewModel.OneLine(Item.Current);

    public string Other => Item.IsRemoval && string.IsNullOrEmpty(Item.Other) ? "retiré" : ExchangeWindowViewModel.OneLine(Item.Other);

    /// <summary>Le preset a déjà choisi une autre valeur.</summary>
    public bool IsConflict => Item.IsConflict;

    partial void OnIsCheckedChanged(bool value) => _changed();
}

/// <summary>Partie du preset à importer.</summary>
public sealed partial class ImportPart : ObservableObject
{
    private readonly PresetPart _part;
    private readonly Func<string, PresetMergeMode, IReadOnlyList<PresetMergeItem>> _read;
    private bool _updating;

    [ObservableProperty]
    private PresetMergeMode _mode;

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

    public string Id => _part.Id;

    public string Title => _part.Title;

    public string CountText => $"{Rows.Count(r => r.IsChecked)}/{Rows.Count}";

    public bool HasConflicts => Rows.Any(r => r.IsConflict);

    /// <summary>Tout, rien, ou une partie (null).</summary>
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
    private void Load() => Rows = _read(Id, Mode).Select(i => new ImportRow(i, Mode == PresetMergeMode.Replace || !i.IsConflict, Refresh)).ToList();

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
        foreach (var part in _import.Parts)
        {
            var mode = known.GetValueOrDefault(part.Id)?.Mode ?? _import.DefaultMode(part.Id);
            var row = new ImportPart(part, mode, (id, m) => PresetMergeSelection.Items(_current, _import.Preset, id, m, _import.Given));
            if (row.Rows.Count > 0)
            {
                Parts.Add(row);
            }
        }

        SelectedPart = Parts.FirstOrDefault(p => p.Id == SelectedPart?.Id) ?? Parts.FirstOrDefault();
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
        Result = PresetMergeSelection.Merge(_current, _import.Preset, id => modes.GetValueOrDefault(id), Parts.SelectMany(p => p.Rows).Where(r => r.IsChecked).Select(r => r.Item), _import.Given);
        Accept();
    }
}
