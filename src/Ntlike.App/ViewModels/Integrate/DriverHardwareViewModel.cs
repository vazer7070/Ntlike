using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>
/// Onglet « Matériel » : listes de matériel du preset (<c>drivers.hardware</c>), relevé de ce PC ou d'un autre, et pilote que chaque périphérique recevra
/// dans Windows et dans les images de démarrage.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.DriverHardwareView</c>.</remarks>
public sealed partial class DriverHardwareViewModel : ObservableObject
{
    private const string ListFilter = "Listes de matériel (*.json;*.xml;*.csv;*.txt;*.nfo)|*.json;*.xml;*.csv;*.txt;*.nfo|Tous les fichiers (*.*)|*.*";

    private readonly ProjectSession _session;
    private readonly DriverCoverageService _coverage;
    private readonly IHardwareCollector _collector;
    private readonly IDialogService _dialogs;
    private readonly IHostEnvironment _host;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly LatestTask _comparison = new();
    private bool _isActive;
    private bool _isStale = true;

    public DriverHardwareViewModel(
        ProjectSession session, DriverCoverageService coverage, IHardwareCollector collector, DriverCatalogViewModel catalog, IDialogService dialogs, IHostEnvironment host, BusyService busy, ActivityLog log)
    {
        _session = session;
        _coverage = coverage;
        _collector = collector;
        _dialogs = dialogs;
        _host = host;
        _busy = busy;
        _log = log;
        Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        Files = new PathListEditorViewModel(() => _session.Preset.Drivers.Hardware, FilesChanged, dialogs, () => IntegrationPaths.FromSession(session).PresetDirectory)
        {
            Header = "Fichiers et dossiers",
            FileFilter = ListFilter,
            DialogTitle = "Ajouter du matériel",
            EmptyText = "Aucune liste",
        };
    }

    /// <summary>Délai avant la comparaison pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan ComparisonDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin de la comparaison en cours.</summary>
    internal Task Comparison => _comparison.Completion;

    /// <summary>Chercher le pack d'un modèle dans l'onglet « Par modèle ».</summary>
    internal event EventHandler<HardwareModel>? PackWanted;

    /// <summary>Le preset a changé.</summary>
    internal event EventHandler? Edited;

    /// <summary>Fichiers et dossiers de matériel du preset.</summary>
    public PathListEditorViewModel Files { get; }

    /// <summary>Recherche dans le catalogue Microsoft.</summary>
    public DriverCatalogViewModel Catalog { get; }

    /// <summary>L'onglet est affiché.</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Un ordinateur par modèle.</summary>
    public ObservableCollection<DriverModelRow> Models { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchPackCommand))]
    private DriverModelRow? _selectedModel;

    /// <summary>Périphériques du modèle choisi.</summary>
    public RowCollection<DriverDeviceRow> Devices { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCatalogCommand))]
    private DriverDeviceRow? _selectedDevice;

    public IReadOnlyList<Choice<DeviceFilter>> Filters { get; } =
    [
        new(DeviceFilter.Open, "À traiter"),
        new(DeviceFilter.All, "Tous"),
        new(DeviceFilter.Hidden, "Débranchés"),
    ];

    [ObservableProperty]
    private DeviceFilter _filter = DeviceFilter.Open;

    [ObservableProperty]
    private bool _isLoading;

    /// <summary>Remarques sur les listes de matériel et les packs.</summary>
    public IssueListViewModel Issues { get; } = new();

    /// <summary>Texte à la place des périphériques.</summary>
    public string? EmptyText => SelectedModel is not { } model || Devices.Count > 0 ? null
        : Filter == DeviceFilter.Open && model.IsComplete ? "Tout ce modèle est couvert"
        : "Aucun périphérique";

    /// <summary>« Matériel (3) ».</summary>
    public string FilesHeader => Files.Count == 0 ? "Listes de matériel" : $"Listes de matériel ({Files.Count})";

    /// <summary>La liste des fichiers est dépliée tant qu'elle est vide.</summary>
    [ObservableProperty]
    private bool _showsFiles = true;

    /// <summary>La page est affichée.</summary>
    internal void Activate()
    {
        _isActive = true;
        CompareIfShown(TimeSpan.Zero);
    }

    internal void Deactivate()
    {
        _isActive = false;
        if (IsLoading)
        {
            _comparison.Cancel();
            _isStale = true;
            IsLoading = false;
        }
    }

    /// <summary>Relit le preset.</summary>
    internal void Reload()
    {
        if (!Files.Items.SequenceEqual(_session.Preset.Drivers.Hardware))
        {
            Files.Reload();
        }

        ShowsFiles = Files.Count == 0;
        OnPropertyChanged(nameof(FilesHeader));
        Invalidate();
    }

    /// <summary>Un autre preset est ouvert : rien de l'ancien ne reste.</summary>
    internal void Reset()
    {
        Catalog.Close();
        Reload();
    }

    /// <summary>Les sources, les réglages ou l'image ont changé.</summary>
    internal void Invalidate()
    {
        _isStale = true;
        CompareIfShown(ComparisonDelay);
    }

    partial void OnIsSelectedChanged(bool value) => CompareIfShown(TimeSpan.Zero);

    partial void OnSelectedModelChanged(DriverModelRow? value) => ShowDevices();

    partial void OnFilterChanged(DeviceFilter value) => ShowDevices();

    private void CompareIfShown(TimeSpan delay)
    {
        if (_isActive && IsSelected && _isStale)
        {
            Compare(delay);
        }
    }

    /// <summary>Relit les fichiers et compare de nouveau.</summary>
    [RelayCommand]
    private Task RefreshAsync() => Compare(TimeSpan.Zero);

    private Task Compare(TimeSpan delay) => _comparison.Start(async token =>
    {
        _isStale = false;
        IsLoading = true;
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, token);
            }

            var basis = await _coverage.ReadAsync(token);
            var coverage = await Task.Run(() => PresetCoverage.Of(basis.Request, _coverage.Inputs, token), token);
            token.ThrowIfCancellationRequested();
            Show([.. coverage.Models.Select(m => new DriverModelRow(m, basis.Preset))]);
            Issues.Set(IssuesOf(basis, coverage));
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            token.ThrowIfCancellationRequested();
            Issues.Set([new IssueLine(IssueSeverity.Error, $"Comparaison impossible : {ex.Message}")]);
            _log.Warning($"Couverture des pilotes : {ex.Message}");
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    });

    private static IEnumerable<IssueLine> IssuesOf(CoverageBasis basis, PresetCoverage coverage)
    {
        foreach (var problem in basis.Hardware.Problems)
        {
            yield return new IssueLine(IssueSeverity.Error, $"{problem.Path} : {problem.Text}");
        }

        foreach (var note in basis.Hardware.Notes)
        {
            yield return new IssueLine(IssueSeverity.Info, $"{WinPath.GetFileName(note.Path)} : {note.Text}") { Detail = note.Path };
        }

        foreach (var note in basis.Notes)
        {
            yield return new IssueLine(IssueSeverity.Warning, note);
        }

        if (coverage.Models.SelectMany(m => m.Images).Where(i => i.Unknown.Count > 0).Select(i => i.Image).Distinct().Where(i => !basis.Request.Databases.ContainsKey(i)).ToList() is { Count: > 0 } unknown)
        {
            yield return new IssueLine(IssueSeverity.Info, "À vérifier : montez " + string.Join(", ", unknown.Order().Select(i => i == ImageTargets.Install ? "l'image" : PresetCoverage.NameOf(i))) + " pour lire ses pilotes.");
        }
    }

    private void Show(IReadOnlyList<DriverModelRow> models)
    {
        var selected = SelectedModel?.Name;
        Models.Clear();
        foreach (var model in models)
        {
            Models.Add(model);
        }

        SelectedModel = Models.FirstOrDefault(m => m.Name == selected) ?? Models.FirstOrDefault(m => !m.IsComplete) ?? Models.FirstOrDefault();
    }

    private void ShowDevices()
    {
        var selected = SelectedDevice?.Id;
        var rows = (SelectedModel?.Coverage.Images ?? [])
            .SelectMany(i => i.Devices.Where(Shows).Select(d => (i.Image, Coverage: d)))
            .GroupBy(d => (d.Coverage.Device.MainId, d.Coverage.State, d.Coverage.Best?.InfName))
            .Select(g => new DriverDeviceRow([.. g]))
            .OrderByDescending(r => r.Severity).ThenBy(r => r.Class, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        Devices.Replace(rows);
        SelectedDevice = Devices.FirstOrDefault(d => d.Id == selected) ?? Devices.FirstOrDefault();
        OnPropertyChanged(nameof(EmptyText));
    }

    private bool Shows(DeviceCoverage device) => Filter switch
    {
        DeviceFilter.All => device.Device.IsPresent,
        DeviceFilter.Hidden => !device.Device.IsPresent,
        _ => device.Device.IsPresent && device.NeedsAttention,
    };

    // ----- Listes de matériel -----

    private void FilesChanged()
    {
        OnPropertyChanged(nameof(FilesHeader));
        Edited?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    /// <summary>Ajoute des fichiers à la liste du preset.</summary>
    [RelayCommand]
    private void AddFiles() => Files.BrowseFilesCommand.Execute(null);

    /// <summary>Relève le matériel de ce PC dans un fichier, ajouté au preset.</summary>
    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ReadThisComputerAsync(CancellationToken cancellationToken)
    {
        const string title = "Relever le matériel de ce PC";
        if (!_host.IsWindows)
        {
            _dialogs.ShowWarning(title, "Disponible sous Windows seulement.");
            return;
        }

        using var operation = _busy.Begin("Relevé du matériel…");
        try
        {
            var computer = await Task.Run(() => _collector.ReadAsync(cancellationToken), cancellationToken);
            var name = SafeFileName.From(computer.Name ?? computer.ModelName, "materiel") + HardwareList.Extension;
            if (_dialogs.SaveFile(title, "Liste de matériel (*.materiel.json)|*.materiel.json", name, IntegrationPaths.FromSession(_session).PresetDirectory) is not { Length: > 0 } path)
            {
                return;
            }

            await File.WriteAllTextAsync(path, new HardwareList { Computers = [computer] }.ToJson(), cancellationToken);
            _log.Success($"Matériel relevé : {path}");
            Files.AddRange([path]);
            Invalidate();
        }
        catch (OperationCanceledException)
        {
            _log.Warning("Relevé du matériel annulé.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _log.Error($"Relevé du matériel impossible : {ex.Message}");
            _dialogs.ShowError(title, ex.Message);
        }
    }

    /// <summary>Enregistre le script qui relève le matériel d'un autre PC, sans rien installer.</summary>
    [RelayCommand]
    private async Task SaveScriptAsync()
    {
        const string title = "Script de relevé";
        if (_dialogs.SaveFile(title, "Script PowerShell (*.ps1)|*.ps1", HardwareScripts.ExportFileName) is not { Length: > 0 } path)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, HardwareScripts.Export(), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            _log.Success($"Script enregistré : {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError(title, ex.Message);
        }
    }

    // ----- Recherche -----

    private bool HasDevice => SelectedDevice is { Coverage.Device: { HardwareIds.Count: > 0 } or { CompatibleIds.Count: > 0 } };

    /// <summary>Cherche le pilote du périphérique choisi dans le catalogue Microsoft.</summary>
    [RelayCommand(CanExecute = nameof(HasDevice))]
    private void SearchCatalog()
    {
        if (SelectedDevice is { } device)
        {
            _ = Catalog.SearchAsync(device.Coverage.Device, device.OpenImages);
        }
    }

    private bool HasModel => SelectedModel is not null;

    /// <summary>Montre les packs du constructeur pour ce modèle.</summary>
    [RelayCommand(CanExecute = nameof(HasModel))]
    private void SearchPack()
    {
        if (SelectedModel is { } model)
        {
            PackWanted?.Invoke(this, model.Coverage.Model);
        }
    }
}
