using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Source;
using Ntlike.App.Services.Usb;
using Ntlike.App.ViewModels.Downloads;
using Ntlike.Core.Downloads;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Téléchargement des images Windows et bibliothèque des images présentes.</summary>
public sealed partial class DownloadViewModel : PageViewModel
{
    private const string CatalogFilter = "Catalogues (*.xml;*.cab)|*.xml;*.cab|Tous les fichiers (*.*)|*.*";
    private const string IsoFilter = "Images ISO (*.iso)|*.iso";

    private readonly DownloadQueue _queue;
    private readonly IDownloadCatalogs _catalogs;
    private readonly SourceInspector _inspector;
    private readonly ImageBrowseService _browse;
    private readonly BuildService _build;
    private readonly PlanRunService _runs;
    private readonly IDialogService _dialogs;
    private readonly ActivityLog _log;
    private readonly IHostEnvironment _host;
    private readonly IShellService _shell;
    private readonly IMessenger _messenger;
    private readonly IAppSettingsStore _settingsStore;
    private readonly IUsbKeyDialog _usbKey;
    private int _reading;
    private int _activations;

    /// <summary>Adresse, chemin réseau ou catalogue de l'utilisateur.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddAddressCommand))]
    private string _address = string.Empty;

    /// <summary>Empreinte SHA-256 attendue, facultative.</summary>
    [ObservableProperty]
    private string _sha256 = string.Empty;

    public DownloadViewModel(
        ProjectSession session,
        DownloadQueue queue,
        IDownloadCatalogs catalogs,
        SourceInspector inspector,
        ImageBrowseService browse,
        BuildService build,
        PlanRunService runs,
        PageOperation operation,
        IDialogService dialogs,
        ActivityLog log,
        IHostEnvironment host,
        IShellService shell,
        IMessenger messenger,
        IAppSettingsStore settingsStore,
        IUsbKeyDialog? usbKey = null)
        : base(session)
    {
        _queue = queue;
        _catalogs = catalogs;
        _inspector = inspector;
        _browse = browse;
        _build = build;
        _runs = runs;
        Operation = operation;
        _dialogs = dialogs;
        _log = log;
        _host = host;
        _shell = shell;
        _messenger = messenger;
        _settingsStore = settingsStore;
        _usbKey = usbKey ?? new NoUsbKeyDialog();
        Choice = new DownloadChoiceViewModel(catalogs, queue);
        Choice.PropertyChanged += OnChoiceChanged;
        queue.LibraryChanged += (_, _) => _ = RefreshLibraryAsync();
        operation.IdleChanged += (_, _) => NotifyCommands();
    }

    public override string Title => "Télécharger";

    public override string Glyph => "\uE896";

    public override NavGroup Group => NavGroup.Source;

    public override int Order => 15;

    /// <summary>Ouverture d'une image, suppression : opérations de la page (les téléchargements suivent leur propre file).</summary>
    public PageOperation Operation { get; }

    /// <summary>Listes déroulantes.</summary>
    public DownloadChoiceViewModel Choice { get; }

    /// <summary>Téléchargements en cours, en attente ou en pause.</summary>
    public ObservableCollection<DownloadItem> Downloads => _queue.Items;

    /// <summary>Images présentes dans le dossier.</summary>
    public ObservableCollection<LibraryRowViewModel> Images { get; } = new();

    public bool HasNoImages => Images.Count == 0;

    /// <summary>Dossier des images.</summary>
    public string Folder => _queue.Folder;

    /// <summary>Garde le fichier <c>.esd</c> après la préparation.</summary>
    public bool KeepEsd
    {
        get => Session.Settings.KeepDownloadedEsd;
        set
        {
            if (value != Session.Settings.KeepDownloadedEsd)
            {
                Session.Settings.KeepDownloadedEsd = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }
    }

    private bool IsIdle => Operation.IsIdle;

    private bool CanStart => Choice.CanDownload || (Choice.HasVersions && Choice.PageAddress is not null);

    private bool CanAddAddress => !string.IsNullOrWhiteSpace(Address);

    public override async Task OnActivatedAsync()
    {
        OnPropertyChanged(nameof(Folder));
        NotifyCommands();
        _activations++;
        UpdateBusy();
        try
        {
            await Task.WhenAll(ReadFolderAsync(), Choice.EnsureLoadedAsync()).ConfigureAwait(true);
        }
        finally
        {
            _activations--;
            UpdateBusy();
        }
    }

    // ----- Nouveau téléchargement -----

    /// <summary>Télécharge l'image choisie, ou ouvre la page Microsoft si son adresse n'est pas connue.</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    private void Start()
    {
        if (Choice is not { CanDownload: true, Image: { } image })
        {
            OpenPage();
            return;
        }

        if (Images.Any(r => r.IsReady && r.Item.Entry?.Image?.Id == image.Id))
        {
            _dialogs.ShowInfo("Télécharger", "Cette image est déjà dans la liste.");
            return;
        }

        Guard("Télécharger", () => _queue.Add(image));
    }

    [RelayCommand]
    private void OpenPage()
    {
        if (Choice.PageAddress is { } page)
        {
            Guard("Page Microsoft", () => _shell.OpenUrl(page));
        }
    }

    /// <summary>Télécharge l'adresse saisie ; un catalogue <c>products.xml</c> ou <c>.cab</c> complète les listes.</summary>
    [RelayCommand(CanExecute = nameof(CanAddAddress))]
    private async Task AddAddressAsync()
    {
        var address = Address.Trim();
        if (DownloadCatalogService.LooksLikeCatalog(address))
        {
            await ImportAsync(address).ConfigureAwait(true);
            return;
        }

        var hash = string.IsNullOrWhiteSpace(Sha256) ? null : Sha256.Trim();
        var isInsecure = hash is null && address.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        if (isInsecure && !_dialogs.Confirm("Adresse http", "Sans empreinte SHA-256, le fichier peut être modifié en route. Télécharger ?"))
        {
            return;
        }

        if (Guard("Télécharger", () => _queue.Add(address, hash, isInsecure)))
        {
            Address = string.Empty;
            Sha256 = string.Empty;
        }
    }

    /// <summary>Ajoute un catalogue téléchargé sur le site de Microsoft.</summary>
    [RelayCommand]
    private async Task ImportCatalogAsync()
    {
        if (_dialogs.OpenFile("Catalogue Microsoft", CatalogFilter) is { Length: > 0 } file)
        {
            await ImportAsync(file).ConfigureAwait(true);
        }
    }

    // ----- Téléchargements -----

    [RelayCommand]
    private void Pause(DownloadItem? item) => With(item, _queue.Pause);

    [RelayCommand]
    private void Resume(DownloadItem? item) => With(item, _queue.Resume);

    /// <summary>Abandonne le téléchargement et supprime ce qui est reçu.</summary>
    [RelayCommand]
    private void CancelDownload(DownloadItem? item) => With(item, _queue.Cancel);

    // ----- Images présentes -----

    /// <summary>Ouvre l'image comme source du projet et affiche la page « Source ».</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task UseAsync(LibraryRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        const string title = "Utiliser l'image";
        if (MissingHost("L'ouverture d'une image") is { } missing)
        {
            _dialogs.ShowWarning(title, missing);
            return;
        }

        if (!WinPath.EqualsPath(row.Path, Session.SourcePath) && !await ReleaseMountedImageAsync().ConfigureAwait(true))
        {
            return;
        }

        var isOpen = await Operation.RunAsync("Ouverture de l'image…", title, async (progress, token) =>
        {
            var inspection = await _inspector.LoadAsync(row.Path, progress, token).ConfigureAwait(true);
            _log.Success($"Source chargée : {inspection.Path}.");
        }).ConfigureAwait(true);
        if (isOpen)
        {
            _messenger.Send(new NavigateToPageNamedRequest("SourceViewModel"));
        }
    }

    /// <summary>Prépare le support d'un fichier <c>.esd</c> déjà reçu.</summary>
    [RelayCommand]
    private void Prepare(LibraryRowViewModel? row)
    {
        if (row?.Item.Entry is not { } entry)
        {
            return;
        }

        if (_queue.PreparationBlocker is { } blocker)
        {
            _dialogs.ShowWarning("Préparer l'image", blocker);
            return;
        }

        if (Guard("Préparer l'image", () => _queue.Prepare(entry)))
        {
            Images.Remove(row);
            OnPropertyChanged(nameof(HasNoImages));
        }
    }

    [RelayCommand]
    private void Show(LibraryRowViewModel? row)
    {
        if (row is not null)
        {
            Guard("Afficher l'image", () => _shell.ShowInFolder(row.Path));
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task DeleteAsync(LibraryRowViewModel? row)
    {
        if (row is null || !_dialogs.Confirm("Supprimer l'image", $"Supprimer définitivement « {row.Title} » ({DownloadText.Size(row.Item.Size)}) ?", isDanger: true))
        {
            return;
        }

        var library = _queue.Library;
        await Operation.RunAsync("Suppression…", "Supprimer l'image", async (_, _) =>
        {
            try
            {
                await Task.Run(() => library.Delete(row.Item)).ConfigureAwait(true);
                _log.Success($"Image supprimée : {row.Title}.");
            }
            catch (DownloadException ex)
            {
                throw new InvalidOperationException(ex.Message, ex);
            }
        }).ConfigureAwait(true);
        await RefreshLibraryAsync().ConfigureAwait(true);
    }

    /// <summary>Copie l'image sur une clé USB amorçable.</summary>
    [RelayCommand]
    private void CreateUsbKey(LibraryRowViewModel? row)
    {
        if (row is { CanCreateUsbKey: true })
        {
            _usbKey.Show(row.Path, row.Title);
        }
    }

    /// <summary>Crée une ISO amorçable à partir du dossier de support.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task CreateIsoAsync(LibraryRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        const string title = "Créer une ISO";
        if (MissingHost("La création d'une ISO") is { } missing)
        {
            _dialogs.ShowWarning(title, missing);
            return;
        }

        if (_dialogs.SaveFile(title, IsoFilter, row.Item.Name + ".iso", Folder) is not { Length: > 0 } isoPath)
        {
            return;
        }

        BuildPlan? plan = null;
        await Operation.RunAsync("Préparation de l'ISO…", title, async (_, token) =>
        {
            plan = await _build.CreateIsoPlanAsync(row.Path, isoPath, token).ConfigureAwait(true);
        }).ConfigureAwait(true);
        if (plan is null)
        {
            return;
        }

        if (plan.Issues.FirstOrDefault(i => i.Severity == IssueSeverity.Error) is { } error)
        {
            _dialogs.ShowError(title, error.Message);
            return;
        }

        try
        {
            _messenger.Send(new NavigateToPageNamedRequest("ApplyViewModel"));
            await _runs.RunAsync(plan, new PlanRunOptions { Artifacts = [new RunArtifact("ISO", isoPath)] }).ConfigureAwait(true);
        }
        catch (InvalidOperationException ex)
        {
            _dialogs.ShowError(title, ex.Message);
        }
    }

    // ----- Dossier -----

    [RelayCommand]
    private void OpenLibraryFolder() => Guard("Dossier des images", () =>
    {
        Directory.CreateDirectory(Folder);
        _shell.OpenFolder(Folder);
    });

    [RelayCommand]
    private async Task ChangeFolderAsync()
    {
        if (_dialogs.OpenFolder("Dossier des images", Folder) is not { Length: > 0 } folder)
        {
            return;
        }

        Session.Settings.ImagesFolder = folder;
        SaveSettings();
        OnPropertyChanged(nameof(Folder));
        await ReadFolderAsync().ConfigureAwait(true);
    }

    /// <summary>Retrouve les téléchargements inachevés et les images du dossier.</summary>
    private async Task ReadFolderAsync()
    {
        await _queue.RestoreAsync().ConfigureAwait(true);
        await RefreshLibraryAsync().ConfigureAwait(true);
    }

    private async Task RefreshLibraryAsync()
    {
        var reading = ++_reading;
        var library = _queue.Library;
        var rows = await Task.Run(() => library.List().Where(i => i.State != LibraryState.Incomplete).Select(i => new LibraryRowViewModel(i)).ToList()).ConfigureAwait(true);
        if (reading != _reading)
        {
            return;
        }

        var busy = Downloads.Select(d => d.Entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Images.Clear();
        foreach (var row in rows.Where(r => r.Item.Entry is null || !busy.Contains(r.Item.Name)))
        {
            Images.Add(row);
        }

        OnPropertyChanged(nameof(HasNoImages));
    }

    private async Task ImportAsync(string addressOrFile)
    {
        IReadOnlyList<DownloadableImage> images = [];
        var isImported = await Operation.RunAsync("Lecture du catalogue…", "Catalogue Microsoft", async (_, token) =>
        {
            try
            {
                images = await _catalogs.ImportAsync(addressOrFile, token).ConfigureAwait(true);
            }
            catch (DownloadException ex)
            {
                throw new InvalidOperationException(ex.Message, ex);
            }
        }).ConfigureAwait(true);
        if (isImported && images.Count > 0)
        {
            Address = string.Empty;
            _log.Success($"Catalogue ajouté : {images[0].Name}.");
            await Choice.ShowAsync(images[0]).ConfigureAwait(true);
        }
    }

    private async Task<bool> ReleaseMountedImageAsync()
    {
        if (Session.Mounted is not { } mounted)
        {
            return true;
        }

        var question = $"Démonter « {mounted.DisplayName} » et changer de source ?" + (mounted.ReadOnly ? string.Empty : " Ses modifications seront perdues.");
        if (!_dialogs.Confirm("Image montée", question, isDanger: !mounted.ReadOnly))
        {
            return false;
        }

        await Operation.RunAsync("Démontage…", "Démonter l'image", (progress, token) => _browse.UnmountAsync(commit: false, progress, token)).ConfigureAwait(true);
        return Session.Mounted is null;
    }

    private string? MissingHost(string action) =>
        !_host.IsWindows ? action + " demande Windows."
        : !_host.IsElevated ? action + " demande de relancer NTLike en administrateur."
        : null;

    /// <summary>Exécute une action courte ; une erreur attendue s'affiche en une phrase.</summary>
    private bool Guard(string title, Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is DownloadException || SourceErrors.IsExpected(ex))
        {
            _dialogs.ShowWarning(title, ex.Message);
            return false;
        }
    }

    private static void With(DownloadItem? item, Action<DownloadItem> action)
    {
        if (item is not null)
        {
            action(item);
        }
    }

    private void SaveSettings()
    {
        try
        {
            _settingsStore.Save(Session.Settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning($"Réglages de NTLike non enregistrés : {ex.Message}");
        }
    }

    private void OnChoiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DownloadChoiceViewModel.CanDownload) or nameof(DownloadChoiceViewModel.HasVersions) or nameof(DownloadChoiceViewModel.PageAddress))
        {
            StartCommand.NotifyCanExecuteChanged();
        }
        else if (e.PropertyName == nameof(DownloadChoiceViewModel.IsLoading))
        {
            UpdateBusy();
        }
    }

    private void UpdateBusy() => IsBusy = _activations > 0 || Choice.IsLoading;

    private void NotifyCommands()
    {
        UseCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        CreateIsoCommand.NotifyCanExecuteChanged();
        StartCommand.NotifyCanExecuteChanged();
    }
}
