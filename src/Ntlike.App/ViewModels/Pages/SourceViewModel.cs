using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Conversion;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Linux.Source;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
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

    /// <summary>« x64 », « ARM64 »…, ou « ? » si DISM ne l'indique pas (la page affiche alors un avertissement).</summary>
    public string Architecture => _info switch
    {
        { HasDetails: false } => Unread,
        { Architecture: ImageArchitecture.Unknown } => "?",
        _ => SourceDiagnostics.ArchitectureText(_info.Architecture),
    };

    /// <summary>Version de Windows et build (ex. « 24H2 (26100.1742) »).</summary>
    public string Version => Release is { } release ? $"{release.Label} ({Build})" : Build;

    /// <summary>Ordre de la colonne « Version » : build, puis révision.</summary>
    public NaturalText? BuildOrder => NaturalText.Of(Build);

    /// <summary>Nom complet de la version (ex. « Windows 11 24H2 »), ou null si le build n'est pas répertorié.</summary>
    public string? ReleaseName => Release?.Name;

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

    private WindowsRelease? Release => WindowsReleases.Find(_info.Build, IsServer);

    private bool IsServer =>
        _info.InstallationType?.StartsWith("Server", StringComparison.OrdinalIgnoreCase) == true
        || _info.EditionId?.StartsWith("Server", StringComparison.OrdinalIgnoreCase) == true;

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
    private readonly SourceInspector _inspector;
    private readonly ImageBrowseService _browse;
    private readonly IDialogService _dialogs;
    private readonly ActivityLog _log;
    private readonly IHostEnvironment _host;
    private readonly IShellService _shell;
    private readonly IToolLocator _tools;
    private readonly IFileSystem _fileSystem;
    private readonly IDriveProbe _drives;
    private readonly IMessenger _messenger;
    private readonly IAppSettingsStore _settingsStore;
    private readonly IToolStatusProvider _toolStatus;
    private readonly LinuxSource _linux;
    private readonly IConversionDialog _conversion;

    /// <summary>Chemin saisi ou choisi parmi les sources récentes.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadCommand))]
    private string _pathInput = string.Empty;

    /// <summary>Demande de montage en lecture-écriture, pour la prochaine édition montée.</summary>
    [ObservableProperty]
    private bool _allowChanges;

    public SourceViewModel(
        ProjectSession session,
        SourceInspector inspector,
        ImageBrowseService browse,
        PageOperation operation,
        IDialogService dialogs,
        ActivityLog log,
        IHostEnvironment host,
        IShellService shell,
        IToolLocator tools,
        IFileSystem fileSystem,
        IDriveProbe drives,
        IMessenger messenger,
        IAppSettingsStore settingsStore,
        IToolStatusProvider toolStatus,
        LinuxSource linux,
        LinuxImageChoicesViewModel linuxImage,
        IConversionDialog? conversion = null)
        : base(session)
    {
        _conversion = conversion ?? new NoConversionDialog();
        messenger.Register<SourceViewModel, ImageReplacedMessage>(this, static (page, message) => page.OnImageReplaced(message));
        Linux = linuxImage;
        _linux = linux;
        _inspector = inspector;
        _browse = browse;
        Operation = operation;
        _dialogs = dialogs;
        _log = log;
        _host = host;
        _shell = shell;
        _tools = tools;
        _fileSystem = fileSystem;
        _drives = drives;
        _messenger = messenger;
        _settingsStore = settingsStore;
        _toolStatus = toolStatus;

        RecentSources = new ObservableCollection<string>(session.Settings.RecentSources);
        _pathInput = session.SourcePath ?? string.Empty;
        RebuildEditions();
        RefreshSource();

        session.Editions.CollectionChanged += OnEditionsChanged;
        session.SelectedIndexes.CollectionChanged += OnSelectedIndexesChanged;
        session.PropertyChanged += OnSessionPropertyChanged;
        inspector.CurrentChanged += (_, _) => RefreshSource();
        session.PresetReplaced += (_, _) => OnPropertyChanged(nameof(HostBanner));
        operation.IdleChanged += (_, _) => OnIdleChanged();
    }

    public override string Title => "Source";

    public override string Glyph => "\uE958";

    public override NavGroup Group => NavGroup.Source;

    public override PageSystems Systems => PageSystems.All;

    public override int Order => 10;

    /// <summary>Opération en cours sur la page : chargement, montage, démontage.</summary>
    public PageOperation Operation { get; }

    // ----- Choix de la source -----

    public ObservableCollection<string> RecentSources { get; }

    /// <summary>Ce qui manque à cette machine pour lire et monter les images, ou null.</summary>
    public string? HostWarning => HostRequirements.ExplainMissing(_host);

    /// <summary>Vrai si NTLike manque seulement des droits d'administrateur et peut se relancer avec.</summary>
    public bool CanRestartElevated => _host is { IsWindows: true, IsElevated: false } && _toolStatus.GetElevation().CanRestartElevated;

    /// <summary><see cref="HostWarning"/>, sauf avec un preset Linux : ces images se lisent sans Windows et sans droits.</summary>
    public string? HostBanner => Session.Preset.System == PresetSystem.Linux ? null : HostWarning;

    // ----- Résumé -----

    /// <summary>Image Linux : renseignements et systèmes à modifier.</summary>
    public LinuxImageChoicesViewModel Linux { get; }

    public bool HasSource => !string.IsNullOrEmpty(Session.SourcePath);

    /// <summary>Nom du fichier ou du dossier choisi.</summary>
    public string SourceName => Session.SourcePath is { Length: > 0 } path && WinPath.GetFileName(path) is { Length: > 0 } name ? name : Session.SourcePath ?? string.Empty;

    /// <summary>Nature de la source en français.</summary>
    public string KindText => Kind switch
    {
        SourceKind.Iso => "ISO",
        SourceKind.MediaFolder => "Dossier",
        SourceKind.Wim => "WIM",
        SourceKind.Esd => "ESD",
        SourceKind.Swm => "SWM",
        _ => string.Empty,
    };

    /// <summary>Racine du support et étiquette de l'ISO ; null pour une image seule.</summary>
    public string? MediaText => Session.MediaRoot is { Length: > 0 } root
        ? Inspection?.Iso?.VolumeLabel is { Length: > 0 } label ? $"{root} ({label})" : root
        : null;

    /// <summary>Support complet auquel appartient l'image choisie seule, ou null.</summary>
    public string? ContainingMedia => Session.MediaRoot is null ? Inspection?.ContainingMedia : null;

    public string? InstallImageText => Session.InstallImagePath is not { Length: > 0 } path
        ? null
        : string.Concat(
            path,
            Inspection is { SplitFileCount: > 1 } split ? $" ({split.SplitFileCount} fichiers)" : string.Empty,
            Inspection?.InstallImageBytes is { } bytes ? $" — {SizeText.Format(bytes)}" : string.Empty);

    public string TotalSizeText => Session.LinuxImage is not null ? Linux.KindText : Inspection?.IsoBytes is { } iso ? $"{KindText} — {SizeText.Format(iso)}" : KindText;

    /// <summary>Problèmes de la source, des plus graves aux moins graves.</summary>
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

    /// <summary>Éditions qui seront traitées : celles cochées, sinon celle sélectionnée.</summary>
    public string SelectionText
    {
        get
        {
            var names = Editions.Where(r => r.IsChecked).Select(r => r.Name).ToList();
            if (names.Count == 0 && SelectedEdition is { } row)
            {
                names.Add(row.Name);
            }

            return names.Count switch
            {
                0 => "Aucune édition à traiter",
                1 => $"À traiter : {names[0]}",
                _ => $"{names.Count} éditions à traiter : {string.Join(", ", names)}",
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
        { ReadOnly: true } => "Lecture seule",
        _ => "Lecture-écriture",
    };

    public string? MountDirectory => Session.Mounted?.MountDirectory;

    /// <summary>Vrai si les modifications faites dans le dossier de montage peuvent être enregistrées.</summary>
    public bool CanSaveChanges => Session.Mounted is { ReadOnly: false };

    public string MountButtonText => SelectedEdition is { } row
        ? $"Monter « {row.Name} »"
        : "Monter";

    /// <summary>Faux lorsque l'édition sélectionnée est déjà celle qui est montée : il n'y a alors rien d'autre à monter.</summary>
    public bool CanOfferMount => !IsSelectedEditionMounted;

    /// <summary>Vrai si l'image d'installation accepte un montage en lecture-écriture.</summary>
    public bool CanAllowChanges => ChangesUnavailableReason is null;

    /// <summary>Effet du montage en lecture-écriture, ou raison de son indisponibilité (infobulle).</summary>
    public string ChangesHint => ChangesUnavailableReason ?? "Modifier les fichiers à la main, puis enregistrer dans l'image d'origine";

    private string? ChangesUnavailableReason => Kind switch
    {
        _ when Session.Settings.ReadOnlyBrowse => "Préférence « Toujours monter en lecture seule » active",
        SourceKind.Iso => "Un ISO ne peut pas être modifié : copiez-le dans un dossier.",
        _ when InstallKind is SourceKind.Esd or SourceKind.Swm => "Une image ESD ou SWM n'est montée qu'en lecture seule.",
        _ when Inspection is { IsReadOnlyMedia: true } => "Lecteur en lecture seule : copiez le support dans un dossier.",
        _ => null,
    };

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

    private bool IsIdle => Operation.IsIdle;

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
        OnPropertyChanged(nameof(HostBanner));
        OnPropertyChanged(nameof(CanRestartElevated));
        RefreshMount();
        NotifyCommands();
        return Task.CompletedTask;
    }

    /// <summary>Fichiers ou dossiers déposés sur la page : la première source reconnue est chargée ; un preset est ouvert.</summary>
    public async Task DropAsync(IReadOnlyList<string> paths)
    {
        if (!IsIdle || SourceClassifier.PickDropped(paths) is not { } path)
        {
            return;
        }

        if (SourceClassifier.IsImport(path))
        {
            _messenger.Send(new ImportFileRequest(path));
            return;
        }

        if (SourceClassifier.IsPreset(path))
        {
            _messenger.Send(new OpenPresetRequest(path));
            return;
        }

        await LoadSourceAsync(path).ConfigureAwait(true);
    }

    // ----- Commandes : source -----

    /// <summary>Fichier d'une image Windows ou Linux.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task ChooseFileAsync() =>
        await OpenPathAsync(_dialogs.OpenFile("Ouvrir une image", SourceClassifier.FileFilter, LastDirectory)).ConfigureAwait(true);

    /// <summary>Dossier d'un support déjà extrait.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task ChooseFolderAsync() =>
        await OpenPathAsync(_dialogs.OpenFolder("Ouvrir un dossier", LastDirectory)).ConfigureAwait(true);

    /// <summary>Charge l'image demandée par une autre page (<see cref="OpenSourceRequest"/>).</summary>
    [RelayCommand]
    private async Task OpenPathAsync(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path) && IsIdle)
        {
            await LoadSourceAsync(path).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void Download() => _messenger.Send(new NavigateToPageNamedRequest("DownloadViewModel"));

    /// <summary>Le Windows de cet ordinateur ou d'un autre volume, à la place d'une image.</summary>
    [RelayCommand]
    private void ShowInstalled() => _messenger.Send(new NavigateToPageNamedRequest(nameof(InstalledViewModel)));

    /// <summary>Relance NTLike en administrateur, avec le preset ouvert.</summary>
    [RelayCommand]
    private void RestartElevated() => ElevatedRestart.Run(Session, _toolStatus, _dialogs, _log);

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
        if (!await ReleaseMountedImageAsync().ConfigureAwait(true))
        {
            return;
        }

        await Operation.RunAsync("Fermeture de la source…", "Fermer la source", async (_, token) =>
        {
            await _inspector.CloseAsync(token).ConfigureAwait(true);
            _linux.Close();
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
        else if ((Session.InstallImagePath ?? Session.SourcePath) is { Length: > 0 } image)
        {
            _shell.ShowInFolder(image);
        }
    });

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

    // ----- Commandes : conversion -----

    /// <summary>Convertit l'image ouverte, ou une autre, et réunit plusieurs images.</summary>
    [RelayCommand]
    private void Convert() => _conversion.Show(new ConversionStart(Session.SourcePath is { Length: > 0 } path ? [path] : []));

    private bool CanChangeEdition(EditionRowViewModel? row) => row is not null && HasSource;

    [RelayCommand(CanExecute = nameof(CanChangeEdition))]
    private void ConvertEdition(EditionRowViewModel? row) => ShowConversion(row, EditionChange.None);

    [RelayCommand(CanExecute = nameof(CanChangeEdition))]
    private void EditEdition(EditionRowViewModel? row) => ShowConversion(row, EditionChange.Rename);

    [RelayCommand(CanExecute = nameof(CanChangeEdition))]
    private void DuplicateEdition(EditionRowViewModel? row) => ShowConversion(row, EditionChange.Duplicate);

    [RelayCommand(CanExecute = nameof(CanChangeEdition))]
    private void DeleteEdition(EditionRowViewModel? row) => ShowConversion(row, EditionChange.Delete);

    [RelayCommand(CanExecute = nameof(CanChangeEdition))]
    private async Task MountEditionAsync(EditionRowViewModel? row)
    {
        SelectedEdition = row;
        if (CanMount)
        {
            await MountAsync().ConfigureAwait(true);
        }
    }

    private void ShowConversion(EditionRowViewModel? row, EditionChange change)
    {
        if (row is not null && Session.SourcePath is { } path)
        {
            _conversion.Show(new ConversionStart(path) { Edition = row.Index, Change = change });
        }
    }

    /// <summary>L'image ouverte vient d'être remplacée par une conversion : ses éditions sont relues, et les choix suivent leurs éditions.</summary>
    private async void OnImageReplaced(ImageReplacedMessage message)
    {
        if (Session.SourcePath is not { } path || (!WinPath.EqualsPath(path, message.Path) && !WinPath.IsUnder(path, message.Path)))
        {
            return;
        }

        await Operation.RunAsync(
            "Ouverture de l'image…",
            "Ouvrir une image",
            async (progress, token) => await _inspector.LoadAsync(path, progress, token, message.Numbers).ConfigureAwait(true)).ConfigureAwait(true);
    }

    // ----- Commandes : consultation -----

    [RelayCommand(CanExecute = nameof(CanMount))]
    private async Task MountAsync()
    {
        if (SelectedEdition is not { } row || Session.InstallImagePath is not { } imageFile)
        {
            return;
        }

        var kind = InstallKind;
        if (ImageBrowseService.RequiresExport(kind) && !ConfirmExport(row))
        {
            return;
        }

        if (!await ReleaseMountedImageAsync().ConfigureAwait(true))
        {
            return;
        }

        var request = new BrowseRequest(imageFile, kind, row.Info, ReadOnly: !(AllowChanges && CanAllowChanges));
        await Operation.RunAsync($"Montage de « {row.Name} »…", "Monter l'édition", async (progress, token) =>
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
                "Démonter",
                UnsavedChangesQuestion,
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
            "Enregistrer et démonter",
            $"Enregistrer les modifications dans l'image ?\n{Session.Mounted?.ImageFile} sera modifié définitivement.",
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

    private string? LastDirectory => SourceClassifier.LastDirectory(Session.Settings);

    private string UnsavedChangesQuestion => $"Démonter « {MountedTitle} » sans enregistrer ?\nLes modifications faites dans {MountDirectory} seront perdues.";

    /// <summary>Charge une source (autre que celle dont provient l'image montée, qui est d'abord démontée).</summary>
    private async Task LoadSourceAsync(string path)
    {
        var source = SourceClassifier.CleanPath(path);
        PathInput = source;

        // Un fichier absent est signalé comme tel, avec ou sans droits.
        var missing = _fileSystem.FileExists(source) || _fileSystem.DirectoryExists(source) ? HostWarning : null;
        LinuxImageInfo? image = null;
        if (LinuxSource.CanRead(source))
        {
            // Une image Linux se lit sans Windows, sans montage et sans droits d'administrateur. L'ouverture suit dans la même opération :
            // une annulation reçue entre les deux n'est pas perdue. Seul un démontage, qui a sa propre opération, les sépare.
            var isOpened = false;
            var isDone = await Operation.RunAsync("Ouverture de l'image…", "Ouvrir une image", async (progress, token) =>
            {
                image = await _linux.ReadAsync(source, progress, token).ConfigureAwait(true);
                token.ThrowIfCancellationRequested();
                if (image is not null ? Session.Mounted is null : missing is null && (Session.Mounted is null || WinPath.EqualsPath(source, Session.SourcePath)))
                {
                    await OpenAsync(progress, token).ConfigureAwait(true);
                    isOpened = true;
                }
            }, error => OfferToForget(source, error)).ConfigureAwait(true);
            if (!isDone || isOpened)
            {
                SyncRecentSources();
                return;
            }
        }

        if (image is null && missing is not null)
        {
            _dialogs.ShowWarning("Ouvrir une image", missing);
            return;
        }

        if ((image is not null || !WinPath.EqualsPath(source, Session.SourcePath)) && !await ReleaseMountedImageAsync().ConfigureAwait(true))
        {
            return;
        }

        await Operation.RunAsync("Ouverture de l'image…", "Ouvrir une image", OpenAsync, error => OfferToForget(source, error)).ConfigureAwait(true);
        SyncRecentSources();

        async Task OpenAsync(IProgress<SourceProgress> progress, CancellationToken token)
        {
            if (image is not null)
            {
                await _linux.OpenAsync(source, image, token).ConfigureAwait(true);
                return;
            }

            var inspection = await _inspector.LoadAsync(source, progress, token).ConfigureAwait(true);
            PathInput = inspection.Path;
            _linux.Leave();
            var count = Session.Editions.Count;
            _log.Success($"Image ouverte : {inspection.Path} ({(count == 1 ? "1 édition" : $"{count} éditions")}).");
        }
    }

    /// <summary>Une source récente disparue peut être retirée de la liste.</summary>
    private void OfferToForget(string source, Exception error)
    {
        var known = Session.Settings.RecentSources.FirstOrDefault(p => WinPath.EqualsPath(p, source));
        if (known is null || error is not SourceOperationException || _fileSystem.FileExists(source) || _fileSystem.DirectoryExists(source))
        {
            return;
        }

        if (_dialogs.Confirm("Image introuvable", $"Retirer {source} des images récentes ?"))
        {
            Session.Settings.RecentSources.Remove(known);
            SaveSettings();
        }
    }

    /// <summary>
    /// Une édition ESD ou SWM est exportée dans un WIM temporaire avant d'être montée : question posée seulement si le disque
    /// n'a peut-être pas la place.
    /// </summary>
    private bool ConfirmExport(EditionRowViewModel row) =>
        _drives.Find(_browse.TemporaryDirectory)?.FreeBytes is not { } free
        || free > row.Info.SizeBytes
        || _dialogs.Confirm(
            "Espace disque",
            $"Monter « {row.Name} » malgré le manque de place ?\nL'export demande jusqu'à {SizeText.Format(row.Info.SizeBytes)}, {SizeText.Format(free)} libres.");

    /// <summary>Démonte l'image consultée si une opération l'exige, après confirmation si des modifications seraient perdues.</summary>
    /// <returns>Faux si l'utilisateur refuse ou si le démontage échoue.</returns>
    private async Task<bool> ReleaseMountedImageAsync()
    {
        if (Session.Mounted is not { } mounted)
        {
            return true;
        }

        if (!mounted.ReadOnly && !_dialogs.Confirm("Démonter", UnsavedChangesQuestion, isDanger: true))
        {
            return false;
        }

        await UnmountCoreAsync(commit: false).ConfigureAwait(true);
        return Session.Mounted is null;
    }

    private Task UnmountCoreAsync(bool commit)
    {
        var name = MountedTitle;
        return Operation.RunAsync(commit ? "Enregistrement et démontage…" : "Démontage…", "Démonter l'image", async (progress, token) =>
        {
            await _browse.UnmountAsync(commit, progress, token).ConfigureAwait(true);
            _log.Success(commit ? $"« {name} » démontée ; modifications enregistrées." : $"« {name} » démontée sans enregistrer.");
        });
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
            case nameof(ProjectSession.LinuxImage):
                RefreshSource();
                break;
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

    private void OnIdleChanged()
    {
        if (!Operation.IsRunning)
        {
            RefreshNotices();
        }

        NotifyCommands();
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
        OnPropertyChanged(nameof(SourceName));
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(MediaText));
        OnPropertyChanged(nameof(InstallImageText));
        OnPropertyChanged(nameof(ContainingMedia));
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
            MediaRoot = Session.MediaRoot,
            HasBootWim = Session.MediaRoot is null ? null : HasBootWim,
            DismVersion = _tools.DismVersion,
        };

        // Pendant la lecture, « détails non lus » n'est pas encore un problème : les éditions arrivent une par une.
        if (HasSource && (!Operation.IsRunning || input.Editions.All(e => e.HasDetails)))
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
        ChooseFileCommand.NotifyCanExecuteChanged();
        ChooseFolderCommand.NotifyCanExecuteChanged();
        LoadCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        CloseSourceCommand.NotifyCanExecuteChanged();
        ShowSourceCommand.NotifyCanExecuteChanged();
        CheckAllCommand.NotifyCanExecuteChanged();
        UncheckAllCommand.NotifyCanExecuteChanged();
        ConvertEditionCommand.NotifyCanExecuteChanged();
        EditEditionCommand.NotifyCanExecuteChanged();
        DuplicateEditionCommand.NotifyCanExecuteChanged();
        DeleteEditionCommand.NotifyCanExecuteChanged();
        MountEditionCommand.NotifyCanExecuteChanged();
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
