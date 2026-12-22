using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Sous-dossier de l'espace de travail et ce qu'il contient.</summary>
/// <param name="Exists">Vrai si le dossier existe : il est créé au premier usage.</param>
public sealed record WorkspaceFolder(string Name, string Path, string Description, bool Exists);

/// <summary>Montage laissé de côté, avec les actions possibles.</summary>
public sealed class LeftoverRowViewModel
{
    public LeftoverRowViewModel(LeftoverMount mount)
    {
        Mount = mount ?? throw new ArgumentNullException(nameof(mount));
    }

    public LeftoverMount Mount { get; }

    public string Title => Mount.Kind == LeftoverKind.OrphanFolder
        ? "Dossier de montage abandonné"
        : $"{WinPath.GetFileName(Mount.ImageFile)}, index {Mount.Index}";

    /// <summary>État du montage et conséquence, en une phrase.</summary>
    public string StatusText => Mount.Kind switch
    {
        LeftoverKind.Mounted when Mount.ReadWrite => "Montée en lecture-écriture : ses modifications ne sont pas enregistrées.",
        LeftoverKind.Mounted => "Montée en lecture seule.",
        LeftoverKind.NeedsRemount => "À remonter : Windows a redémarré ou perdu l'accès au fichier pendant qu'elle était montée.",
        LeftoverKind.Invalid => "Montage endommagé : il ne peut plus être repris, seulement nettoyé.",
        LeftoverKind.OrphanFolder => "DISM ne connaît plus ce montage, mais ses fichiers occupent toujours le disque.",
        _ => "État inconnu de NTLike : essayez de démonter l'image, puis de nettoyer les montages endommagés.",
    };

    public IssueSeverity Severity => Mount.Kind switch
    {
        LeftoverKind.Invalid => IssueSeverity.Error,
        LeftoverKind.Mounted when !Mount.ReadWrite => IssueSeverity.Info,
        _ => IssueSeverity.Warning,
    };

    /// <summary>Mise en garde pour une image que NTLike n'a pas montée, sinon null.</summary>
    public string? OriginText => Mount.IsInWorkspace
        ? null
        : "Hors de l'espace de travail : elle appartient sans doute à un autre outil (MDT, WDS, DISM). N'y touchez pas s'il s'en sert encore.";

    /// <summary>Vrai si l'image peut redevenir l'image consultée.</summary>
    public bool CanResume => Mount.IsBrowseFolder && Mount.Kind is LeftoverKind.Mounted or LeftoverKind.NeedsRemount;

    /// <summary>Vrai si l'image peut être remontée sans être consultée (plan interrompu).</summary>
    public bool CanRemount => Mount is { Kind: LeftoverKind.NeedsRemount, IsBrowseFolder: false };

    public string DiscardText => Mount.Kind switch
    {
        LeftoverKind.OrphanFolder => "Supprimer le dossier…",
        LeftoverKind.Invalid => "Nettoyer…",
        _ => "Démonter sans enregistrer…",
    };
}

/// <summary>Espace de travail : dossier de construction, outils de la machine, montages à nettoyer et préférences.</summary>
public sealed partial class WorkspaceViewModel : PageViewModel
{
    /// <summary>Page de téléchargement de l'ADK et de son module WinPE (Microsoft).</summary>
    public const string AdkDownloadUrl = "https://learn.microsoft.com/fr-fr/windows-hardware/get-started/adk-install";

    private static readonly string DefaultRoot = new AppSettings().WorkspaceRoot;

    private readonly WorkspaceChecker _checker;
    private readonly IToolStatusProvider _toolStatus;
    private readonly ImageBrowseService _browse;
    private readonly IFileSystem _fileSystem;
    private readonly IShellService _shell;
    private readonly IDialogService _dialogs;
    private readonly IHostEnvironment _host;
    private readonly IAppSettingsStore _settingsStore;
    private readonly ActivityLog _log;
    private string _rootInput = string.Empty;
    private string _adkRootInput = string.Empty;
    private bool _isRootValid = true;

    /// <summary>Volume du dossier de travail : système de fichiers et espace libre ; null s'il est inconnu.</summary>
    [ObservableProperty]
    private string? _driveText;

    [ObservableProperty]
    private string _adkSummary = string.Empty;

    /// <summary>Résultat de la recherche des montages laissés de côté, ou raison pour laquelle elle est impossible.</summary>
    [ObservableProperty]
    private string _leftoversText = string.Empty;

    public WorkspaceViewModel(
        ProjectSession session,
        WorkspaceChecker checker,
        IToolStatusProvider toolStatus,
        ImageBrowseService browse,
        PageOperation operation,
        IFileSystem fileSystem,
        IShellService shell,
        IDialogService dialogs,
        IHostEnvironment host,
        IAppSettingsStore settingsStore,
        ActivityLog log)
        : base(session)
    {
        _checker = checker;
        _toolStatus = toolStatus;
        _browse = browse;
        Operation = operation;
        _fileSystem = fileSystem;
        _shell = shell;
        _dialogs = dialogs;
        _host = host;
        _settingsStore = settingsStore;
        _log = log;

        _rootInput = EffectiveRoot;
        _adkRootInput = session.Settings.AdkRoot ?? string.Empty;
        ShowTools(refresh: false);
        ShowLeftovers();

        operation.IdleChanged += (_, _) => NotifyCommands();
        browse.LeftoversChanged += (_, _) => ShowLeftovers();
        session.PropertyChanged += OnSessionPropertyChanged;
    }

    public override string Title => "Espace de travail";

    public override string? Subtitle => "Dossier où NTLike copie et monte les images, outils de la machine, montages à nettoyer et préférences.";

    public override string Glyph => "\uE838";

    public override NavGroup Group => NavGroup.Source;

    public override int Order => 20;

    /// <summary>Opération en cours sur la page (remontage, démontage, nettoyage).</summary>
    public PageOperation Operation { get; }

    // ----- Dossier de travail -----

    /// <summary>Dossier saisi ; il n'est retenu que s'il est utilisable.</summary>
    public string RootInput
    {
        get => _rootInput;
        set => ApplyRoot(value);
    }

    /// <summary>Dossier réellement utilisé.</summary>
    public string EffectiveRoot => string.IsNullOrWhiteSpace(Session.Settings.WorkspaceRoot) ? DefaultRoot : Session.Settings.WorkspaceRoot;

    /// <summary>Faux si la saisie a été refusée : <see cref="EffectiveRoot"/> reste alors en vigueur.</summary>
    public bool IsRootValid
    {
        get => _isRootValid;
        private set => SetProperty(ref _isRootValid, value);
    }

    public ObservableCollection<SourceNotice> RootNotices { get; } = new();

    public ObservableCollection<WorkspaceFolder> Folders { get; } = new();

    /// <summary>Faux pendant une opération : changer de dossier au milieu d'un montage serait dangereux.</summary>
    public bool CanEditRoot => Operation.IsIdle;

    // ----- Outils et droits -----

    public ObservableCollection<ToolStatusItem> Tools { get; } = new();

    /// <summary>Dossier d'un ADK copié sans être installé ; vide pour la détection automatique.</summary>
    public string AdkRootInput
    {
        get => _adkRootInput;
        set => ApplyAdkRoot(value);
    }

    /// <summary>Explication si le dossier désigné ne contient pas l'ADK, sinon null.</summary>
    public string? AdkRootWarning => Session.Settings.AdkRoot is { } root && !ContainsAdk(root)
        ? $"Ce dossier ne contient pas « {AdkFolder.Name} » : il est ignoré, NTLike cherche l'ADK à son emplacement habituel."
        : null;

    public ElevationReport Elevation => _toolStatus.GetElevation();

    // ----- Montages laissés de côté -----

    public ObservableCollection<LeftoverRowViewModel> Leftovers { get; } = new();

    /// <summary>Ce qui manque à la machine pour utiliser DISM, ou null.</summary>
    public string? HostWarning => HostRequirements.ExplainMissing(_host);

    // ----- Préférences -----

    public bool ConfirmRiskyRemovals
    {
        get => Session.Settings.ConfirmRiskyRemovals;
        set
        {
            if (value != Session.Settings.ConfirmRiskyRemovals)
            {
                Session.Settings.ConfirmRiskyRemovals = value;
                SaveSettings();
                OnPropertyChanged();
            }
        }
    }

    public bool ReadOnlyBrowse
    {
        get => Session.Settings.ReadOnlyBrowse;
        set
        {
            if (value != Session.Settings.ReadOnlyBrowse)
            {
                Session.Settings.ReadOnlyBrowse = value;
                SaveSettings();
                OnPropertyChanged();
            }
        }
    }

    private bool HasHistory => Session.Settings is { } s && (s.RecentPresets.Count > 0 || s.RecentSources.Count > 0 || s.LastSourcePath is not null);

    private bool CanUseDism => Operation.IsIdle && HostWarning is null;

    public override async Task OnActivatedAsync()
    {
        ShowRoot(_checker.Check(_rootInput));
        OnPropertyChanged(nameof(Elevation));
        OnPropertyChanged(nameof(HostWarning));
        OnPropertyChanged(nameof(ConfirmRiskyRemovals));
        OnPropertyChanged(nameof(ReadOnlyBrowse));
        NotifyCommands();
        if (HostWarning is null && Operation.IsIdle)
        {
            await SearchLeftoversAsync().ConfigureAwait(true);
        }
    }

    // ----- Commandes : dossier de travail -----

    [RelayCommand(CanExecute = nameof(CanEditRoot))]
    private void BrowseRoot()
    {
        if (_dialogs.OpenFolder("Choisir le dossier de travail", EffectiveRoot) is { } folder)
        {
            // Racine d'un lecteur choisie : NTLike y crée son propre dossier plutôt que de la refuser.
            RootInput = folder.Trim() is [_, ':'] or [_, ':', '\\'] ? WinPath.Combine(folder.Trim()[..2] + "\\", "NTLike") : folder;
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditRoot))]
    private void ResetRoot() => RootInput = DefaultRoot;

    /// <summary>Ouvre un dossier de l'espace de travail, créé s'il n'existe pas encore (l'Explorateur ouvrirait sinon « Documents »).</summary>
    [RelayCommand]
    private void OpenFolder(string? path)
    {
        var folder = string.IsNullOrEmpty(path) ? EffectiveRoot : path;
        try
        {
            if (!_fileSystem.DirectoryExists(folder))
            {
                _fileSystem.CreateDirectory(folder);
                ShowFolders();
            }

            _shell.OpenFolder(folder);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _dialogs.ShowError("Ouvrir le dossier", ex.Message);
        }
    }

    // ----- Commandes : outils -----

    [RelayCommand]
    private void RefreshTools()
    {
        ShowTools(refresh: true);
        OnPropertyChanged(nameof(Elevation));
    }

    [RelayCommand]
    private void DownloadAdk()
    {
        try
        {
            _shell.OpenUrl(AdkDownloadUrl);
        }
        catch (InvalidOperationException ex)
        {
            _dialogs.ShowError("Télécharger l'ADK", $"{ex.Message}\n\nAdresse : {AdkDownloadUrl}");
        }
    }

    [RelayCommand]
    private void BrowseAdk()
    {
        if (_dialogs.OpenFolder($"Choisir le dossier qui contient « {AdkFolder.Name} »", Session.Settings.AdkRoot) is { } folder)
        {
            AdkRootInput = folder;
        }
    }

    [RelayCommand]
    private void RestartElevated()
    {
        if (Session.IsDirty && !_dialogs.Confirm(
            "Relancer en administrateur",
            "Le preset a des modifications non enregistrées : la nouvelle fenêtre ne les reprendra pas. Relancer NTLike et les abandonner ?"))
        {
            return;
        }

        try
        {
            if (_toolStatus.RestartElevated())
            {
                // L'abandon des modifications vient d'être accepté : la fermeture de cette fenêtre ne doit pas le redemander.
                Session.IsDirty = false;
            }
            else
            {
                _log.Info("Relance en administrateur annulée.");
            }
        }
        catch (InvalidOperationException ex)
        {
            _log.Warning($"Relance en administrateur impossible : {ex.Message}");
            _dialogs.ShowError("Relancer en administrateur", ex.Message);
        }
    }

    // ----- Commandes : montages laissés de côté -----

    [RelayCommand(CanExecute = nameof(CanUseDism))]
    private Task RefreshLeftoversAsync() => SearchLeftoversAsync();

    [RelayCommand(CanExecute = nameof(CanResume))]
    private Task ResumeAsync(LeftoverRowViewModel? row) => row is null
        ? Task.CompletedTask
        : RunAsync("Reprise du montage…", "Reprendre le montage", async (_, token) =>
        {
            var state = await _browse.ResumeAsync(row.Mount, token).ConfigureAwait(true);
            _log.Success($"« {state.DisplayName} » est de nouveau l'image consultée ({state.MountDirectory}).");
        });

    [RelayCommand(CanExecute = nameof(CanRemount))]
    private Task RemountAsync(LeftoverRowViewModel? row) => row is null
        ? Task.CompletedTask
        : RunAsync("Remontage de l'image…", "Remonter l'image", async (_, token) =>
        {
            await _browse.RemountAsync(row.Mount, token).ConfigureAwait(true);
            _log.Success($"Image remontée : {row.Mount.MountDirectory}");
        });

    [RelayCommand(CanExecute = nameof(CanDiscard))]
    private async Task DiscardAsync(LeftoverRowViewModel? row)
    {
        if (row is null || !ConfirmDiscard(row))
        {
            return;
        }

        await RunAsync("Nettoyage du montage…", "Nettoyer le montage", async (progress, token) =>
        {
            await _browse.DiscardAsync(row.Mount, progress, token).ConfigureAwait(true);
            _log.Success($"Montage nettoyé : {row.Mount.MountDirectory}");
        }).ConfigureAwait(true);
    }

    /// <summary>Libère les montages endommagés de toute la machine.</summary>
    [RelayCommand(CanExecute = nameof(CanUseDism))]
    private Task CleanupAsync() => RunAsync("Nettoyage des montages endommagés…", "Nettoyer les montages endommagés", async (_, token) =>
    {
        await _browse.CleanupAsync(token).ConfigureAwait(true);
        _log.Success("Montages endommagés nettoyés.");
    });

    // ----- Commandes : préférences -----

    [RelayCommand(CanExecute = nameof(HasHistory))]
    private void ClearHistory()
    {
        var settings = Session.Settings;
        settings.RecentPresets.Clear();
        settings.RecentSources.Clear();
        settings.LastSourcePath = null;
        settings.LastPresetDirectory = null;
        SaveSettings();
        ClearHistoryCommand.NotifyCanExecuteChanged();
    }

    private bool CanResume(LeftoverRowViewModel? row) => CanUseDism && !Session.IsMounted && row is { CanResume: true };

    private bool CanRemount(LeftoverRowViewModel? row) => CanUseDism && row is { CanRemount: true };

    private bool CanDiscard(LeftoverRowViewModel? row) => CanUseDism && row is not null;

    private bool ConfirmDiscard(LeftoverRowViewModel row)
    {
        var mount = row.Mount;
        var action = mount.Kind switch
        {
            LeftoverKind.OrphanFolder => $"{mount.MountDirectory} et tout son contenu vont être supprimés, après le nettoyage des points de montage de DISM.",
            LeftoverKind.Mounted when !mount.ReadWrite => $"{row.Title} va être démontée ({mount.MountDirectory}).",
            _ => $"{row.Title} va être démontée sans enregistrer ({mount.MountDirectory}) : les modifications qui n'ont pas été enregistrées seront perdues.",
        };
        var origin = row.OriginText is { } text ? "\n\n" + text : string.Empty;
        var isDanger = mount is not { Kind: LeftoverKind.Mounted, ReadWrite: false, IsInWorkspace: true };
        return _dialogs.Confirm("Nettoyer le montage", $"{action}{origin}\n\nContinuer ?", isDanger);
    }

    private async Task RunAsync(string message, string title, Func<IProgress<SourceProgress>, CancellationToken, Task> operation)
    {
        await Operation.RunAsync(message, title, operation).ConfigureAwait(true);

        // Même après un échec : DISM a pu changer l'état d'autres montages.
        await SearchLeftoversAsync().ConfigureAwait(true);
        ShowFolders();
    }

    /// <summary>
    /// Recherche silencieuse : ni opération bloquante ni boîte de dialogue, l'échec est affiché dans la section et noté comme
    /// avertissement dans le journal.
    /// </summary>
    private async Task SearchLeftoversAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        LeftoversText = "Recherche des montages laissés de côté…";
        try
        {
            await _browse.FindLeftoversAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (SourceErrors.IsExpected(ex))
        {
            _log.Warning($"Recherche des montages impossible : {SourceErrors.DescribeForLog(ex)}");
            LeftoversText = $"DISM n'a pas pu lister les montages : {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyRoot(string? value)
    {
        var check = _checker.Check(value);
        var changed = check.IsUsable && !WinPath.EqualsPath(check.Path, EffectiveRoot);
        _rootInput = check.IsUsable ? check.Path : value?.Trim() ?? string.Empty;
        if (changed)
        {
            Session.Settings.WorkspaceRoot = check.Path;
            SaveSettings();
            _log.Info($"Dossier de travail : {check.Path}");
        }

        OnPropertyChanged(nameof(RootInput));
        OnPropertyChanged(nameof(EffectiveRoot));
        ShowRoot(check);

        // Les montages à nettoyer sont ceux du dossier de travail : la liste dépend de lui.
        if (changed && RefreshLeftoversCommand.CanExecute(null))
        {
            RefreshLeftoversCommand.Execute(null);
        }
    }

    private void ShowRoot(WorkspaceCheck check)
    {
        IsRootValid = check.IsUsable;
        DriveText = check.Drive switch
        {
            { Format: { } format, FreeBytes: { } free, TotalBytes: { } total } drive =>
                $"{drive.Name} ({format}) : {SizeText.Format(free)} libres sur {SizeText.Format(total)}",
            _ => null,
        };
        RootNotices.Clear();
        foreach (var notice in check.Notices)
        {
            RootNotices.Add(notice);
        }

        ShowFolders();
    }

    private void ShowFolders()
    {
        var layout = new WorkspaceLayout(EffectiveRoot);
        Folders.Clear();
        Add(layout.MediaDirectory, "Copie du support Windows. NTLike la personnalise, puis en fait un ISO ; la source n'est pas modifiée.");
        Add(layout.MountDirectory, "Images montées pendant l'application du preset ou la consultation d'une édition.");
        Add(layout.OutputDirectory, "Résultats : ISO, images converties, kit réseau, scripts et fichiers pour FOG et WDS.");
        Add(layout.TempDirectory, "Fichiers générés avant leur copie dans l'image : fichier de réponses, scripts, registre, WIM temporaires.");
        Add(layout.ScratchDirectory, "Dossier temporaire de DISM (/ScratchDir).");
        Add(layout.LogDirectory, "Journaux de DISM et de l'application du preset.");

        void Add(string path, string description) =>
            Folders.Add(new WorkspaceFolder(WinPath.GetFileName(path), path, description, FolderExists(path)));
    }

    private bool FolderExists(string path)
    {
        try
        {
            return _fileSystem.DirectoryExists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void ApplyAdkRoot(string? value)
    {
        var path = SourceClassifier.CleanPath(value);
        _adkRootInput = path;
        OnPropertyChanged(nameof(AdkRootInput));
        var root = path.Length == 0 ? null : path;
        if (string.Equals(root, Session.Settings.AdkRoot, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Session.Settings.AdkRoot = root;
        SaveSettings();
        ShowTools(refresh: true);
    }

    private bool ContainsAdk(string root)
    {
        try
        {
            return AdkFolder.FindKitsRoot(root, _fileSystem.DirectoryExists) is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private void ShowTools(bool refresh)
    {
        var report = _toolStatus.GetTools(refresh);
        AdkSummary = report.AdkSummary;
        OnPropertyChanged(nameof(AdkRootWarning));
        Tools.Clear();
        foreach (var tool in report.Items)
        {
            Tools.Add(tool);
        }
    }

    private void ShowLeftovers()
    {
        Leftovers.Clear();
        foreach (var mount in _browse.Leftovers ?? [])
        {
            Leftovers.Add(new LeftoverRowViewModel(mount));
        }

        LeftoversText = _browse.Leftovers switch
        {
            null => "Cliquez sur « Rechercher » pour lister les montages laissés par une session interrompue.",
            [] => "Aucun montage à nettoyer.",
            [_] => "Un montage a été laissé de côté : il occupe de l'espace et peut empêcher un nouveau montage.",
            { Count: var count } => $"{count} montages ont été laissés de côté : ils occupent de l'espace et peuvent empêcher un nouveau montage.",
        };
        NotifyCommands();
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectSession.Mounted))
        {
            NotifyCommands();
        }
    }

    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(CanEditRoot));
        BrowseRootCommand.NotifyCanExecuteChanged();
        ResetRootCommand.NotifyCanExecuteChanged();
        RefreshLeftoversCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        RemountCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
        CleanupCommand.NotifyCanExecuteChanged();
        ClearHistoryCommand.NotifyCanExecuteChanged();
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
}
