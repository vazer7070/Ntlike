using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Édition affichée dans la grille de la page « Source ».</summary>
public sealed partial class EditionRowViewModel : ObservableObject
{
    private const string Unread = "—";
    private readonly Action<int, bool> _setChecked;
    private WimImageInfo _info;
    private bool _isChecked;

    [ObservableProperty]
    private bool _isMounted;

    public EditionRowViewModel(WimImageInfo info, bool isChecked, Action<int, bool> setChecked)
    {
        _info = info ?? throw new ArgumentNullException(nameof(info));
        _isChecked = isChecked;
        _setChecked = setChecked ?? throw new ArgumentNullException(nameof(setChecked));
    }

    /// <summary>Informations lues par DISM ; les remplacer (détails lus après le résumé) rafraîchit la ligne.</summary>
    public WimImageInfo Info
    {
        get => _info;
        set
        {
            _info = value ?? throw new ArgumentNullException(nameof(value));
            OnPropertyChanged(string.Empty);
        }
    }

    public int Index => _info.Index;

    public string Name => _info.Name;

    public string? Description => _info.Description;

    public string EditionId => _info.EditionId ?? Unread;

    public string Architecture => _info.HasDetails ? SourceDiagnostics.ArchitectureText(_info.Architecture) : Unread;

    /// <summary>Build et révision (ex. <c>26100.1742</c>).</summary>
    public string Build => _info switch
    {
        { Build: { } build, ServicePackBuild: { } revision } => string.Create(CultureInfo.InvariantCulture, $"{build}.{revision}"),
        { Build: { } build } => build.ToString(CultureInfo.InvariantCulture),
        { Version: { Length: > 0 } version } => version,
        _ => Unread,
    };

    public string Languages => _info.Languages.Count == 0 ? Unread : string.Join(", ", _info.Languages);

    public string Size => _info.SizeBytes > 0 ? SizeText.Format(_info.SizeBytes) : Unread;

    /// <summary>Édition à traiter lors de l'application (<see cref="ProjectSession.SelectedIndexes"/>).</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (value != _isChecked)
            {
                _setChecked(Index, value);
            }
        }
    }

    /// <summary>Met la case à jour depuis la session, sans la modifier en retour.</summary>
    internal void SyncChecked(bool value) => SetProperty(ref _isChecked, value, nameof(IsChecked));
}

/// <summary>
/// Choix de la source (ISO, dossier de support, image), des éditions à traiter et montage d'une édition pour consultation.
/// </summary>
public sealed partial class SourceViewModel : PageViewModel
{
    private const string IsoFilter = "Images ISO (*.iso)|*.iso|Tous les fichiers (*.*)|*.*";
    private const string ImageFilter = "Images Windows (*.wim;*.esd;*.swm)|*.wim;*.esd;*.swm|Tous les fichiers (*.*)|*.*";

    private readonly SourceInspector _inspector;
    private readonly ImageBrowseService _browse;
    private readonly IDialogService _dialogs;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly IHostEnvironment _host;
    private readonly IShellService _shell;
    private readonly IToolLocator _tools;
    private readonly IFileSystem _fileSystem;
    private readonly IDriveProbe _drives;
    private readonly IMessenger _messenger;
    private readonly IAppSettingsStore _settingsStore;
    private readonly IUiDispatcher _dispatcher;
    private CancellationTokenSource? _cancellation;

    /// <summary>Chemin saisi ou choisi parmi les sources récentes.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadCommand))]
    private string _pathInput = string.Empty;

    /// <summary>Vrai pendant une opération de la page (chargement, montage, démontage).</summary>
    [ObservableProperty]
    private bool _isWorking;

    /// <summary>Vrai si l'opération en cours peut être annulée maintenant.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _canCancel;

    [ObservableProperty]
    private string? _progressText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressUnknown))]
    private double? _progressPercent;

    /// <summary>Demande de montage en lecture-écriture, pour la prochaine édition montée.</summary>
    [ObservableProperty]
    private bool _allowChanges;

    public SourceViewModel(
        ProjectSession session,
        SourceInspector inspector,
        ImageBrowseService browse,
        IDialogService dialogs,
        BusyService busy,
        ActivityLog log,
        IHostEnvironment host,
        IShellService shell,
        IToolLocator tools,
        IFileSystem fileSystem,
        IDriveProbe drives,
        IMessenger messenger,
        IAppSettingsStore settingsStore,
        IUiDispatcher dispatcher)
        : base(session)
    {
        _inspector = inspector;
        _browse = browse;
        _dialogs = dialogs;
        _busy = busy;
        _log = log;
        _host = host;
        _shell = shell;
        _tools = tools;
        _fileSystem = fileSystem;
        _drives = drives;
        _messenger = messenger;
        _settingsStore = settingsStore;
        _dispatcher = dispatcher;

        RecentSources = new ObservableCollection<string>(session.Settings.RecentSources);
        _pathInput = session.SourcePath ?? string.Empty;
        RebuildEditions();
        RefreshSource();

        session.Editions.CollectionChanged += OnEditionsChanged;
        session.SelectedIndexes.CollectionChanged += OnSelectedIndexesChanged;
        session.PropertyChanged += OnSessionPropertyChanged;
        inspector.CurrentChanged += (_, _) => RefreshSource();
        busy.PropertyChanged += OnBusyPropertyChanged;
    }

    public override string Title => "Source";

    public override string? Subtitle => "Choisissez le Windows à personnaliser et les éditions à traiter ; montez-en une pour voir son contenu réel.";

    public override string Glyph => "\uE958";

    public override NavGroup Group => NavGroup.Source;

    public override int Order => 10;

    // ----- Choix de la source -----

    public ObservableCollection<string> RecentSources { get; }

    /// <summary>Ce qui manque à cette machine pour lire et monter les images, ou null.</summary>
    public string? HostWarning => HostRequirements.ExplainMissing(_host);

    /// <summary>Vrai si NTLike manque seulement des droits d'administrateur : la page « Espace de travail » permet de le relancer.</summary>
    public bool NeedsElevation => _host is { IsWindows: true, IsElevated: false };

    // ----- Résumé -----

    public bool HasSource => !string.IsNullOrEmpty(Session.SourcePath);

    public bool HasNoSource => !HasSource;

    /// <summary>Nom du fichier ou du dossier choisi.</summary>
    public string SourceName => Session.SourcePath is { Length: > 0 } path && WinPath.GetFileName(path) is { Length: > 0 } name ? name : Session.SourcePath ?? string.Empty;

    /// <summary>Nature de la source en français.</summary>
    public string KindText => Kind switch
    {
        SourceKind.Iso => "Image disque (ISO)",
        SourceKind.MediaFolder => "Dossier de support",
        SourceKind.Wim => "Image WIM seule",
        SourceKind.Esd => "Image ESD seule",
        SourceKind.Swm => "Image découpée (SWM) seule",
        _ => string.Empty,
    };

    /// <summary>Racine du support et étiquette de l'ISO.</summary>
    public string MediaText => Session.MediaRoot is { Length: > 0 } root
        ? Inspection?.Iso?.VolumeLabel is { Length: > 0 } label ? $"{root} ({label})" : root
        : "Aucun : ni image de démarrage, ni ISO possibles";

    public string InstallImageText => Session.InstallImagePath is not { Length: > 0 } path
        ? string.Empty
        : string.Concat(
            path,
            Inspection is { SplitFileCount: > 1 } split ? $" et ses suites ({split.SplitFileCount} fichiers)" : string.Empty,
            Inspection?.InstallImageBytes is { } bytes ? $" — {SizeText.Format(bytes)}" : string.Empty);

    /// <summary>Présence de l'image de démarrage dans le support.</summary>
    public string BootImageText => Session.MediaRoot is not { Length: > 0 }
        ? "Sans objet (image seule)"
        : HasBootWim ? @"Présente (sources\boot.wim)" : "Absente";

    public string TotalSizeText => Inspection?.IsoBytes is { } iso ? $"{KindText} — {SizeText.Format(iso)}" : KindText;

    /// <summary>Remarques sur la source, des plus graves aux simples informations.</summary>
    public ObservableCollection<SourceNotice> Notices { get; } = new();

    // ----- Éditions -----

    public ObservableCollection<EditionRowViewModel> Editions { get; } = new();

    public bool HasEditions => Editions.Count > 0;

    /// <summary>Édition courante (consultation, et application si aucune case n'est cochée).</summary>
    public EditionRowViewModel? SelectedEdition
    {
        get => Session.SelectedEdition is { } edition ? Editions.FirstOrDefault(r => r.Index == edition.Index) : null;
        set
        {
            // La grille propose null pendant la reconstruction de la liste : la sélection de la session fait foi.
            if (value is not null && value.Index != Session.SelectedEdition?.Index)
            {
                Session.SelectedEdition = value.Info;
            }
            else if (value is null)
            {
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Ce qui sera traité lors de l'application, en une phrase.</summary>
    public string SelectionText
    {
        get
        {
            var checkedNames = Editions.Where(r => r.IsChecked).Select(r => r.Name).ToList();
            return checkedNames.Count switch
            {
                0 => SelectedEdition is { } row
                    ? $"Aucune case cochée : seule l'édition sélectionnée, « {row.Name} », sera traitée."
                    : "Sélectionnez une édition, ou cochez celles à traiter.",
                1 => $"Une édition sera traitée : {checkedNames[0]}.",
                _ => $"{checkedNames.Count} éditions seront traitées, l'une après l'autre : {string.Join(", ", checkedNames)}.",
            };
        }
    }

    // ----- Consultation -----

    public bool IsMounted => Session.IsMounted;

    public bool IsNotMounted => !Session.IsMounted;

    public string MountedTitle => Session.Mounted?.DisplayName ?? string.Empty;

    public string MountedModeText => Session.Mounted switch
    {
        null => string.Empty,
        _ when _browse.IsTemporaryImage => "Lecture seule, depuis un WIM temporaire supprimé au démontage",
        { ReadOnly: true } => "Lecture seule",
        _ => "Lecture-écriture : les modifications sont perdues si vous démontez sans enregistrer",
    };

    public string? MountDirectory => Session.Mounted?.MountDirectory;

    /// <summary>Vrai si les modifications faites dans le dossier de montage peuvent être enregistrées.</summary>
    public bool CanSaveChanges => Session.Mounted is { ReadOnly: false };

    public string MountButtonText => SelectedEdition is { } row
        ? IsMounted ? $"Monter « {row.Name} » à la place" : $"Monter « {row.Name} »"
        : "Monter l'édition";

    /// <summary>Faux lorsque l'édition sélectionnée est déjà celle qui est montée : il n'y a alors rien d'autre à monter.</summary>
    public bool CanOfferMount => !IsSelectedEditionMounted;

    /// <summary>Vrai si l'image d'installation accepte un montage en lecture-écriture.</summary>
    public bool CanAllowChanges => ChangesUnavailableReason is null;

    /// <summary>Explication de l'option « lecture-écriture » : conséquence, ou raison de son indisponibilité.</summary>
    public string ChangesHint => ChangesUnavailableReason
        ?? "Pour modifier des fichiers à la main dans le dossier de montage. L'image d'origine n'est changée que si vous choisissez « Enregistrer et démonter ».";

    private string? ChangesUnavailableReason => Kind switch
    {
        _ when Session.Settings.ReadOnlyBrowse => "Désactivé par la préférence « Toujours monter en lecture seule » de la page « Espace de travail ».",
        SourceKind.Iso => "Impossible depuis un ISO, qui ne peut pas être modifié : copiez d'abord le support dans un dossier.",
        _ when InstallKind is SourceKind.Esd or SourceKind.Swm => "Impossible pour une image ESD ou SWM : l'édition est consultée dans un WIM temporaire.",
        _ when Inspection is { IsReadOnlyMedia: true } => "Impossible depuis un lecteur en lecture seule : copiez d'abord le support dans un dossier.",
        _ => null,
    };

    public bool IsProgressUnknown => ProgressPercent is null;

    /// <summary>Informations complémentaires, si la source a été chargée par NTLike pendant cette session.</summary>
    private SourceInspection? Inspection =>
        _inspector.Current is { } current && WinPath.EqualsPath(current.Path, Session.SourcePath) ? current : null;

    private SourceKind Kind => !HasSource
        ? SourceKind.Auto
        : Inspection?.Kind ?? new BuildRequest { SourcePath = Session.SourcePath! }.ResolveSourceKind();

    private SourceKind InstallKind => Session.InstallImagePath is { Length: > 0 } path
        ? new BuildRequest { SourcePath = path }.ResolveSourceKind()
        : SourceKind.Wim;

    private bool HasBootWim => Inspection?.HasBootWim
        ?? (Session.MediaRoot is { Length: > 0 } root && FileExistsSafely(WinPath.Combine(root, "sources", "boot.wim")));

    /// <summary>Vrai si aucune opération n'est en cours, ni sur cette page ni ailleurs.</summary>
    private bool IsIdle => !IsWorking && !_busy.IsBusy;

    private bool CanLoad => IsIdle && !string.IsNullOrWhiteSpace(PathInput);

    private bool CanUseSource => IsIdle && HasSource;

    private bool CanMount => IsIdle && HostWarning is null && SelectedEdition is not null && Session.InstallImagePath is not null && !IsSelectedEditionMounted;

    private bool CanUnmount => IsIdle && IsMounted;

    private bool CanCommit => IsIdle && CanSaveChanges;

    private bool IsSelectedEditionMounted => SelectedEdition is { IsMounted: true };

    public override Task OnActivatedAsync()
    {
        SyncRecentSources();
        if (PathInput.Length == 0)
        {
            // Dernière source utilisée : un clic suffit pour la rouvrir (rien n'est lu ni monté sans l'accord de l'utilisateur).
            PathInput = Session.SourcePath ?? Session.Settings.LastSourcePath ?? string.Empty;
        }

        OnPropertyChanged(nameof(HostWarning));
        OnPropertyChanged(nameof(NeedsElevation));
        RefreshMount();
        NotifyCommands();
        return Task.CompletedTask;
    }

    /// <summary>Fichiers ou dossiers déposés sur la page : la première source reconnue est chargée ; un preset est ouvert.</summary>
    public async Task DropAsync(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0 || !IsIdle)
        {
            return;
        }

        if (paths.FirstOrDefault(p => p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) is { } preset)
        {
            _messenger.Send(new OpenPresetRequest(preset));
            return;
        }

        // Un jeu de fichiers .swm déposé d'un bloc commence par le fichier sans numéro, le plus court.
        await LoadSourceAsync(paths.OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).First()).ConfigureAwait(true);
    }

    // ----- Commandes : source -----

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task ChooseIsoAsync() => await ChooseAsync(_dialogs.OpenFile("Choisir un ISO de Windows", IsoFilter, LastDirectory)).ConfigureAwait(true);

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task ChooseFolderAsync() =>
        await ChooseAsync(_dialogs.OpenFolder("Choisir le dossier d'un support Windows extrait", LastDirectory)).ConfigureAwait(true);

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task ChooseImageAsync() =>
        await ChooseAsync(_dialogs.OpenFile("Choisir une image WIM, ESD ou SWM", ImageFilter, LastDirectory)).ConfigureAwait(true);

    [RelayCommand(CanExecute = nameof(CanLoad))]
    private async Task LoadAsync() => await LoadSourceAsync(PathInput).ConfigureAwait(true);

    /// <summary>Relit les éditions de la source courante.</summary>
    [RelayCommand(CanExecute = nameof(CanUseSource))]
    private async Task RefreshAsync()
    {
        if (Session.SourcePath is { } path)
        {
            await LoadSourceAsync(path).ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseSource))]
    private async Task CloseSourceAsync()
    {
        if (!await ReleaseMountedImageAsync("fermer la source").ConfigureAwait(true))
        {
            return;
        }

        await RunAsync("Fermeture de la source…", "Fermer la source", async (_, token) =>
        {
            await _inspector.CloseAsync(token).ConfigureAwait(true);
            PathInput = string.Empty;
            _log.Info("Source fermée.");
        }).ConfigureAwait(true);
    }

    /// <summary>Ouvre le support (ou le dossier de l'image) dans l'Explorateur.</summary>
    [RelayCommand(CanExecute = nameof(HasSource))]
    private void ShowSource() => Shell(() =>
    {
        if (Session.MediaRoot is { Length: > 0 } root)
        {
            _shell.OpenFolder(root);
        }
        else if (Session.InstallImagePath is { Length: > 0 } image)
        {
            _shell.ShowInFolder(image);
        }
    });

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        CanCancel = false;
        ProgressText = "Annulation…";
        _cancellation?.Cancel();
    }

    [RelayCommand]
    private void GoToWorkspace() => _messenger.Send(new NavigateToPageNamedRequest(nameof(WorkspaceViewModel)));

    // ----- Commandes : éditions -----

    [RelayCommand(CanExecute = nameof(HasEditions))]
    private void CheckAll()
    {
        foreach (var row in Editions)
        {
            row.IsChecked = true;
        }
    }

    [RelayCommand(CanExecute = nameof(HasEditions))]
    private void UncheckAll() => Session.SelectedIndexes.Clear();

    // ----- Commandes : consultation -----

    [RelayCommand(CanExecute = nameof(CanMount))]
    private async Task MountAsync()
    {
        if (SelectedEdition is not { } row || Session.InstallImagePath is not { } imageFile)
        {
            return;
        }

        var kind = InstallKind;
        if (ImageBrowseService.RequiresExport(kind) && !ConfirmExport(row, imageFile))
        {
            return;
        }

        if (!await ReleaseMountedImageAsync($"monter « {row.Name} »").ConfigureAwait(true))
        {
            return;
        }

        var request = new BrowseRequest(imageFile, kind, row.Info, ReadOnly: !(AllowChanges && CanAllowChanges));
        await RunAsync($"Montage de « {row.Name} »…", "Monter l'édition", async (progress, token) =>
        {
            var state = await _browse.MountAsync(request, progress, token).ConfigureAwait(true);
            _log.Success($"« {row.Name} » montée dans {state.MountDirectory} ({(state.ReadOnly ? "lecture seule" : "lecture-écriture")}).");
        }).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanUnmount))]
    private async Task UnmountAsync()
    {
        if (CanSaveChanges
            && !_dialogs.Confirm(
                "Démonter sans enregistrer",
                $"Les modifications faites dans {MountDirectory} seront perdues. Démonter sans enregistrer ?",
                isDanger: true))
        {
            return;
        }

        await UnmountCoreAsync(commit: false).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanCommit))]
    private async Task SaveAndUnmountAsync()
    {
        if (_dialogs.Confirm(
            "Enregistrer dans l'image d'origine",
            $"Les modifications faites dans {MountDirectory} vont être écrites dans {Session.Mounted?.ImageFile}.\n\n"
            + "Ce fichier est modifié définitivement : gardez une copie de l'original. Enregistrer et démonter ?",
            isDanger: true))
        {
            await UnmountCoreAsync(commit: true).ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(IsMounted))]
    private void OpenMountDirectory() => Shell(() =>
    {
        if (MountDirectory is { } directory)
        {
            _shell.OpenFolder(directory);
        }
    });

    private string? LastDirectory => Session.Settings.LastSourcePath is { Length: > 0 } last ? WinPath.GetDirectoryName(last) : null;

    private async Task ChooseAsync(string? path)
    {
        if (path is not null)
        {
            await LoadSourceAsync(path).ConfigureAwait(true);
        }
    }

    /// <summary>Charge une source (autre que celle dont provient l'image montée, qui est d'abord démontée).</summary>
    private async Task LoadSourceAsync(string path)
    {
        var source = SourceClassifier.CleanPath(path);
        PathInput = source;
        if (HostWarning is { } missing)
        {
            _dialogs.ShowWarning("Charger la source", missing);
            return;
        }

        if (!WinPath.EqualsPath(source, Session.SourcePath) && !await ReleaseMountedImageAsync("changer de source").ConfigureAwait(true))
        {
            return;
        }

        await RunAsync("Ouverture de la source…", "Charger la source", async (progress, token) =>
        {
            var inspection = await _inspector.LoadAsync(source, progress, token).ConfigureAwait(true);
            PathInput = inspection.Path;
            var count = Session.Editions.Count;
            _log.Success($"Source chargée : {inspection.Path} ({(count == 1 ? "1 édition" : $"{count} éditions")}).");
        }, error => OfferToForget(source, error)).ConfigureAwait(true);
        SyncRecentSources();
    }

    /// <summary>Une source récente disparue peut être retirée de la liste.</summary>
    private void OfferToForget(string source, Exception error)
    {
        var known = Session.Settings.RecentSources.FirstOrDefault(p => WinPath.EqualsPath(p, source));
        if (known is null || error is not SourceOperationException || _fileSystem.FileExists(source) || _fileSystem.DirectoryExists(source))
        {
            return;
        }

        if (_dialogs.Confirm("Source introuvable", $"{source} n'est plus accessible. La retirer des sources récentes ?"))
        {
            Session.Settings.RecentSources.Remove(known);
            SaveSettings();
        }
    }

    private bool ConfirmExport(EditionRowViewModel row, string imageFile)
    {
        var needed = row.Info.SizeBytes > 0 ? $" Prévoyez jusqu'à {SizeText.Format(row.Info.SizeBytes)} et plusieurs minutes." : " L'opération prend plusieurs minutes.";
        var free = _drives.Find(_browse.TemporaryDirectory)?.FreeBytes is { } bytes ? $" ({SizeText.Format(bytes)} libres)" : string.Empty;
        return _dialogs.Confirm(
            "Exporter l'édition",
            $"{WinPath.GetFileName(imageFile)} ne peut pas être monté directement. NTLike va d'abord exporter « {row.Name} » dans un WIM temporaire :\n"
            + $"{_browse.TemporaryDirectory}{free}\n\n{needed.Trim()} Ce fichier sera supprimé au démontage.\n\nExporter et monter ?");
    }

    /// <summary>Démonte l'image consultée après confirmation, si une opération l'exige.</summary>
    /// <returns>Faux si l'utilisateur refuse ou si le démontage échoue.</returns>
    private async Task<bool> ReleaseMountedImageAsync(string purpose)
    {
        if (Session.Mounted is not { } mounted)
        {
            return true;
        }

        var consequence = mounted.ReadOnly ? string.Empty : "\n\nLes modifications faites dans le dossier de montage seront perdues.";
        if (!_dialogs.Confirm("Image montée", $"« {mounted.DisplayName} » est montée. NTLike doit la démonter pour {purpose}.{consequence}\n\nDémonter et continuer ?", isDanger: !mounted.ReadOnly))
        {
            return false;
        }

        await UnmountCoreAsync(commit: false).ConfigureAwait(true);
        return Session.Mounted is null;
    }

    private Task UnmountCoreAsync(bool commit)
    {
        var name = MountedTitle;
        return RunAsync(commit ? "Enregistrement et démontage…" : "Démontage…", "Démonter l'image", async (progress, token) =>
        {
            await _browse.UnmountAsync(commit, progress, token).ConfigureAwait(true);
            _log.Success(commit ? $"« {name} » démontée ; modifications enregistrées." : $"« {name} » démontée sans enregistrer.");
        });
    }

    /// <summary>
    /// Exécute une opération longue : état occupé, progression, annulation, journal et boîte de dialogue en cas d'échec.
    /// </summary>
    private async Task RunAsync(string message, string title, Func<IProgress<SourceProgress>, CancellationToken, Task> operation, Action<Exception>? onError = null)
    {
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        ProgressText = message;
        ProgressPercent = null;
        IsWorking = true;
        CanCancel = true;
        NotifyCommands();
        Exception? failure = null;
        using (_busy.Begin(message))
        {
            try
            {
                await operation(new ImmediateProgress<SourceProgress>(p => ReportProgress(p, cancellation)), cancellation.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                _log.Info($"{title} : opération annulée.");
            }
            catch (Exception ex) when (SourceErrors.IsExpected(ex))
            {
                failure = ex;
            }
            finally
            {
                _cancellation = null;
                IsWorking = false;
                CanCancel = false;
                ProgressText = null;
                ProgressPercent = null;
            }
        }

        RefreshNotices();
        NotifyCommands();
        if (failure is not null)
        {
            _log.Error($"{title} : {SourceErrors.DescribeForLog(failure)}");
            _dialogs.ShowError(title, SourceErrors.Describe(failure));
            onError?.Invoke(failure);
        }
    }

    /// <summary>
    /// Reçu sur le fil de l'opération et reporté sur celui de l'interface (l'état des commandes y est lié) ; un rapport qui
    /// arrive après la fin de l'opération est ignoré.
    /// </summary>
    private void ReportProgress(SourceProgress progress, CancellationTokenSource operation) => _dispatcher.Post(() =>
    {
        if (!ReferenceEquals(_cancellation, operation))
        {
            return;
        }

        var cancelling = operation.IsCancellationRequested;
        ProgressText = cancelling ? "Annulation…" : progress.Message;
        ProgressPercent = progress.Percent;
        CanCancel = progress.CanCancel && !cancelling;
        _busy.Report(progress.Percent, progress.Message);
    });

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

    private void OnEditionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Détails lus après le résumé : la ligne est mise à jour sur place, la sélection de la grille est conservée.
        if (e is { Action: NotifyCollectionChangedAction.Replace, NewItems: [WimImageInfo info] } && Editions.FirstOrDefault(r => r.Index == info.Index) is { } row)
        {
            row.Info = info;
            RefreshSelection();
            RefreshNotices();
            return;
        }

        RebuildEditions();
        RefreshNotices();
    }

    private void OnSelectedIndexesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var row in Editions)
        {
            row.SyncChecked(Session.SelectedIndexes.Contains(row.Index));
        }

        OnPropertyChanged(nameof(SelectionText));
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ProjectSession.SourcePath):
                PathInput = Session.SourcePath ?? PathInput;
                RefreshSource();
                break;
            case nameof(ProjectSession.MediaRoot):
            case nameof(ProjectSession.InstallImagePath):
                RefreshSource();
                break;
            case nameof(ProjectSession.SelectedEdition):
                RefreshSelection();
                NotifyCommands();
                break;
            case nameof(ProjectSession.Mounted):
                RefreshMount();
                NotifyCommands();
                break;
        }
    }

    private void OnBusyPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BusyService.IsBusy))
        {
            NotifyCommands();
        }
    }

    private void RebuildEditions()
    {
        Editions.Clear();
        foreach (var edition in Session.Editions)
        {
            Editions.Add(new EditionRowViewModel(edition, Session.SelectedIndexes.Contains(edition.Index), SetChecked));
        }

        OnPropertyChanged(nameof(HasEditions));
        RefreshSelection();
        RefreshMount();
        NotifyCommands();
    }

    private void RefreshSelection()
    {
        OnPropertyChanged(nameof(SelectedEdition));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(MountButtonText));
        OnPropertyChanged(nameof(CanOfferMount));
    }

    private void SetChecked(int index, bool value)
    {
        var indexes = Session.SelectedIndexes;
        if (!value)
        {
            indexes.Remove(index);
        }
        else if (!indexes.Contains(index))
        {
            // Ordre des index : c'est aussi celui du traitement.
            indexes.Insert(indexes.Count(i => i < index), index);
        }
    }

    private void RefreshSource()
    {
        OnPropertyChanged(nameof(HasSource));
        OnPropertyChanged(nameof(HasNoSource));
        OnPropertyChanged(nameof(SourceName));
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(MediaText));
        OnPropertyChanged(nameof(InstallImageText));
        OnPropertyChanged(nameof(BootImageText));
        OnPropertyChanged(nameof(TotalSizeText));
        RefreshNotices();
        RefreshMount();
        NotifyCommands();
    }

    private void RefreshNotices()
    {
        Notices.Clear();
        var input = new SourceDiagnosticsInput
        {
            Editions = Session.Editions.ToArray(),
            InstallImagePath = Session.InstallImagePath,
            InstallKind = InstallKind,
            MediaRoot = Session.MediaRoot,
            HasBootWim = Session.MediaRoot is null ? null : HasBootWim,
            ContainingMedia = Inspection?.ContainingMedia,
            DismVersion = _tools.DismVersion,
        };

        // Pendant la lecture, « détails non lus » n'est pas encore un problème : les éditions arrivent une par une.
        if (HasSource && (!IsWorking || input.Editions.All(e => e.HasDetails)))
        {
            foreach (var notice in SourceDiagnostics.Analyze(input))
            {
                Notices.Add(notice);
            }
        }
    }

    private void RefreshMount()
    {
        foreach (var row in Editions)
        {
            row.IsMounted = Session.Mounted is { } mounted && IsMountedRow(row, mounted);
        }

        OnPropertyChanged(nameof(IsMounted));
        OnPropertyChanged(nameof(IsNotMounted));
        OnPropertyChanged(nameof(MountedTitle));
        OnPropertyChanged(nameof(MountedModeText));
        OnPropertyChanged(nameof(MountDirectory));
        OnPropertyChanged(nameof(CanSaveChanges));
        OnPropertyChanged(nameof(MountButtonText));
        OnPropertyChanged(nameof(CanOfferMount));
        OnPropertyChanged(nameof(CanAllowChanges));
        OnPropertyChanged(nameof(ChangesHint));
        if (AllowChanges && !CanAllowChanges)
        {
            AllowChanges = false;
        }
    }

    private bool IsMountedRow(EditionRowViewModel row, MountedImageState mounted) =>
        WinPath.EqualsPath(mounted.ImageFile, Session.InstallImagePath)
            ? mounted.Index == row.Index
            : _browse.IsTemporaryImage && mounted.Info is { } info && info.Index == row.Index && info.Name == row.Name;

    private void NotifyCommands()
    {
        ChooseIsoCommand.NotifyCanExecuteChanged();
        ChooseFolderCommand.NotifyCanExecuteChanged();
        ChooseImageCommand.NotifyCanExecuteChanged();
        LoadCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        CloseSourceCommand.NotifyCanExecuteChanged();
        ShowSourceCommand.NotifyCanExecuteChanged();
        CheckAllCommand.NotifyCanExecuteChanged();
        UncheckAllCommand.NotifyCanExecuteChanged();
        MountCommand.NotifyCanExecuteChanged();
        UnmountCommand.NotifyCanExecuteChanged();
        SaveAndUnmountCommand.NotifyCanExecuteChanged();
        OpenMountDirectoryCommand.NotifyCanExecuteChanged();
    }

    private void SyncRecentSources()
    {
        // La liste alimente une zone de saisie : la vider effacerait le texte affiché.
        var text = PathInput;
        var recent = Session.Settings.RecentSources;
        if (!RecentSources.SequenceEqual(recent))
        {
            RecentSources.Clear();
            foreach (var path in recent)
            {
                RecentSources.Add(path);
            }
        }

        PathInput = text;
    }

    private bool FileExistsSafely(string path)
    {
        try
        {
            return _fileSystem.FileExists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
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
}
