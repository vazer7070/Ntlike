using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Exchange;
using Ntlike.App.Services.Source;
using Ntlike.App.Services.Unattend;
using Ntlike.Core.Execution;
using Ntlike.Core.Import;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Exchange;

/// <summary>Menu « Importer » et « Plus » du preset : import, comparaison, versions et copie anonyme.</summary>
public sealed partial class PresetExchangeViewModel : ObservableObject
{
    public const string ImportFilter =
        "Réglages (*.xml;*.json;*.ini;*.reg;*.config)|*.xml;*.json;*.ini;*.reg;*.config|Tous les fichiers (*.*)|*.*";

    private readonly ProjectSession _session;
    private readonly PresetDocumentService _presets;
    private readonly IExchangeWindows _windows;
    private readonly IDialogService _dialogs;
    private readonly BusyService _busy;
    private readonly PresetHistory _history;
    private readonly SecretStore _secrets;
    private readonly ComputerRegistryRead _registry;
    private readonly IImageInventory _inventory;
    private readonly IProcessRunner _runner;
    private readonly IHostEnvironment _host;
    private readonly ActivityLog _log;

    public PresetExchangeViewModel(
        ProjectSession session, PresetDocumentService presets, IExchangeWindows windows, IDialogService dialogs, BusyService busy, PresetHistory history, SecretStore secrets,
        ComputerRegistryRead registry, IImageInventory inventory, IProcessRunner runner, IHostEnvironment host, ActivityLog log)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _presets = presets ?? throw new ArgumentNullException(nameof(presets));
        _windows = windows ?? throw new ArgumentNullException(nameof(windows));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _busy = busy ?? throw new ArgumentNullException(nameof(busy));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProjectSession.PresetPath))
            {
                ShowHistoryCommand.NotifyCanExecuteChanged();
            }
            else if (e.PropertyName == nameof(ProjectSession.Mounted))
            {
                ImportImageCommand.NotifyCanExecuteChanged();
            }
        };
    }

    /// <summary>Un mot de passe importé est chiffré quand l'ordinateur le permet.</summary>
    private SecretValue Protect(string text) => _secrets.Protect(text) ?? SecretValue.FromPlain(text);

    [RelayCommand]
    private async Task ImportFileAsync()
    {
        if (_dialogs.OpenFile("Importer", ImportFilter, _session.Settings.LastPresetDirectory) is { } path)
        {
            await ImportAsync(path).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task ImportUpdateFolderAsync()
    {
        if (_dialogs.OpenFolder("Dossier de mises à jour") is { } path)
        {
            await ImportAsync(path).ConfigureAwait(true);
        }
    }

    /// <summary>Importe un fichier ou un dossier de mises à jour, reconnu à son contenu.</summary>
    public async Task ImportAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var folder = _session.PresetPath is { Length: > 0 } current ? Path.GetDirectoryName(current) : null;
        await ShowAsync(() => Task.Run(() => PresetImporter.Read(path, new PresetImportOptions { Secret = Protect }).Into(folder))).ConfigureAwait(true);
    }

    private bool CanImportComputer() => _host.IsWindows;

    [RelayCommand(CanExecute = nameof(CanImportComputer))]
    private Task ImportComputerAsync() => ShowAsync(() => ReadComputerAsync(withKeys: false), () => ReadComputerAsync(withKeys: true));

    private async Task<PresetImport> ReadComputerAsync(bool withKeys)
    {
        var (profiles, missing) = await WifiProfileReader.ReadAsync(_runner, withKeys, Protect).ConfigureAwait(false);
        return (await Task.Run(() => ComputerReader.ReadAsync(_registry, PresetImportKind.ThisComputer, Environment.MachineName, profiles)).ConfigureAwait(false)).With(missing);
    }

    private bool CanImportImage() => _session.IsMounted;

    [RelayCommand(CanExecute = nameof(CanImportImage))]
    private async Task ImportImageAsync()
    {
        if (_session.Mounted is { } image)
        {
            await ShowAsync(() => ComputerReader.ReadAsync(ComputerReader.FromImage(_inventory, image.MountDirectory), PresetImportKind.MountedImage, image.DisplayName)).ConfigureAwait(true);
        }
    }

    /// <summary>« Modifications » demande à montrer un réglage.</summary>
    public event EventHandler<PresetDifference>? SettingRequested;

    [RelayCommand]
    private void ShowChanges()
    {
        var window = new PresetChangesViewModel(() => _session.Preset, ReadFile(), _presets.ReplaceContent);
        if (_windows.Show(window) && window.Shown is { } setting)
        {
            SettingRequested?.Invoke(this, setting);
        }
    }

    /// <summary>Preset tel qu'il est enregistré, ou null.</summary>
    private Preset? ReadFile()
    {
        try
        {
            return _session.PresetPath is { } path && File.Exists(path) ? PresetSerializer.LoadFile(path).Preset : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PresetFormatException)
        {
            _log.Warning($"Preset enregistré illisible : {ex.Message}");
            return null;
        }
    }

    [RelayCommand]
    private void Compare()
    {
        if (_dialogs.OpenFile("Comparer avec", PresetDocumentService.FileFilter, _session.Settings.LastPresetDirectory) is not { } path)
        {
            return;
        }

        try
        {
            var other = PresetSerializer.LoadFile(path);
            _windows.Show(new PresetComparisonViewModel(_session.Preset, other.Preset, path, other.Issues));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PresetFormatException)
        {
            _dialogs.ShowError("Comparer", ex.Message);
        }
    }

    private bool CanShowHistory() => _session.PresetPath is not null;

    [RelayCommand(CanExecute = nameof(CanShowHistory))]
    private void ShowHistory()
    {
        if (_session.PresetPath is not { } path)
        {
            return;
        }

        try
        {
            var window = new PresetHistoryViewModel(_history.List(path), _session.Preset, path, _dialogs);
            if (_windows.Show(window) && window.Result is { } version && _presets.ConfirmDiscard())
            {
                // Le fichier ne change qu'à l'enregistrement, qui gardera la version actuelle.
                _presets.ReplaceContent(version, $"Version du {window.Selected!.Date}");
                _log.Success($"Version du {window.Selected!.Date} reprise, à enregistrer.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError("Versions", ex.Message);
        }
    }

    [RelayCommand]
    private void CopyAnonymously()
    {
        var window = new AnonymousCopyViewModel(_session.Preset);
        if (!_windows.Show(window)
            || _dialogs.SaveFile("Copie anonyme", PresetDocumentService.FileFilter, "preset-anonyme" + PresetSerializer.FileExtension, _session.Settings.LastPresetDirectory) is not { } path)
        {
            return;
        }

        try
        {
            _history.Keep(path);
            PresetSerializer.SaveFile(path, window.Copy);
            _log.Success($"Copie anonyme : {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError("Copie anonyme", ex.Message);
        }
    }

    private async Task ShowAsync(Func<Task<PresetImport>> read, Func<Task<PresetImport>>? withWifiKeys = null)
    {
        PresetImport import;
        try
        {
            using (_busy.Begin("Lecture…"))
            {
                import = await read().ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is ImportException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _dialogs.ShowError("Importer", ex.Message);
            return;
        }

        var window = new PresetImportViewModel(import, _session.Preset, _dialogs, withWifiKeys);
        if (_windows.Show(window) && window.Result is { Changes.Count: > 0 } result)
        {
            _presets.ReplaceContent(result.Preset, $"Import : {WinPath.GetFileName(import.Source)}");
            _log.Success($"Importé : {import.Source} ({result.Changes.Count} {(result.Changes.Count > 1 ? "changements" : "changement")}).");
        }
    }
}
