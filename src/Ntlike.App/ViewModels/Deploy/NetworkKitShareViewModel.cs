using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Execution;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Ligne du menu du kit, modifiable.</summary>
public sealed partial class NetworkKitMenuRow : ObservableObject
{
    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _file = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IndexNumber))]
    private string _index = "1";

    [ObservableProperty]
    private string _answerFile = string.Empty;

    /// <summary>Index écrit : 1 si la saisie n'est pas un nombre.</summary>
    public int IndexNumber => int.TryParse(Index.Trim(), out var number) && number > 0 ? number : 1;

    internal static NetworkKitMenuRow From(NetworkKitMenuEntry entry) => new()
    {
        Title = entry.Title,
        File = entry.File,
        Index = entry.Index.ToString(System.Globalization.CultureInfo.InvariantCulture),
        AnswerFile = entry.AnswerFile,
    };

    internal NetworkKitMenuEntry ToEntry() => new(Title, File, IndexNumber, AnswerFile);
}

/// <summary>Contenu ajouté au partage : pilotes par modèle et images du menu, dans le dossier du kit ou sur le partage publié.</summary>
public sealed partial class NetworkKitShareViewModel : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly WdsNetworkKitPlans _plans;
    private readonly IFileSystem _files;
    private readonly PageOperation _operation;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly LatestTask _reading = new();
    private bool _isPublished;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddDriversCommand))]
    private string _model = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveDriversCommand))]
    private NetworkKitDriverFolder? _selectedDrivers;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveEntryCommand), nameof(BrowseImageCommand), nameof(BrowseAnswerFileCommand))]
    private NetworkKitMenuRow? _selectedEntry;

    /// <summary>Chemin que la console de WinPE ne lira pas, ou null.</summary>
    [ObservableProperty]
    private string? _menuWarning;

    /// <summary>Le menu affiché diffère du fichier.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveMenuCommand))]
    private bool _isMenuModified;

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    private string? _errorDetail;

    public NetworkKitShareViewModel(
        ProjectSession session,
        WdsNetworkKitPlans plans,
        IFileSystem files,
        PageOperation operation,
        IDialogService dialogs,
        IShellService shell)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _operation = operation ?? throw new ArgumentNullException(nameof(operation));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        operation.IdleChanged += (_, _) =>
        {
            AddDriversCommand.NotifyCanExecuteChanged();
            RemoveDriversCommand.NotifyCanExecuteChanged();
            SaveMenuCommand.NotifyCanExecuteChanged();
        };
        Entries.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasEntries));
            CheckMenu();
        };
        Drivers.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasDrivers));
    }

    public IReadOnlyList<Choice<bool>> Locations { get; } = [new(false, "Dossier du kit"), new(true, "Partage")];

    /// <summary>Travaille sur le partage publié plutôt que sur le dossier du kit.</summary>
    public bool IsPublished
    {
        get => _isPublished;
        set
        {
            if (value == _isPublished)
            {
                return;
            }

            if (!DiscardMenu())
            {
                OnPropertyChanged();
                return;
            }

            _isPublished = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Folder));
            _ = RefreshAsync();
        }
    }

    /// <summary>Racine du partage modifié.</summary>
    public string Folder => _isPublished ? WinPath.TrimTrailingSeparator(_session.Preset.Deployment.Network.SharePath.Trim()) : _plans.KitShareDirectory;

    public ObservableCollection<NetworkKitDriverFolder> Drivers { get; } = [];

    public ObservableCollection<NetworkKitMenuRow> Entries { get; } = [];

    public bool HasDrivers => Drivers.Count > 0;

    public bool HasEntries => Entries.Count > 0;

    /// <summary>Fin de la dernière lecture demandée.</summary>
    public Task Completion => _reading.Completion;

    private NetworkKitShare Share => new(_files, Folder);

    /// <summary>Relit le partage ; un menu modifié et non enregistré est gardé.</summary>
    [RelayCommand]
    public Task RefreshAsync() => _reading.Start(async token =>
    {
        var share = Share;
        try
        {
            var (drivers, menu) = await Task.Run(() => (share.ReadDrivers(), share.ReadMenu()), token);
            token.ThrowIfCancellationRequested();
            Drivers.Clear();
            foreach (var folder in drivers)
            {
                Drivers.Add(folder);
            }

            if (!IsMenuModified)
            {
                ShowMenu(menu);
            }

            Error = ErrorDetail = null;
        }
        catch (Exception ex) when (SourceErrors.IsExpected(ex))
        {
            token.ThrowIfCancellationRequested();
            Drivers.Clear();
            Error = $"Lecture impossible : {share.Root}.";
            ErrorDetail = ex.Message;
        }
    });

    /// <summary>L'emplacement du partage a changé.</summary>
    public void RefreshLocation() => OnPropertyChanged(nameof(Folder));

    // ----- Pilotes -----

    private bool CanAddDrivers() => _operation.IsIdle && NetworkKitShare.CleanModel(Model) is not null;

    private bool CanRemoveDrivers() => _operation.IsIdle && SelectedDrivers is not null;

    [RelayCommand(CanExecute = nameof(CanAddDrivers))]
    private async Task AddDriversAsync()
    {
        var model = NetworkKitShare.CleanModel(Model)!;
        if (_dialogs.OpenFolder($"Pilotes de {model}") is not { Length: > 0 } source)
        {
            return;
        }

        var share = Share;
        if (await _operation.RunAsync($"Copie des pilotes de {model}…", "Pilotes du kit", (_, token) => Task.Run(() => share.AddDrivers(model, source), token)))
        {
            Model = string.Empty;
        }

        await RefreshAsync();
    }

    [RelayCommand]
    private void UseCommon() => Model = NetworkKitShare.CommonDrivers;

    [RelayCommand(CanExecute = nameof(CanRemoveDrivers))]
    private async Task RemoveDriversAsync()
    {
        var folder = SelectedDrivers!.Name;
        if (!_dialogs.Confirm("Pilotes du kit", $"Supprimer les pilotes de {folder} ?", isDanger: true))
        {
            return;
        }

        var share = Share;
        await _operation.RunAsync($"Suppression des pilotes de {folder}…", "Pilotes du kit", (_, token) => Task.Run(() => share.RemoveDrivers(folder), token));
        await RefreshAsync();
    }

    [RelayCommand]
    private void OpenDrivers() => WdsFolders.Open(_shell, _dialogs, Share.DriversDirectory);

    // ----- Menu -----

    private bool HasSelectedEntry() => SelectedEntry is not null;

    private bool CanSaveMenu() => IsMenuModified && _operation.IsIdle;

    [RelayCommand]
    private void AddEntry()
    {
        var row = new NetworkKitMenuRow { Title = "Windows", File = @"Images\" };
        Track(row);
        SelectedEntry = row;
        IsMenuModified = true;
    }

    [RelayCommand(CanExecute = nameof(HasSelectedEntry))]
    private void RemoveEntry()
    {
        Entries.Remove(SelectedEntry!);
        SelectedEntry = Entries.LastOrDefault();
        IsMenuModified = true;
    }

    [RelayCommand(CanExecute = nameof(HasSelectedEntry))]
    private void BrowseImage() => Browse("Image Windows", "Images Windows (*.wim;*.esd;*.swm)|*.wim;*.esd;*.swm", (row, path) => row.File = path);

    [RelayCommand(CanExecute = nameof(HasSelectedEntry))]
    private void BrowseAnswerFile() => Browse("Fichier de réponses", "Fichier de réponses (*.xml)|*.xml", (row, path) => row.AnswerFile = path);

    [RelayCommand(CanExecute = nameof(CanSaveMenu))]
    private async Task SaveMenuAsync()
    {
        var share = Share;
        var entries = Entries.Select(e => e.ToEntry()).ToList();
        if (await _operation.RunAsync("Enregistrement du menu…", "Menu du kit", (_, token) => Task.Run(() => share.WriteMenu(entries), token)))
        {
            IsMenuModified = false;
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private Task ReloadMenuAsync() => DiscardMenu() ? RefreshAsync() : Task.CompletedTask;

    /// <summary>Abandonne les modifications du menu, avec l'accord de l'utilisateur.</summary>
    private bool DiscardMenu()
    {
        if (IsMenuModified && !_dialogs.Confirm("Menu du kit", "Abandonner les modifications du menu ?", isDanger: true))
        {
            return false;
        }

        IsMenuModified = false;
        return true;
    }

    private void Browse(string title, string filter, Action<NetworkKitMenuRow, string> write)
    {
        if (_dialogs.OpenFile(title, filter, Folder) is not { Length: > 0 } file)
        {
            return;
        }

        if (WinPath.IsUnder(file, Folder))
        {
            write(SelectedEntry!, WinPath.Normalize(file)[(Folder.Length + 1)..]);
        }
        else
        {
            _dialogs.ShowError(title, $"Choisissez un fichier de {Folder}.");
        }
    }

    private void CheckMenu() =>
        MenuWarning = Entries.SelectMany(e => new[] { e.File, e.AnswerFile }).FirstOrDefault(p => !System.Text.Ascii.IsValid(p)) is { } path
            ? $"Accents illisibles dans WinPE : {path}."
            : null;

    private void ShowMenu(IEnumerable<NetworkKitMenuEntry> entries)
    {
        Entries.Clear();
        foreach (var entry in entries)
        {
            Track(NetworkKitMenuRow.From(entry));
        }

        SelectedEntry = Entries.FirstOrDefault();
        IsMenuModified = false;
    }

    private void Track(NetworkKitMenuRow row)
    {
        row.PropertyChanged += (_, _) =>
        {
            IsMenuModified = true;
            CheckMenu();
        };
        Entries.Add(row);
    }
}
