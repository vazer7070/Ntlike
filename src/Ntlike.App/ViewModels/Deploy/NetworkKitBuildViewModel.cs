using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.PostSetup;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Kit réseau hors construction : WinPE, ISO, partage et publication, ou les seuls fichiers.</summary>
public sealed partial class NetworkKitBuildViewModel : ObservableObject
{
    private readonly WdsNetworkKitPlans _plans;
    private readonly PageOperation _operation;
    private readonly IHostEnvironment _host;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly ActivityLog _log;
    private string? _imageFile;

    /// <summary>Bilan de la dernière opération.</summary>
    [ObservableProperty]
    private string? _result;

    public NetworkKitBuildViewModel(
        WdsNetworkKitPlans plans,
        PageOperation operation,
        IHostEnvironment host,
        IDialogService dialogs,
        IShellService shell,
        IClipboardService clipboard,
        ActivityLog log)
    {
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _operation = operation ?? throw new ArgumentNullException(nameof(operation));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        Preview = new WdsFilesViewModel(plans, WdsKitPart.KitFiles, clipboard);
        ImageFile = new TextFieldViewModel("Image à copier", () => _imageFile, TextFieldViewModel.Free(v => _imageFile = v), static () => { }) 
        {
            Placeholder = plans.DescribeImage().Path,
            ActionText = "Parcourir…",
            ActionCommand = BrowseImageCommand,
        };
        operation.IdleChanged += (_, _) =>
        {
            BuildCommand.NotifyCanExecuteChanged();
            ExportCommand.NotifyCanExecuteChanged();
        };
    }

    /// <summary>Le dossier du kit a changé.</summary>
    public event EventHandler? Built;

    public WdsFilesViewModel Preview { get; }

    /// <summary>Image à placer dans le partage au lieu de l'image produite ; propre à cette page, absente du preset.</summary>
    public TextFieldViewModel ImageFile { get; }

    public string Folder => _plans.KitDirectory;

    public void RefreshContext()
    {
        ImageFile.Placeholder = _plans.DescribeImage().Path;
        OnPropertyChanged(nameof(Folder));
    }

    private bool IsIdle() => _operation.IsIdle;

    [RelayCommand]
    private void BrowseImage()
    {
        if (_dialogs.OpenFile("Image à copier", "Images Windows (*.wim;*.esd)|*.wim;*.esd") is { Length: > 0 } file)
        {
            ImageFile.Text = file;
        }
    }

    /// <summary>Construit le kit complet, sans construire l'image Windows.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task BuildAsync()
    {
        Result = null;
        IReadOnlyList<string> notes = [];
        var done = false;
        if (await _operation.RunAsync("Construction du kit…", "Kit réseau", async (progress, token) =>
        {
            HostRequirements.Demand(_host, "Construction du kit");
            if (await _plans.PrepareAsync(new WdsKitRequest(WdsKitPart.Kit) { ImageFile = _imageFile }, token) is not { } plan)
            {
                return;
            }

            notes = plan.Notes;
            await _plans.ExecuteAsync(plan, progress, line => _log.Info(line), token);
            done = true;
        }) && done)
        {
            Result = string.Join(' ', [$"Kit construit dans {Folder}.", .. notes]);
            _log.Success($"Kit réseau : {Result}");
            Built?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Écrit les fichiers du partage dans un dossier choisi, sans WinPE ni image Windows.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task ExportAsync()
    {
        if (_dialogs.OpenFolder("Exporter les fichiers du kit") is not { Length: > 0 } folder)
        {
            return;
        }

        Result = null;
        var count = 0;
        if (await _operation.RunAsync("Export du kit…", "Kit réseau", async (_, token) =>
        {
            if (await _plans.PrepareAsync(new WdsKitRequest(WdsKitPart.KitFiles), token) is { } plan)
            {
                count = await Task.Run(() => _plans.Export(plan, folder), token);
            }
        }) && count > 0)
        {
            Result = $"{count} fichiers écrits dans {folder}.";
        }
    }

    [RelayCommand]
    private void OpenFolder() => WdsFolders.Open(_shell, _dialogs, Folder);
}
