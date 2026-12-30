using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Integrate;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>
/// Mises à jour du catalogue Microsoft : celles proposées pour la source, recherche libre, téléchargement par la file, et
/// recherche à chaque construction (<c>updates.online</c>).
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.OnlineUpdatesView</c>.</remarks>
public sealed partial class OnlineUpdatesViewModel : ObservableObject
{
    private static readonly OnlineUpdateOptions Defaults = new();

    private readonly ProjectSession _session;
    private readonly IUpdateCatalog _catalog;
    private readonly OnlineUpdateDownloader _downloader;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly ActivityLog _log;
    private readonly Action<IReadOnlyList<UpdatePackage>> _addPackages;
    private readonly LatestTask _reading = new();
    private readonly LatestTask _packages = new();
    private PresetUpdateFiles _files = PresetUpdateFiles.NamesOnly;
    private bool _isActive;
    private string? _shown;
    private int _page = 1;

    /// <summary>Texte, numéro KB ou identifiant matériel.</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>La liste montre une recherche, et non les mises à jour de la source.</summary>
    [ObservableProperty]
    private bool _isSearch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand))]
    private bool _isLoading;

    /// <summary>D'autres résultats suivent.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MoreCommand))]
    private bool _hasMore;

    /// <summary>Échec de la lecture, en une phrase.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private string? _error;

    /// <summary>Version de Windows de la source, ou nombre de résultats.</summary>
    [ObservableProperty]
    private string? _summary;

    /// <summary>L'onglet est affiché.</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <param name="addPackages">Ajoute des paquets au preset.</param>
    internal OnlineUpdatesViewModel(
        ProjectSession session,
        IUpdateCatalog catalog,
        OnlineUpdateDownloader downloader,
        IDialogService dialogs,
        IShellService shell,
        ActivityLog log,
        Action<IReadOnlyList<UpdatePackage>> addPackages)
    {
        _session = session;
        _catalog = catalog;
        _downloader = downloader;
        _dialogs = dialogs;
        _shell = shell;
        _log = log;
        _addPackages = addPackages;
        Kinds =
        [
            Option(UpdateKind.Cumulative, "Cumulative"),
            Option(UpdateKind.DotNet, ".NET Framework"),
            Option(UpdateKind.ServicingStack, "Pile de maintenance"),
            Option(UpdateKind.SafeOS, "Safe OS (WinRE)"),
            Option(UpdateKind.SetupDynamicUpdate, "Programme d'installation"),
            Option(UpdateKind.Oobe, "Premier démarrage (OOBE)"),
        ];
        Folder = new PathFieldViewModel(() => Read().Folder, value => Edit(o => o.Folder = value), () => { }, dialogs, () => IntegrationPaths.FromSession(session))
        {
            Label = "Dossier des mises à jour",
            Placeholder = @"{workspace}\Updates",
            AllowFolder = true,
        };
        _downloader.Queue.Items.CollectionChanged += OnQueueChanged;
        SyncDownloads();
    }

    public ObservableCollection<OnlineUpdateRow> Rows { get; } = new();

    /// <summary>Mises à jour et pilotes de la file des téléchargements.</summary>
    public ObservableCollection<DownloadItem> Downloads { get; } = new();

    /// <summary>Types cherchés à chaque construction.</summary>
    public IReadOnlyList<OnlineKindOption> Kinds { get; }

    /// <summary>Dossier des fichiers téléchargés.</summary>
    public PathFieldViewModel Folder { get; }

    /// <summary>Fin de la lecture en cours.</summary>
    internal Task Reading => _reading.Completion;

    /// <summary>Fin de la lecture des dossiers de mises à jour du preset.</summary>
    internal Task PackagesReading => _packages.Completion;

    /// <summary>Les dernières mises à jour sont ajoutées à chaque construction.</summary>
    public bool IsEnabled
    {
        get => Read().Enabled;
        set
        {
            if (IsEnabled != value)
            {
                Edit(o => o.Enabled = value);
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Accepte les préversions, dans la liste et à chaque construction.</summary>
    public bool IncludePreviews
    {
        get => Read().IncludePreviews;
        set
        {
            if (IncludePreviews != value)
            {
                Edit(o => o.IncludePreviews = value);
                OnPropertyChanged();
                EnsureShown();
            }
        }
    }

    /// <summary>Build à atteindre au lieu du plus récent, dans la liste et à chaque construction.</summary>
    public string? Build
    {
        get => Read().Build;
        set
        {
            var text = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (Build != text)
            {
                Edit(o => o.Build = text);
                OnPropertyChanged();
                EnsureShown();
            }
        }
    }

    /// <summary>Date du jour, pour la fin du support.</summary>
    internal TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>Support terminé de l'édition affichée ; null tant qu'il dure.</summary>
    public string? SupportText => Target is { Support: { } support } target ? support.Describe(target.Release.Name, DateOnly.FromDateTime(Time.GetLocalNow().Date)) : null;

    /// <summary>Ce que l'on peut encore intégrer.</summary>
    public string? SupportAdvice => Target?.Support?.Advice;

    /// <summary>Texte d'une liste vide.</summary>
    public string? EmptyText =>
        IsLoading || Rows.Count > 0 || Error is not null ? null
        : IsSearch ? "Aucun résultat"
        : string.IsNullOrWhiteSpace(_session.SourcePath) && _session.Mounted?.Installed is null ? "Aucune source ouverte"
        : Target is null ? "Version de Windows inconnue"
        : null;

    /// <summary>Édition choisie ; sans source, le Windows installé qui est ouvert.</summary>
    private WimImageInfo? Edition => _session.SelectedEdition ?? _session.Editions.FirstOrDefault() ?? _session.Mounted?.Installed?.ToImageInfo();

    private UpdateTarget? Target => Edition is { } edition && UpdateTarget.From(edition) is { } target ? target with { Chosen = UpdateChoice.Parse(Build) } : null;

    private string WorkspaceRoot => IntegrationPaths.FromSession(_session).WorkspaceRoot;

    /// <summary>La page est affichée.</summary>
    internal void Activate()
    {
        _isActive = true;
        Reload();
    }

    internal void Deactivate()
    {
        _isActive = false;
        if (IsLoading)
        {
            _reading.Cancel();
            _shown = null;
            IsLoading = false;
        }
    }

    /// <summary>Relit le preset.</summary>
    internal void Reload()
    {
        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(IncludePreviews));
        OnPropertyChanged(nameof(Build));
        foreach (var kind in Kinds)
        {
            kind.Reload();
        }

        Folder.Reload();
        _files = PresetUpdateFiles.NamesOnly;
        MarkPreset();
        EnsureShown();
    }

    /// <summary>La source ou l'édition a changé.</summary>
    internal void SourceChanged()
    {
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(SupportText));
        OnPropertyChanged(nameof(SupportAdvice));
        EnsureShown();
    }

    /// <summary>Signale les lignes déjà dans le preset.</summary>
    internal void MarkPreset()
    {
        foreach (var row in Rows)
        {
            row.IsInPreset = IsInPreset(row);
        }

        // Le contenu d'un dossier du preset se lit hors du fil de l'interface.
        if (Rows.Count > 0 && !_files.Knows(_session.Preset.Updates.Packages))
        {
            _ = _packages.Start(async token =>
            {
                await ReadPackagesAsync(token);
                MarkPreset();
            });
        }
    }

    private async Task ReadPackagesAsync(CancellationToken cancellationToken)
    {
        var packages = _session.Preset.Updates.Packages.ToList();
        var paths = IntegrationPaths.FromSession(_session);
        var files = await Task.Run(() => PresetUpdateFiles.Read(packages, paths.Resolve, cancellationToken), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _files = files;
    }

    partial void OnIsSelectedChanged(bool value) => EnsureShown();

    // ----- Liste -----

    /// <summary>Affiche les mises à jour de la source, si elles ne le sont pas déjà. Une recherche affichée reste.</summary>
    private void EnsureShown()
    {
        if (_isActive && IsSelected && !IsSearch && _shown != ProposalKey())
        {
            ShowProposals(CatalogRead.Normal);
        }
    }

    private MountedImageState? SelectedMount =>
        _session.Mounted is { Installed: not null } installed ? _session.Editions.Count == 0 ? installed : null
        : _session.Mounted is { } mounted && mounted.Index == Edition?.Index
            && _session.InstallImagePath is { Length: > 0 } install && WinPath.EqualsPath(install, mounted.ImageFile) ? mounted : null;

    private string? ProposalKey() => Target is { } target
        ? string.Create(CultureInfo.InvariantCulture, $"{target.Name}|{target.Revision}|{target.Date}|{target.Chosen}|{IncludePreviews}|{_session.InstallImagePath}|{_session.SelectedEdition?.Index}|{SelectedMount?.MountDirectory}")
        : null;

    /// <summary>Cherche ; un texte vide affiche les mises à jour de la source.</summary>
    [RelayCommand]
    private Task Search()
    {
        var text = SearchText.Trim();
        return text.Length == 0 ? ShowProposals(CatalogRead.Normal) : ShowSearch(text, 1, CatalogRead.Normal);
    }

    /// <summary>Revient aux mises à jour de la source.</summary>
    [RelayCommand]
    private Task ShowSource()
    {
        SearchText = string.Empty;
        return ShowProposals(CatalogRead.Normal);
    }

    /// <summary>Interroge de nouveau le catalogue.</summary>
    [RelayCommand]
    private Task Refresh() => IsSearch && _shown is { } text ? ShowSearch(text, 1, CatalogRead.Refresh) : ShowProposals(CatalogRead.Refresh);

    [RelayCommand(CanExecute = nameof(HasMore))]
    private Task More() => IsSearch && _shown is { } text ? ShowSearch(text, _page + 1, CatalogRead.Normal) : Task.CompletedTask;

    private Task ShowProposals(CatalogRead read)
    {
        IsSearch = false;
        HasMore = false;
        _shown = ProposalKey();
        if (Target is not { } target)
        {
            _reading.Cancel();
            IsLoading = false;
            Error = null;
            Show([], null);
            return Task.CompletedTask;
        }

        return ReadAsync(async token =>
        {
            var previews = IncludePreviews;
            if (SelectedMount is { } mounted)
            {
                try
                {
                    var packages = await _session.Contents.GetCbsPackagesAsync(mounted, read == CatalogRead.Refresh, token);
                    target = target.WithInstalledPackages(packages);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // L'inventaire est facultatif. En son absence, ne jamais conclure à partir de la date.
                    token.ThrowIfCancellationRequested();
                }
            }

            var advices = await Task.Run(() => new UpdateAdvisor(_catalog).AdviseAsync(target, null, previews, read, null, token), token);
            await ReadPackagesAsync(token);
            Show(advices.Select(a => new OnlineUpdateRow(a)), target.Name + (target.Revision is { } revision ? string.Create(CultureInfo.InvariantCulture, $" · {target.Release.Build}.{revision}") : string.Empty));
            var servesMedia = Version().ServesMedia;
            foreach (var row in Rows)
            {
                // Rien n'est coché d'avance pour une image que le preset ne traite pas (WinRE), ni pour le programme d'installation d'une autre version.
                row.IsChecked = row is { Advice.State: UpdateAdviceState.Missing, IsInPreset: false }
                    && (servesMedia || row.Kind != UpdateKind.SetupDynamicUpdate)
                    && UpdateAdvisor.Targets(row.Kind, _session.Preset.BootImage) != ImageTargets.None;
            }

            Error = advices.FirstOrDefault(a => a.Error is not null)?.Error?.Message;
            _shown = Error is null ? _shown : null;
        });
    }

    private Task ShowSearch(string text, int page, CatalogRead read)
    {
        IsSearch = true;
        _shown = text;
        return ReadAsync(async token =>
        {
            var results = await Task.Run(() => _catalog.SearchAsync(text, page, read, token), token);
            token.ThrowIfCancellationRequested();
            _page = page;
            HasMore = results.HasMore;
            var known = Rows.Where(r => page > 1).Select(r => r.Update?.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rows = results.Updates.Where(u => !known.Contains(u.Id)).Select(u => new OnlineUpdateRow(u)).ToList();
            var all = page > 1 ? [.. Rows, .. rows] : rows;
            Show(all, all.Count == 0 ? null : IntegrationText.Count(all.Count, "résultat") + (HasMore ? " affichés" : string.Empty));
        });
    }

    private Task ReadAsync(Func<CancellationToken, Task> read) => _reading.Start(async token =>
    {
        IsLoading = true;
        Error = null;
        try
        {
            await read(token);
        }
        catch (UpdateCatalogException ex)
        {
            HasMore = false;
            Error = ex.Message;
            _shown = IsSearch ? _shown : null;
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    });

    private void Show(IEnumerable<OnlineUpdateRow> rows, string? summary)
    {
        var list = rows.ToList();
        foreach (var row in Rows.Except(list))
        {
            row.Follow(null);
            row.PropertyChanged -= OnRowChanged;
        }

        foreach (var row in list.Except(Rows))
        {
            row.PropertyChanged += OnRowChanged;
        }

        Rows.Clear();
        foreach (var row in list)
        {
            Rows.Add(row);
        }

        Summary = summary;
        MarkPreset();
        SyncDownloads();
        OnPropertyChanged(nameof(EmptyText));
        DownloadCommand.NotifyCanExecuteChanged();
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OnlineUpdateRow.IsChecked))
        {
            DownloadCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Ouvre la recherche affichée, ou celle d'une ligne, dans le navigateur.</summary>
    [RelayCommand]
    private void OpenCatalog(OnlineUpdateRow? row)
    {
        var address = row?.Advice?.Address
            ?? _catalog.SearchAddress(row?.Update is { } update ? row.Title?.Kb is { } kb ? $"KB{kb}" : update.Id
                : IsSearch && _shown is { } text ? text
                : Target is { } target ? UpdateAdvisor.Query(UpdateKind.Cumulative, target.Release, target.Architecture)
                : "Windows");
        try
        {
            _shell.OpenUrl(address);
        }
        catch (InvalidOperationException ex)
        {
            _dialogs.ShowError("Catalogue Microsoft", ex.Message);
        }
    }

    // ----- Téléchargement -----

    // Pendant une lecture, la liste peut encore être celle de l'édition choisie avant.
    private bool CanDownload => !IsLoading && Rows.Any(r => r is { IsChecked: true, CanCheck: true });

    /// <summary>Télécharge les lignes cochées et les ajoute au preset.</summary>
    [RelayCommand(CanExecute = nameof(CanDownload))]
    private void Download()
    {
        foreach (var row in Rows.Where(r => r is { IsChecked: true, CanCheck: true }).ToList())
        {
            if (row.Update!.IsDriver)
            {
                AddDriver(row.Update);
            }
            else if (!AddUpdate(row))
            {
                return;
            }

            row.IsChecked = false;
        }

        SyncDownloads();
    }

    private bool AddUpdate(OnlineUpdateRow row)
    {
        var target = Target;
        if (OnlineUpdateResolver.Root(Read(), new BuildRequest { SourcePath = _session.SourcePath ?? string.Empty, WorkspaceRoot = WorkspaceRoot, PresetDirectory = IntegrationPaths.FromSession(_session).PresetDirectory }) is not { } root)
        {
            _dialogs.ShowError("Dossier des mises à jour", "Le chemin du dossier est incorrect.");
            return false;
        }

        WorkspaceFolders.Prepare(root, WorkspaceRoot);

        // Le dossier d'une version sert aux constructions sans réseau : il ne contient que ce qui lui convient.
        var title = row.Title!;
        var isForTarget = target is not null && (row.Advice is not null || title.IsFor(target.Release, target.Architecture));
        var architecture = title.Architecture != ImageArchitecture.Unknown ? title.Architecture : target?.Architecture ?? ImageArchitecture.Unknown;
        var build = target?.Release.Build ?? title.Build ?? 0;
        var preset = _session.Preset;

        // Une autre édition peut être choisie pendant le téléchargement.
        var edition = Edition;
        var (editions, servesMedia) = Version();
        _downloader.Add(isForTarget ? UpdateStore.For(root, target!) : new UpdateStore(root), row.Update!, row.Kind, architecture, paths =>
        {
            if (!IsCurrent(preset, WinPath.GetDirectoryName(paths[0]) ?? paths[0]))
            {
                return;
            }

            var targets = RequestedTargets(row.Kind, row.Advice is null || servesMedia);
            if (row.Advice is not null)
            {
                targets = OnlineUpdateResolver.RemainingTargets(preset, _files, architecture, row.Kind, title.Kb, targets, Of(edition));
            }

            var packages = UpdateStore.CreatePackages(row.Kind, title.Kb, paths, build, targets, row.Advice is null ? null : editions).Where(p => p.Targets != ImageTargets.None).ToList();
            if (packages.Count > 0)
            {
                _addPackages(packages);
            }

            MarkPreset();
        });
        return true;
    }

    /// <summary>
    /// Éditions de la version affichée, quand la source en réunit plusieurs ; null = toutes. boot.wim et le programme d'installation ne sont que
    /// de l'une d'elles.
    /// </summary>
    private (IReadOnlyList<string>? Editions, bool ServesMedia) Version()
    {
        var (groups, unknown) = UpdateGroup.Of(_session.Editions);
        var index = Edition?.Index ?? 0;
        return groups.Count + unknown.Count > 1 && groups.FirstOrDefault(g => g.Indexes.Contains(index)) is { } group
            ? ([.. group.Indexes.Select(i => i.ToString(CultureInfo.InvariantCulture))], UpdateGroup.OfMedia(_session.Editions, _session.SelectedIndexes)?.Media.Indexes.Contains(index) != false)
            : (null, true);
    }

    private static (int Index, WimImageInfo? Info)? Of(WimImageInfo? edition) => edition is null ? null : (edition.Index, edition);

    private void AddDriver(CatalogUpdate update)
    {
        var folder = OnlineUpdateDownloader.DriverFolder(WorkspaceRoot, update);
        var preset = _session.Preset;
        WorkspaceFolders.Prepare(folder, WorkspaceRoot);
        _downloader.AddDriver(update, folder, () =>
        {
            if (!IsCurrent(preset, folder))
            {
                return;
            }

            if (!_session.Preset.Drivers.Sources.Any(s => s is not null && WinPath.EqualsPath(s.Path, folder)))
            {
                _session.Preset.Drivers.Sources.Add(new DriverSource
                {
                    Path = folder,
                    Label = update.Title,
                    Targets = update.IsNetworkDriver ? ImageTargets.Install | ImageTargets.Boot : ImageTargets.Install,
                });
                _session.MarkDirty();
                _log.Success($"Pilote ajouté : {update.Title}.");
            }

            MarkPreset();
        });
    }

    /// <summary>Un autre preset a pu être ouvert pendant le téléchargement : il ne reçoit rien.</summary>
    private bool IsCurrent(Preset preset, string folder)
    {
        if (ReferenceEquals(preset, _session.Preset))
        {
            return true;
        }

        _log.Warning($"Le preset a changé : fichiers téléchargés sans être ajoutés ({folder}).");
        return false;
    }

    [RelayCommand]
    private void Pause(DownloadItem? item)
    {
        if (item is not null)
        {
            _downloader.Queue.Pause(item);
        }
    }

    [RelayCommand]
    private void Resume(DownloadItem? item)
    {
        if (item is not null)
        {
            _downloader.Queue.Resume(item);
        }
    }

    [RelayCommand]
    private void CancelDownload(DownloadItem? item)
    {
        if (item is not null)
        {
            _downloader.Queue.Cancel(item);
        }
    }

    private void OnQueueChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncDownloads();

    private void SyncDownloads()
    {
        var items = _downloader.Queue.Items.Where(i => i.Job is OnlineDownload).ToList();
        foreach (var gone in Downloads.Except(items).ToList())
        {
            Downloads.Remove(gone);
        }

        foreach (var added in items.Except(Downloads).ToList())
        {
            Downloads.Add(added);
        }

        foreach (var row in Rows)
        {
            row.Follow(items.FirstOrDefault(i => ((OnlineDownload)i.Job!).Update.Id == row.Update?.Id));
        }
    }

    // ----- Preset -----

    private OnlineKindOption Option(UpdateKind kind, string label) => new(kind, label, Read, Edit);

    private OnlineUpdateOptions Read() => _session.Preset.Updates.Online ?? Defaults;

    private void Edit(Action<OnlineUpdateOptions> change)
    {
        change(_session.Preset.Updates.Online ??= new OnlineUpdateOptions());
        _session.MarkDirty();
    }

    private ImageTargets RequestedTargets(UpdateKind kind, bool servesMedia)
    {
        var targets = UpdateAdvisor.Targets(kind, _session.Preset.BootImage);
        targets = servesMedia ? targets : targets & ~ImageTargets.Boot;
        return targets == ImageTargets.None ? UpdateClassifier.ApplicableTargets(kind) : targets;
    }

    private bool IsInPreset(OnlineUpdateRow row)
    {
        if (row.Update is not { } update)
        {
            return false;
        }

        if (update.IsDriver)
        {
            var folder = OnlineUpdateDownloader.DriverFolder(WorkspaceRoot, update);
            return _session.Preset.Drivers.Sources.Any(s => s is not null && WinPath.EqualsPath(s.Path, folder));
        }

        if (row.Title?.Kb is not { } kb)
        {
            return false;
        }

        return row.Advice is not null && Target is { } target
            ? OnlineUpdateResolver.RemainingTargets(_session.Preset, _files, target.Architecture, row.Kind, kb, RequestedTargets(row.Kind, Version().ServesMedia), Of(Edition)) == ImageTargets.None
            : _session.Preset.Updates.Packages.Any(p => p is { Enabled: true } && UpdateStore.IsFileOf(p.Path, kb));
    }
}
