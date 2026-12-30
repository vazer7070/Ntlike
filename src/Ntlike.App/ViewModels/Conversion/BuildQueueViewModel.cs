using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Conversion;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Source;
using Ntlike.Core.Conversion;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Conversion;

/// <summary>Construction de la liste, à l'écran.</summary>
public sealed record BuildQueueRow(BuildQueueItem Item)
{
    public string Id => Item.Id;

    public string Name => Item.Name;

    /// <summary>« Win11.iso — Windows 11 Pro ».</summary>
    public string SourceText
    {
        get
        {
            var name = WinPath.GetFileName(WinPath.TrimTrailingSeparator(Item.Source)) is { Length: > 0 } file ? file : Item.Source;
            return Item.EditionsText.Length == 0 ? name : $"{name} — {Item.EditionsText}";
        }
    }

    public BuildQueueState State => Item.State;

    public string StateText => Item.State switch
    {
        BuildQueueState.Waiting => "En attente",
        BuildQueueState.Running => "En cours",
        BuildQueueState.Succeeded => "Réussie",
        BuildQueueState.CompletedWithErrors => "Terminée avec des erreurs",
        BuildQueueState.Failed => "Échec",
        _ => "Annulée",
    };

    /// <summary>État, durée et raison d'un échec.</summary>
    public string ResultText => StateText + (Item.Seconds > 0 ? ", " + FinishText.Duration(TimeSpan.FromSeconds(Item.Seconds)) : string.Empty) + (Item.Error is { Length: > 0 } error ? " : " + error : string.Empty);

    public string? Log => Item.Log;

    public string? Report => Item.Report;

    /// <summary>Elle a été faite, ou essayée : son dossier existe et elle peut être refaite.</summary>
    public bool IsDone => Item.State is not (BuildQueueState.Waiting or BuildQueueState.Running);

    public override string ToString() => $"{Name}, {StateText}";
}

/// <summary>Liste des constructions, sur la page « Appliquer ».</summary>
public sealed partial class BuildQueueViewModel : ObservableObject
{
    private const string DialogTitle = "Liste des constructions";

    private readonly ProjectSession _session;
    private readonly BuildQueue _queue;
    private readonly BuildQueueService _service;
    private readonly BuildService _build;
    private readonly PlanRunService _runs;
    private readonly PresetDocumentService _documents;
    private readonly IPresetFileStore _presets;
    private readonly IHostEnvironment _host;
    private readonly IFileSystem _files;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly LinuxImageRead _readLinux;

    public BuildQueueViewModel(
        ProjectSession session,
        BuildQueue queue,
        BuildQueueService service,
        BuildService build,
        PlanRunService runs,
        PresetDocumentService documents,
        IPresetFileStore presets,
        IHostEnvironment host,
        IFileSystem files,
        IDialogService dialogs,
        IShellService shell,
        LinuxImageRead? readLinux = null)
    {
        _session = session;
        _queue = queue;
        _service = service;
        _build = build;
        _runs = runs;
        _documents = documents;
        _presets = presets;
        _host = host;
        _files = files;
        _dialogs = dialogs;
        _shell = shell;
        _readLinux = readLinux ?? ((_, _, _) => null);
        service.Changed += (_, _) => Reload();
        service.PropertyChanged += (_, _) => NotifyState();
        runs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlanRunService.IsRunning))
            {
                NotifyState();
            }
        };
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProjectSession.SourcePath))
            {
                AddCommand.NotifyCanExecuteChanged();
            }
        };
    }

    public ObservableCollection<BuildQueueRow> Rows { get; } = [];

    public bool IsEmpty => Rows.Count == 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveUpCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveDownCommand))]
    [NotifyCanExecuteChangedFor(nameof(RetryCommand))]
    private BuildQueueRow? _selected;

    /// <summary>S'arrête au premier échec.</summary>
    [ObservableProperty]
    private bool _stopOnError;

    /// <summary>Liste illisible.</summary>
    [ObservableProperty]
    private string? _error;

    public bool IsRunning => _service.IsRunning;

    private bool CanAdd => !string.IsNullOrWhiteSpace(_session.SourcePath);

    private bool CanRun => !_service.IsRunning && !_runs.IsRunning && Rows.Any(r => r.State == BuildQueueState.Waiting);

    private bool CanChange => Selected is { State: not BuildQueueState.Running };

    private bool CanMoveUp => CanChange && Rows.IndexOf(Selected!) > 0;

    private bool CanMoveDown => CanChange && Rows.IndexOf(Selected!) < Rows.Count - 1;

    private bool CanRetry => Selected is { IsDone: true };

    /// <summary>Relit la liste : la ligne de commande a pu la changer.</summary>
    public void Reload()
    {
        var selected = Selected?.Id;
        IReadOnlyList<BuildQueueItem> items = [];
        try
        {
            items = _service.IsRunning ? _queue.Load() : _queue.LoadCurrent();
            Error = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Error = ex.Message;
        }

        Rows.Clear();
        foreach (var item in items)
        {
            Rows.Add(new BuildQueueRow(item));
        }

        Selected = Rows.FirstOrDefault(r => r.Id == selected) ?? Rows.FirstOrDefault(r => r.State == BuildQueueState.Running);
        OnPropertyChanged(nameof(IsEmpty));
        NotifyState();
    }

    /// <summary>Ajoute le preset ouvert, son image et ses éditions.</summary>
    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add() => Try(() =>
    {
        if (_session.PresetPath is null || _session.IsDirty)
        {
            // Le fichier est relu au lancement : c'est lui qui doit porter les changements.
            if ((_session.PresetPath is not null && !_dialogs.Confirm(DialogTitle, $"Enregistrer « {_session.Preset.Name} » ?\nLa liste emploie le fichier du preset.")) || !_documents.Save())
            {
                return;
            }
        }

        var request = _build.CreateRequest();
        var item = new BuildQueueItem
        {
            Preset = _session.PresetPath!,
            Name = _session.Preset.Name is { Length: > 0 } name ? name : WinPath.GetFileNameWithoutExtension(_session.PresetPath!),
            Source = request.SourcePath,
        };
        item.Editions.AddRange(request.Indexes.Select(i => request.KnownImages.FirstOrDefault(k => k.Index == i) is { } known ? new BuildQueueEdition(i, known.Name, known.EditionId) : new BuildQueueEdition(i)));
        var added = _queue.Add(item, request.WorkspaceRoot);
        Reload();
        Selected = Rows.FirstOrDefault(r => r.Id == added.Id);
    });

    [RelayCommand(CanExecute = nameof(CanChange))]
    private void Remove() => Change(id => _queue.Remove([id]));

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => Change(id => _queue.Move(id, -1));

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => Change(id => _queue.Move(id, 1));

    /// <summary>Remet la construction en attente.</summary>
    [RelayCommand(CanExecute = nameof(CanRetry))]
    private void Retry() => Change(id => _queue.Reset([id]));

    /// <summary>« Continuer malgré les erreurs du plan » et « après une étape en échec » de la construction choisie.</summary>
    [RelayCommand]
    private void ToggleErrors(BuildQueueRow? row)
    {
        if (row is not null)
        {
            Change(row.Id, id => _queue.Update(id, i => (i.AllowErrors, i.ContinueOnError) = (!row.Item.AllowErrors, !row.Item.AllowErrors)));
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync()
    {
        var waiting = Rows.Where(r => r.State == BuildQueueState.Waiting).Select(r => r.Item).ToList();
        if (waiting.Any(i => Load(i.Preset) is not { System: PresetSystem.Linux }) && HostRequirements.ExplainMissing(_host) is { } missing)
        {
            _dialogs.ShowWarning(DialogTitle, missing);
            return;
        }

        if (_session.Mounted is { } mounted)
        {
            _dialogs.ShowWarning(DialogTitle, $"Démontez d'abord « {mounted.DisplayName} ».");
            return;
        }

        if (await Task.Run(() => Lost(waiting)) is { Count: > 0 } lost && !_dialogs.Confirm(DialogTitle, "Remplacer ces fichiers ?\n" + string.Join("\n", lost), isDanger: true))
        {
            return;
        }

        try
        {
            if (!await _service.RunAsync(StopOnError))
            {
                _dialogs.ShowWarning(DialogTitle, "La liste est déjà en cours dans un autre programme.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _dialogs.ShowError(DialogTitle, ex.Message);
        }
    }

    [RelayCommand]
    private void Stop() => _service.Stop();

    [RelayCommand]
    private void OpenFile(string? path)
    {
        if (!string.IsNullOrEmpty(path))
        {
            Shell(() => _shell.OpenFile(path));
        }
    }

    [RelayCommand]
    private void OpenFolder(BuildQueueRow? row)
    {
        if (row is not null)
        {
            Shell(() => _shell.OpenFolder(row.Item.Workspace));
        }
    }

    /// <summary>Fichiers déjà là, hors des espaces de travail de la liste, et fichiers écrits par deux constructions.</summary>
    private List<string> Lost(IReadOnlyList<BuildQueueItem> waiting)
    {
        // Une image Linux n'est lue qu'une fois, même construite plusieurs fois.
        var images = new Dictionary<string, LinuxImageInfo?>(StringComparer.OrdinalIgnoreCase);
        var existing = waiting.SelectMany(i => Load(i.Preset) is { } preset
            ? i.OutputsOf(preset, preset.System == PresetSystem.Linux ? ReadLinux(i.Source) : null).Where(o => !WinPath.IsUnder(o, i.Workspace) && _files.FileExists(o))
            : []);
        var shared = BuildQueue.FindShared(waiting, Load, ReadLinux).Select(s => $"{s.Path} (écrit {s.Ids.Count} fois)");
        return [.. existing.Distinct(StringComparer.OrdinalIgnoreCase), .. shared];

        LinuxImageInfo? ReadLinux(string source)
        {
            if (!images.TryGetValue(source, out var image))
            {
                try
                {
                    image = _readLinux(source, null, CancellationToken.None);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException)
                {
                    // Sa construction dira pourquoi.
                }

                images[source] = image;
            }

            return image;
        }
    }

    private Preset? Load(string path)
    {
        try
        {
            return _presets.Load(path).Preset;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PresetFormatException)
        {
            return null;
        }
    }

    private void Change(Action<string> change)
    {
        if (Selected is { } row)
        {
            Change(row.Id, change);
        }
    }

    private void Change(string id, Action<string> change) => Try(() =>
    {
        change(id);
        Reload();
    });

    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _dialogs.ShowError(DialogTitle, ex.Message);
        }
    }

    private void Shell(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException ex)
        {
            _dialogs.ShowError("Explorateur", ex.Message);
        }
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(IsRunning));
        RunCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
    }
}
