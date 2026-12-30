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
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Téléchargement des images Windows et Linux et bibliothèque des images présentes.</summary>
public sealed partial class DownloadViewModel : PageViewModel
{
    public const int ComposeTab = 0, FilesTab = 1;

    private const string CatalogFilter = "Catalogues (*.xml;*.cab)|*.xml;*.cab|Tous les fichiers (*.*)|*.*";
    private const string IsoFilter = "Images ISO (*.iso)|*.iso";

    /// <summary>Propriétés de la page qui reflètent les listes affichées.</summary>
    private static readonly string[] SharedProperties =
        [nameof(Notice), nameof(ActionText), nameof(ShowsPageLink), nameof(SizeText), nameof(DateText), nameof(IsLoadingVersions)];

    private readonly DownloadQueue _queue;
    private readonly IDownloadCatalogs _catalogs;
    private readonly BuildService _build;
    private readonly PlanRunService _runs;
    private readonly IDialogService _dialogs;
    private readonly ActivityLog _log;
    private readonly IHostEnvironment _host;
    private readonly IShellService _shell;
    private readonly IMessenger _messenger;
    private readonly IAppSettingsStore _settingsStore;
    private readonly IUsbKeyDialog _usbKey;
    private Choice<DownloadSystem> _system;
    private int _reading;
    private int _activations;
    private bool _hasOpened;

    /// <summary>Onglet affiché : <see cref="ComposeTab"/> ou <see cref="FilesTab"/>.</summary>
    [ObservableProperty]
    private int _selectedTab;

    /// <summary>Adresse, chemin réseau ou catalogue de l'utilisateur.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddAddressCommand))]
    private string _address = string.Empty;

    /// <summary>Empreinte attendue, facultative : SHA-256, SHA-512, SHA-1 ou MD5.</summary>
    [ObservableProperty]
    private string _sha256 = string.Empty;

    public DownloadViewModel(
        ProjectSession session,
        DownloadQueue queue,
        IDownloadCatalogs catalogs,
        BuildService build,
        PlanRunService runs,
        PageOperation operation,
        IDialogService dialogs,
        ActivityLog log,
        IHostEnvironment host,
        IShellService shell,
        IMessenger messenger,
        IAppSettingsStore settingsStore,
        ComposeViewModel compose,
        IUsbKeyDialog? usbKey = null,
        ILinuxCatalogs? linux = null)
        : base(session)
    {
        _queue = queue;
        _catalogs = catalogs;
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
        Compose = compose;
        compose.ReadCatalog = Choice.FindCatalogAsync;
        compose.Runner.PropertyChanged += OnRunnerChanged;
        LinuxChoice = new LinuxDownloadChoiceViewModel(linux ?? new NoLinuxCatalogs());
        LinuxChoice.PropertyChanged += OnChoiceChanged;
        SystemChoices =
        [
            .. Choice.Families.Select(f => new Choice<DownloadSystem>(new DownloadSystem(f.Value, null), f.Label)),
            .. LinuxChoice.Systems.Select(s => new Choice<DownloadSystem>(new DownloadSystem(null, s), s.Name)),
        ];
        _system = SystemChoices[0];
        queue.ImageReady += (_, item) => OpenWhenReady(item);
        queue.ChecksumNeeded += (_, item) => OfferChecksum(item);
        queue.LibraryChanged += (_, _) => _ = RefreshLibraryAsync();
        operation.IdleChanged += (_, _) => NotifyCommands();
    }

    public override string Title => "Télécharger";

    public override string Glyph => "\uE896";

    public override NavGroup Group => NavGroup.Source;

    public override PageSystems Systems => PageSystems.All;

    public override int Order => 15;

    /// <summary>Onglet « Image à jour ».</summary>
    public ComposeViewModel Compose { get; }

    /// <summary>Ouverture d'une image, suppression : opérations de la page (les téléchargements suivent leur propre file).</summary>
    public PageOperation Operation { get; }

    /// <summary>Systèmes Windows, puis Linux.</summary>
    public IReadOnlyList<Choice<DownloadSystem>> SystemChoices { get; }

    /// <summary>Système dont les listes sont affichées.</summary>
    public Choice<DownloadSystem>? SelectedSystem
    {
        get => _system;
        set
        {
            if (value is null || value == _system)
            {
                return;
            }

            _system = value;
            if (value.Value.Windows is { } family)
            {
                if (Choice.SelectedFamily?.Value == family)
                {
                    _ = Choice.EnsureLoadedAsync();
                }
                else
                {
                    Choice.SelectedFamily = Choice.Families.First(f => f.Value == family);
                }
            }

            LinuxChoice.System = value.Value.Linux;
            OnPropertyChanged(string.Empty);
            NotifyCommands();
            UpdateBusy();
        }
    }

    /// <summary>Listes déroulantes de Windows.</summary>
    public DownloadChoiceViewModel Choice { get; }

    /// <summary>Listes déroulantes de Linux.</summary>
    public LinuxDownloadChoiceViewModel LinuxChoice { get; }

    public bool IsLinux => _system.Value.Linux is not null;

    /// <summary>L'éditeur publie une liste : sinon, seule sa page est proposée.</summary>
    public bool HasLists => _system.Value.Linux is not { IsListed: false };

    /// <summary>Listes propres aux distributions.</summary>
    public bool HasLinuxLists => IsLinux && HasLists;

    /// <summary>Ce qui demande une action, en une phrase ; null si tout va bien.</summary>
    public string? Notice => IsLinux ? LinuxChoice.Notice : Choice.Notice;

    public string ActionText => IsLinux ? LinuxChoice.ActionText : Choice.ActionText;

    public string PageText => IsLinux ? "Page officielle" : "Page Microsoft";

    public bool ShowsPageLink => IsLinux ? LinuxChoice.ShowsPageLink : Choice.ShowsPageLink;

    public string? SizeText => IsLinux ? LinuxChoice.SizeText : Choice.SizeText;

    public string? DateText => IsLinux ? LinuxChoice.DateText : Choice.DateText;

    /// <summary>Lecture des versions en cours.</summary>
    public bool IsLoadingVersions => IsLinux ? LinuxChoice.IsLoading : Choice.IsLoadingVersions;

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

    /// <summary>Ouvre comme source une image dont le téléchargement se termine.</summary>
    public bool OpenWhenDone
    {
        get => Session.Settings.OpenDownloadedImage;
        set
        {
            if (value != Session.Settings.OpenDownloadedImage)
            {
                Session.Settings.OpenDownloadedImage = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }
    }

    private bool IsIdle => Operation.IsIdle;

    private bool CanStart => IsLinux ? LinuxChoice.CanStart : Choice.CanStart;

    private bool CanAddAddress => !string.IsNullOrWhiteSpace(Address);

    public override async Task OnActivatedAsync()
    {
        OnPropertyChanged(nameof(Folder));
        NotifyCommands();
        _activations++;
        UpdateBusy();
        try
        {
            await Compose.RefreshAsync().ConfigureAwait(true);
            await Task.WhenAll(OpenFolderAsync(), IsLinux ? LinuxChoice.EnsureLoadedAsync() : Choice.EnsureLoadedAsync()).ConfigureAwait(true);
            await Compose.EnsureVersionsAsync().ConfigureAwait(true);
        }
        finally
        {
            _activations--;
            UpdateBusy();
        }
    }

    /// <summary>Ouverte pour la première fois alors qu'un téléchargement attend, la page montre celui-ci.</summary>
    private async Task OpenFolderAsync()
    {
        await ReadFolderAsync().ConfigureAwait(true);
        if (!_hasOpened && Downloads.Count > 0 && !Compose.Runner.IsRunning)
        {
            SelectedTab = FilesTab;
        }

        _hasOpened = true;
    }

    // ----- Nouveau téléchargement -----

    /// <summary>Télécharge l'image choisie, ou ouvre la page de l'éditeur si son adresse n'est pas connue.</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (IsLinux)
        {
            await StartLinuxAsync().ConfigureAwait(true);
            return;
        }

        if (Choice is not { CanDownload: true, Image: { } image })
        {
            OpenPage();
            return;
        }

        if (Images.Any(r => r.IsReady && r.Item.Entry?.IsSameFile(image) == true))
        {
            _dialogs.ShowInfo("Télécharger", "Cette image est déjà dans la liste.");
            return;
        }

        Guard("Télécharger", () => _queue.Add(image));
    }

    private async Task StartLinuxAsync()
    {
        if (LinuxChoice.File is not { } file)
        {
            OpenPage();
            return;
        }

        if (Images.Any(r => r.IsReady && r.Item.Entry?.Linux?.Address == file.Address))
        {
            _dialogs.ShowInfo("Télécharger", "Cette image est déjà dans la liste.");
            return;
        }

        _activations++;
        UpdateBusy();
        try
        {
            file = await LinuxChoice.ResolveAsync(file).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is DownloadException || SourceErrors.IsExpected(ex))
        {
            _dialogs.ShowWarning("Télécharger", ex.Message);
            return;
        }
        finally
        {
            _activations--;
            UpdateBusy();
        }

        Guard("Télécharger", () => _queue.Add(file));
    }

    [RelayCommand]
    private void OpenPage()
    {
        if ((IsLinux ? LinuxChoice.PageAddress : Choice.PageAddress) is { } page)
        {
            Guard(PageText, () => _shell.OpenUrl(page));
        }
    }

    /// <summary>Relit les listes chez l'éditeur.</summary>
    [RelayCommand]
    private Task RefreshAsync() => (IsLinux ? LinuxChoice.RefreshCommand : Choice.RefreshCommand).ExecuteAsync(null);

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
        if (isInsecure && !_dialogs.Confirm("Adresse http", "Sans empreinte, le fichier peut être modifié en route. Télécharger ?"))
        {
            return;
        }

        try
        {
            await _queue.RenewAsync(address, hash, isInsecure).ConfigureAwait(true);
        }
        catch (DownloadException ex)
        {
            _dialogs.ShowWarning("Télécharger", ex.Message);
            return;
        }

        if (Guard("Télécharger", () => _queue.Add(address, hash, isInsecure)))
        {
            Address = string.Empty;
            Sha256 = string.Empty;
        }
    }

    /// <summary>Remet l'adresse à côté du champ de l'empreinte, sauf si une autre est en cours de saisie.</summary>
    private void OfferChecksum(DownloadItem item)
    {
        if (string.IsNullOrWhiteSpace(Address))
        {
            Address = item.Entry.Address;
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

    /// <summary>Ouvre l'image comme source du projet sur la page « Source ».</summary>
    [RelayCommand]
    private void Use(LibraryRowViewModel? row)
    {
        if (row is not null)
        {
            _messenger.Send(new OpenSourceRequest(row.Path));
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
        // Le fichier qu'une composition reçoit n'est pas un téléchargement arrêté.
        if (!Compose.Runner.IsRunning)
        {
            await _queue.RestoreAsync().ConfigureAwait(true);
        }

        await RefreshLibraryAsync().ConfigureAwait(true);
    }

    private void OnRunnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CompositionRunner.IsRunning) && !Compose.Runner.IsRunning)
        {
            _ = RefreshLibraryAsync();
        }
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
            var family = SystemChoices.First(s => s.Value.Windows == images[0].Family);
            if (family != _system)
            {
                _system = family;
                LinuxChoice.System = null;
                OnPropertyChanged(string.Empty);
            }

            await Choice.ShowAsync(images[0]).ConfigureAwait(true);
        }
    }

    private void OpenWhenReady(LibraryItem item)
    {
        if (OpenWhenDone)
        {
            _messenger.Send(new OpenSourceRequest(item.Path));
        }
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
        if (ReferenceEquals(sender, IsLinux ? (object)Choice : LinuxChoice))
        {
            return;
        }

        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(DownloadChoiceViewModel.CanStart))
        {
            StartCommand.NotifyCanExecuteChanged();
        }

        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(DownloadChoiceViewModel.IsLoading))
        {
            UpdateBusy();
        }

        // Le choix fait par programme dans les listes de Windows se voit aussi dans celle des systèmes.
        if (!IsLinux && _system.Value.Windows != Choice.SelectedFamily?.Value)
        {
            _system = SystemChoices.First(s => s.Value.Windows == Choice.SelectedFamily?.Value);
            OnPropertyChanged(nameof(SelectedSystem));
        }

        foreach (var name in SharedProperties.Where(n => string.IsNullOrEmpty(e.PropertyName) || n == e.PropertyName))
        {
            OnPropertyChanged(name);
        }
    }

    private void UpdateBusy() => IsBusy = _activations > 0 || (IsLinux ? LinuxChoice.IsLoading : Choice.IsLoading);

    private void NotifyCommands()
    {
        DeleteCommand.NotifyCanExecuteChanged();
        CreateIsoCommand.NotifyCanExecuteChanged();
        StartCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>Système à télécharger : une famille de Windows ou une distribution Linux.</summary>
public sealed record DownloadSystem(WindowsFamily? Windows, LinuxDownloadSystem? Linux);

/// <summary>Aucune distribution proposée.</summary>
internal sealed class NoLinuxCatalogs : ILinuxCatalogs
{
    public IReadOnlyList<LinuxDownloadSystem> Systems => [];

    public Task<LinuxVersionList> GetVersionsAsync(string system, bool refresh, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<LinuxFileList> GetFilesAsync(string system, string version, bool refresh, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<LinuxDownload> ResolveAsync(LinuxDownload file, CancellationToken cancellationToken) => throw new NotSupportedException();
}
