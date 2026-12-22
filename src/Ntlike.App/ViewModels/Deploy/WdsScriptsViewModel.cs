using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Deployment;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Scripts WDS hors construction : génération, export, exécution.</summary>
public sealed partial class WdsScriptsViewModel : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly WdsNetworkKitPlans _plans;
    private readonly PageOperation _operation;
    private readonly IHostEnvironment _host;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IClipboardService _clipboard;
    private readonly ActivityLog _log;
    private string? _imageFile;
    private int _imageIndex = 1;

    /// <summary>Bilan de la dernière opération.</summary>
    [ObservableProperty]
    private string? _result;

    public WdsScriptsViewModel(
        ProjectSession session,
        WdsNetworkKitPlans plans,
        PageOperation operation,
        IHostEnvironment host,
        IDialogService dialogs,
        IShellService shell,
        IClipboardService clipboard,
        ActivityLog log)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _operation = operation ?? throw new ArgumentNullException(nameof(operation));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        Preview = new WdsFilesViewModel(plans, WdsKitPart.WdsScripts, clipboard);
        ImageFile = new TextFieldViewModel("Image à importer", () => _imageFile, TextFieldViewModel.Free(v => _imageFile = v), NotifyCommands) 
        {
            Placeholder = plans.DescribeImage().Path,
            ActionText = "Parcourir…",
            ActionCommand = BrowseImageCommand,
        };
        ImageIndex = new TextFieldViewModel("Index", () => _imageIndex.ToString(System.Globalization.CultureInfo.InvariantCulture), TextFieldViewModel.Number(v => _imageIndex = v, 1), static () => { });
        operation.IdleChanged += (_, _) => NotifyCommands();
        Preview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WdsFilesViewModel.Selected))
            {
                NotifyCommands();
            }
        };
    }

    /// <summary>Les commandes ont modifié le serveur.</summary>
    public event EventHandler? Imported;

    public WdsFilesViewModel Preview { get; }

    /// <summary>Image <c>.wim</c> à importer à la place de l'image produite ; propre à cette page, absente du preset.</summary>
    public TextFieldViewModel ImageFile { get; }

    /// <summary>Index de l'édition dans <see cref="ImageFile"/>.</summary>
    public TextFieldViewModel ImageIndex { get; }

    public bool HasImageFile => _imageFile is not null;

    /// <summary>Dossier des scripts.</summary>
    public string Folder => _plans.WdsDirectory;

    public void RefreshContext()
    {
        ImageFile.Placeholder = _plans.DescribeImage().Path;
        OnPropertyChanged(nameof(Folder));
    }

    private bool IsIdle() => _operation.IsIdle;

    private bool CanRunSelected() => _operation.IsIdle && IsScript(Preview.Selected);

    private bool CanCopyCommand() => IsScript(Preview.Selected);

    private static bool IsScript(WdsFileRow? file) => file?.Name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) == true;

    [RelayCommand]
    private void BrowseImage()
    {
        if (_dialogs.OpenFile("Image à importer", "Image WIM (*.wim)|*.wim") is { Length: > 0 } file)
        {
            ImageFile.Text = file;
        }
    }

    /// <summary>Écrit les scripts dans l'espace de travail.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task GenerateAsync() => RunAsync("Génération des scripts…", "Scripts WDS", new WdsKitRequest(WdsKitPart.WdsScripts), $"Scripts écrits dans {Folder}.");

    /// <summary>Écrit les scripts dans un dossier choisi.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task ExportAsync()
    {
        if (_dialogs.OpenFolder("Exporter les scripts WDS") is not { Length: > 0 } folder)
        {
            return;
        }

        Result = null;
        var count = 0;
        if (await _operation.RunAsync("Export des scripts…", "Scripts WDS", async (_, token) =>
        {
            if (await _plans.PrepareAsync(new WdsKitRequest(WdsKitPart.WdsScripts), token) is { } plan)
            {
                count = await Task.Run(() => _plans.Export(plan, folder), token);
            }
        }) && count > 0)
        {
            Result = $"{count} fichiers écrits dans {folder}.";
        }
    }

    /// <summary>Génère les scripts puis les lance tous.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task ImportAsync() => ImportAsync(null);

    /// <summary>Génère les scripts puis lance celui qui est sélectionné.</summary>
    [RelayCommand(CanExecute = nameof(CanRunSelected))]
    private Task RunSelectedAsync() => ImportAsync(Preview.Selected!.FileName);

    /// <summary>
    /// Commande à lancer soi-même. La dérogation « mains libres » demandée par le preset n'est donnée qu'ici : NTLike ne la lance
    /// jamais.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCopyCommand))]
    private void CopyCommand()
    {
        var name = Preview.Selected!.FileName;
        var arguments = name == DeploymentLayout.WdsClientUnattendScriptFileName
            ? _session.Preset.Deployment.Wds.AllowHandsFreeOverride ? " -Force" : string.Empty
            : " -Replace";
        if (name == DeploymentLayout.WdsInstallImageScriptFileName && _imageFile is not null)
        {
            arguments += $" -ImagePath {CommandLine.QuoteAlways(_imageFile)} -SourceIndex {_imageIndex}";
        }

        _clipboard.SetText($"powershell.exe -NoProfile -ExecutionPolicy Bypass -File {CommandLine.QuoteAlways(WinPath.Combine(Folder, name))}{arguments}");
        Result = "Commande copiée.";
    }

    [RelayCommand]
    private void OpenFolder() => WdsFolders.Open(_shell, _dialogs, Folder);

    private async Task ImportAsync(string? script)
    {
        var server = _session.Preset.Deployment.Wds.Server;
        if (!_dialogs.Confirm("Import dans WDS", $"Importer dans WDS sur {(string.IsNullOrWhiteSpace(server) ? "cet ordinateur" : server.Trim())} ? Une image de même nom y est remplacée."))
        {
            return;
        }

        var request = new WdsKitRequest(WdsKitPart.WdsImport) { ImageFile = _imageFile, ImageIndex = _imageIndex, OnlyScript = script };
        if (await RunAsync("Import dans WDS…", "Import dans WDS", request, "Import terminé."))
        {
            Imported?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task<bool> RunAsync(string message, string title, WdsKitRequest request, string success)
    {
        Result = null;
        IReadOnlyList<string> notes = [];
        var done = false;
        var completed = await _operation.RunAsync(message, title, async (progress, token) =>
        {
            if (!_host.IsWindows)
            {
                throw new SourceOperationException("Windows est nécessaire.", "Sur un autre système, exportez les scripts.");
            }

            if (await _plans.PrepareAsync(request, token) is not { } plan)
            {
                return;
            }

            notes = plan.Notes;
            await _plans.ExecuteAsync(plan, progress, line => _log.Info(line), token);
            done = true;
        });
        if (completed && done)
        {
            Result = string.Join(' ', [success, .. notes]);
            _log.Success($"{title} : {Result}");
        }

        return completed && done;
    }

    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(HasImageFile));
        GenerateCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
        RunSelectedCommand.NotifyCanExecuteChanged();
        CopyCommandCommand.NotifyCanExecuteChanged();
    }
}
