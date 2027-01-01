using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.Core.Dism;
using Ntlike.Core.Dism.Parsing;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Source;

/// <summary>Édition à monter pour consultation.</summary>
/// <param name="ImageFile">Fichier WIM, ESD ou premier fichier SWM.</param>
/// <param name="Kind">Nature du fichier (<see cref="SourceKind.Wim"/>, <see cref="SourceKind.Esd"/> ou <see cref="SourceKind.Swm"/>).</param>
/// <param name="Edition">Édition (index et informations).</param>
/// <param name="ReadOnly">Montage en lecture seule (toujours vrai pour une image exportée).</param>
public sealed record BrowseRequest(string ImageFile, SourceKind Kind, WimImageInfo Edition, bool ReadOnly = true);

/// <summary>État d'un montage trouvé sur la machine et non utilisé par NTLike en ce moment.</summary>
public enum LeftoverKind
{
    /// <summary>Statut non reconnu.</summary>
    Unknown,

    /// <summary>Montage sain : il peut être repris ou démonté.</summary>
    Mounted,

    /// <summary>À remonter (<c>/Remount-Image</c>), par exemple après un redémarrage de Windows.</summary>
    NeedsRemount,

    /// <summary>Montage endommagé : seul le nettoyage est possible.</summary>
    Invalid,

    /// <summary>Dossier de montage rempli que DISM ne connaît plus.</summary>
    OrphanFolder,
}

/// <summary>Montage laissé par une session précédente, par un plan interrompu ou par un autre programme.</summary>
public sealed record LeftoverMount
{
    public required string MountDirectory { get; init; }

    public required LeftoverKind Kind { get; init; }

    /// <summary>Fichier image monté (vide pour <see cref="LeftoverKind.OrphanFolder"/>).</summary>
    public string ImageFile { get; init; } = string.Empty;

    public int Index { get; init; }

    public bool ReadWrite { get; init; }

    /// <summary>Vrai si le dossier appartient à l'espace de travail de NTLike.</summary>
    public bool IsInWorkspace { get; init; }

    /// <summary>Vrai s'il s'agit d'un dossier de consultation (<c>Mount\Browse</c>) : le montage peut être repris tel quel.</summary>
    public bool IsBrowseFolder { get; init; }
}

/// <summary>
/// Montage d'une édition pour la consultation, dans <c>&lt;espace de travail&gt;\Mount\Browse</c> (distinct des dossiers utilisés par
/// l'application du plan). Les images ESD et SWM, que DISM ne sait pas monter, sont d'abord exportées dans un WIM temporaire.
/// </summary>
/// <remarks>
/// Le service met à jour <see cref="ProjectSession.Mounted"/> et envoie <see cref="ImageContentsChanged"/>. À la fermeture de
/// l'application, il démonte l'image sans enregistrer (après confirmation si elle est modifiable) et, ensuite seulement, éjecte les ISO (une
/// édition montée depuis un ISO garde des fichiers ouverts sur son volume).
/// </remarks>
public sealed class ImageBrowseService
{
    /// <summary>Nom du dossier de consultation ; <c>Browse2</c>… sont utilisés si un reste de montage l'occupe.</summary>
    public const string BrowseFolderName = "Browse";

    private const int MaxBrowseFolders = 9;

    private readonly ProjectSession _session;
    private readonly IDismService _dism;
    private readonly IFileSystem _fileSystem;
    private readonly IHostEnvironment _host;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private readonly IMessenger _messenger;
    private readonly ActivityLog _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IInstalledHost _installed;
    private readonly BusyService _busy;
    private string? _temporaryImage;
    private OpenedDisk? _attachedDisk;

    public ImageBrowseService(
        ProjectSession session,
        IDismService dism,
        IFileSystem fileSystem,
        IHostEnvironment host,
        IDialogService dialogs,
        IUiDispatcher dispatcher,
        IMessenger messenger,
        ActivityLog log,
        AppLifetime lifetime,
        IsoMountService isoMounts,
        IInstalledHost installed,
        BusyService busy)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        ArgumentNullException.ThrowIfNull(isoMounts);
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _dism = dism ?? throw new ArgumentNullException(nameof(dism));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _messenger = messenger ?? throw new ArgumentNullException(nameof(messenger));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _installed = installed ?? throw new ArgumentNullException(nameof(installed));
        _busy = busy ?? throw new ArgumentNullException(nameof(busy));

        _session.PropertyChanged += OnSessionPropertyChanged;

        // Ordre voulu : l'image d'abord, puis l'ISO dont elle peut provenir.
        lifetime.AddCloseGuard(ConfirmClose);
        lifetime.AddShutdownTask("Démontage de l'image consultée", ShutdownAsync);
        lifetime.AddShutdownTask("Éjection des ISO", isoMounts.DismountAllAsync);
    }

    /// <summary>Dossier de consultation habituel.</summary>
    public string BrowseDirectory => WinPath.Combine(Layout.MountDirectory, BrowseFolderName);

    /// <summary>Dossier des WIM temporaires exportés pour la consultation.</summary>
    public string TemporaryDirectory => WinPath.Combine(Layout.TempDirectory, BrowseFolderName);

    /// <summary>Vrai si l'image consultée est un WIM temporaire (édition exportée d'un ESD ou d'un SWM).</summary>
    public bool IsTemporaryImage => _temporaryImage is not null;

    /// <summary>Montages trouvés par la dernière recherche (<see cref="FindLeftoversAsync"/>) ; null tant qu'aucune n'a abouti.</summary>
    public IReadOnlyList<LeftoverMount>? Leftovers { get; private set; }

    /// <summary><see cref="Leftovers"/> a été mis à jour (levé sur le fil de l'interface).</summary>
    public event EventHandler? LeftoversChanged;

    private WorkspaceLayout Layout =>
        new(string.IsNullOrWhiteSpace(_session.Settings.WorkspaceRoot) ? new AppSettings().WorkspaceRoot : _session.Settings.WorkspaceRoot);

    /// <summary>Vrai si DISM ne sait pas monter ce type d'image : l'édition doit d'abord être exportée dans un WIM.</summary>
    public static bool RequiresExport(SourceKind kind) => kind is SourceKind.Esd or SourceKind.Swm;

    /// <summary>
    /// Monte l'édition et met la session à jour. Un montage sain de la même édition, laissé par une session précédente, est
    /// repris tel quel. L'export d'un ESD ou d'un SWM peut être annulé ; le montage lui-même va toujours à son terme.
    /// </summary>
    /// <exception cref="SourceOperationException">Machine sans DISM, ou aucun dossier de consultation libre.</exception>
    /// <exception cref="InvalidOperationException">Une image est déjà montée.</exception>
    /// <exception cref="DismException">Échec de l'export ou du montage ; rien ne reste monté.</exception>
    public async Task<MountedImageState> MountAsync(BrowseRequest request, IProgress<SourceProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        HostRequirements.Demand(_host, "Montage de l'édition");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_session.Mounted is not null)
            {
                throw new InvalidOperationException("Une édition est déjà montée : démontez-la d'abord.");
            }

            progress?.Report(new SourceProgress("Vérification des montages existants…"));
            var mounted = await _dism.GetMountedImagesAsync(cancellationToken).ConfigureAwait(false);
            var export = RequiresExport(request.Kind);
            var readOnly = export || request.ReadOnly;
            if (!export && FindReusable(mounted, request, readOnly) is { } existing)
            {
                var resumed = await IdentifyAsync(new MountedImageState(request.ImageFile, request.Edition.Index, existing.MountDir, readOnly, request.Edition)).ConfigureAwait(false);
                await SetMountedAsync(resumed, temporaryImage: null).ConfigureAwait(false);
                return resumed;
            }

            var directory = ChooseBrowseDirectory(mounted);
            _fileSystem.CreateDirectory(directory);
            var imageFile = request.ImageFile;
            var index = request.Edition.Index;
            string? temporary = null;
            try
            {
                if (export)
                {
                    temporary = await ExportAsync(request, progress, cancellationToken).ConfigureAwait(false);
                    imageFile = temporary;
                    index = 1;
                }

                cancellationToken.ThrowIfCancellationRequested();
                var message = $"Montage de « {request.Edition.Name} »…";
                progress?.Report(new SourceProgress(message, CanCancel: false));
                await _dism.MountAsync(imageFile, index, directory, readOnly, Percent(progress, message, canCancel: false), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                DeleteQuietly(temporary);
                throw;
            }

            var state = await IdentifyAsync(new MountedImageState(imageFile, index, directory, readOnly, request.Edition)).ConfigureAwait(false);
            await SetMountedAsync(state, temporary).ConfigureAwait(false);
            return state;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Ouvre un Windows installé, en lecture : les pages de l'image le montrent. Rien n'y est modifié.</summary>
    /// <param name="target">Volume ou disque virtuel ; null = cet ordinateur.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="InstalledHostException">Pas de Windows à cet endroit.</exception>
    /// <exception cref="InvalidOperationException">Une image est déjà montée.</exception>
    public async Task<MountedImageState> OpenInstalledAsync(string? target, CancellationToken cancellationToken = default)
    {
        HostRequirements.Demand(_host, "Lecture du Windows installé");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_session.Mounted is not null)
            {
                throw new InvalidOperationException("Une image est déjà montée : démontez-la d'abord.");
            }

            var (windows, disk) = await _installed.OpenAsync(target, Layout, cancellationToken).ConfigureAwait(false);
            var state = new MountedImageState(disk?.Path ?? windows.Root, 1, windows.Root, ReadOnly: true, windows.ToImageInfo()) { Installed = windows };
            await SetMountedAsync(state, temporaryImage: null).ConfigureAwait(false);
            _attachedDisk = disk;
            return state;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Disque virtuel du Windows installé ouvert ; null sans disque attaché par NTLike.</summary>
    public OpenedDisk? InstalledDisk => _attachedDisk;

    /// <summary>
    /// Ouvre le disque du Windows installé en écriture le temps de le modifier, ou de nouveau en lecture. Un disque qui ne revient pas ferme ce
    /// Windows.
    /// </summary>
    /// <exception cref="InstalledHostException">Disque ou lettre pris entre-temps.</exception>
    public async Task ReopenInstalledAsync(bool write, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_attachedDisk is not { } disk)
            {
                return;
            }

            _attachedDisk = null;
            try
            {
                _attachedDisk = await _installed.ReopenAsync(disk, write, Layout, CancellationToken.None).ConfigureAwait(false);
            }
            catch (InstalledHostException)
            {
                await SetMountedAsync(null, temporaryImage: null).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Démonte l'image consultée. En cas d'échec, l'état réel est relu : si DISM ne connaît plus le montage ou le juge
    /// endommagé, la session est libérée et le montage apparaît parmi ceux à nettoyer.
    /// </summary>
    /// <param name="commit">Vrai pour enregistrer les modifications dans le fichier image (irréversible).</param>
    /// <param name="progress">Avancement.</param>
    /// <param name="cancellationToken">Vérifié avant le démontage, qui n'est jamais interrompu.</param>
    /// <exception cref="DismException">DISM n'a pas pu démonter l'image (souvent un fichier encore ouvert).</exception>
    public async Task UnmountAsync(bool commit = false, IProgress<SourceProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_session.Mounted is not { } mounted)
            {
                return;
            }

            if (mounted.Installed is not null)
            {
                await SetMountedAsync(null, temporaryImage: null).ConfigureAwait(false);
                if (_attachedDisk is { } disk)
                {
                    _attachedDisk = null;
                    await _installed.CloseAsync(disk, Layout).ConfigureAwait(false);
                }

                return;
            }

            if (commit && mounted.ReadOnly)
            {
                throw new InvalidOperationException("L'image est montée en lecture seule : aucune modification ne peut être enregistrée.");
            }

            var message = commit ? "Enregistrement des modifications et démontage…" : "Démontage de l'image…";
            progress?.Report(new SourceProgress(message, CanCancel: false));
            try
            {
                await _dism.UnmountAsync(mounted.MountDirectory, commit, Percent(progress, message, canCancel: false), cancellationToken).ConfigureAwait(false);
            }
            catch (DismException)
            {
                if (!await IsHealthyAsync(mounted.MountDirectory).ConfigureAwait(false))
                {
                    await SetMountedAsync(null, temporaryImage: null).ConfigureAwait(false);
                }

                throw;
            }

            var temporary = _temporaryImage;
            await SetMountedAsync(null, temporaryImage: null).ConfigureAwait(false);
            DeleteQuietly(temporary);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Cherche les montages laissés de côté : images connues de DISM autres que celle de la session, et dossiers de montage de
    /// l'espace de travail encore remplis. Les WIM temporaires qui ne servent plus sont supprimés au passage.
    /// </summary>
    /// <returns>Liste vide si la machine ne permet pas d'utiliser DISM.</returns>
    /// <exception cref="DismException">DISM n'a pas pu lister les montages.</exception>
    public async Task<IReadOnlyList<LeftoverMount>> FindLeftoversAsync(CancellationToken cancellationToken = default)
    {
        if (HostRequirements.ExplainMissing(_host) is not null)
        {
            return [];
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var mounted = await _dism.GetMountedImagesAsync(cancellationToken).ConfigureAwait(false);
            var current = _session.Mounted?.MountDirectory;
            var result = mounted
                .Where(m => !WinPath.EqualsPath(m.MountDir, current))
                .Select(ToLeftover)
                .ToList();
            foreach (var folder in KnownMountFolders())
            {
                if (WinPath.EqualsPath(folder, current) || mounted.Any(m => WinPath.EqualsPath(m.MountDir, folder)) || !ContainsWindows(folder))
                {
                    continue;
                }

                result.Add(new LeftoverMount
                {
                    MountDirectory = folder,
                    Kind = LeftoverKind.OrphanFolder,
                    IsInWorkspace = true,
                    IsBrowseFolder = IsBrowseFolder(folder),
                });
            }

            DeleteUnusedTemporaryImages(mounted);
            await _dispatcher.InvokeAsync(() =>
            {
                Leftovers = result;
                LeftoversChanged?.Invoke(this, EventArgs.Empty);
            }).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Reprend un montage de consultation laissé par une session précédente ; un montage à remonter l'est d'abord.
    /// </summary>
    /// <exception cref="DismException">DISM n'a pas pu remonter l'image.</exception>
    public async Task<MountedImageState> ResumeAsync(LeftoverMount leftover, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(leftover);
        HostRequirements.Demand(_host, "Reprise du montage");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_session.Mounted is not null)
            {
                throw new InvalidOperationException("Une édition est déjà montée : démontez-la d'abord.");
            }

            if (leftover.Kind != LeftoverKind.Mounted)
            {
                await _dism.RemountAsync(leftover.MountDirectory, cancellationToken).ConfigureAwait(false);
            }

            var info = await DescribeEditionAsync(leftover, cancellationToken).ConfigureAwait(false);
            var state = await IdentifyAsync(new MountedImageState(leftover.ImageFile, leftover.Index, leftover.MountDirectory, !leftover.ReadWrite, info)).ConfigureAwait(false);
            await SetMountedAsync(state, IsTemporaryFile(leftover.ImageFile) ? leftover.ImageFile : null).ConfigureAwait(false);
            return state;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Remonte une image (<c>/Remount-Image</c>) sans la prendre en consultation : nécessaire avant de pouvoir enregistrer ou
    /// abandonner proprement les modifications d'un plan interrompu.
    /// </summary>
    public async Task RemountAsync(LeftoverMount leftover, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(leftover);
        HostRequirements.Demand(_host, "Remontage de l'image");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _dism.RemountAsync(leftover.MountDirectory, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Supprime un montage laissé de côté : démontage sans enregistrer, puis nettoyage des points de montage si DISM le juge
    /// endommagé ; un dossier orphelin est nettoyé puis supprimé.
    /// </summary>
    /// <exception cref="DismException">DISM n'a pas pu démonter l'image.</exception>
    /// <exception cref="SourceOperationException">Le dossier orphelin n'a pas pu être supprimé.</exception>
    public async Task DiscardAsync(LeftoverMount leftover, IProgress<SourceProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(leftover);
        HostRequirements.Demand(_host, "Nettoyage du montage");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (leftover.Kind == LeftoverKind.OrphanFolder)
            {
                progress?.Report(new SourceProgress("Nettoyage des points de montage…", CanCancel: false));
                await _dism.CleanupMountpointsAsync(cancellationToken).ConfigureAwait(false);
                progress?.Report(new SourceProgress($"Suppression de {leftover.MountDirectory}…", CanCancel: false));
                await Task.Run(() => DeleteFolder(leftover.MountDirectory), CancellationToken.None).ConfigureAwait(false);
                return;
            }

            const string Message = "Démontage sans enregistrer…";
            progress?.Report(new SourceProgress(Message, CanCancel: false));
            try
            {
                await _dism.UnmountAsync(leftover.MountDirectory, commit: false, Percent(progress, Message, canCancel: false), cancellationToken).ConfigureAwait(false);
            }
            catch (DismException) when (leftover.Kind is LeftoverKind.Invalid or LeftoverKind.Unknown)
            {
                // Un montage endommagé refuse souvent /Unmount-Image : /Cleanup-Mountpoints libère ses ressources.
                progress?.Report(new SourceProgress("Nettoyage des points de montage…", CanCancel: false));
                await _dism.CleanupMountpointsAsync(CancellationToken.None).ConfigureAwait(false);
            }

            if (IsTemporaryFile(leftover.ImageFile))
            {
                DeleteQuietly(leftover.ImageFile);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Libère les ressources des montages endommagés de toute la machine (<c>/Cleanup-Mountpoints</c>) ; sans effet sur les
    /// images montées correctement ni sur celles qui peuvent être remontées.
    /// </summary>
    public async Task CleanupAsync(CancellationToken cancellationToken = default)
    {
        HostRequirements.Demand(_host, "Nettoyage des points de montage");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _dism.CleanupMountpointsAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Garde de fermeture : une image montée en lecture-écriture va être démontée sans enregistrer.</summary>
    public bool ConfirmClose() =>
        _session.Mounted is not { ReadOnly: false } mounted
        || _dialogs.Confirm(
            "Quitter",
            $"Quitter NTLike ?\nLes modifications faites dans {mounted.MountDirectory} seront perdues.",
            isDanger: true);

    /// <summary>Démontage à la fermeture : il peut durer deux minutes, et la barre d'état en montre l'avancement.</summary>
    private Task ShutdownAsync(CancellationToken cancellationToken) =>
        UnmountAsync(commit: false, new ImmediateProgress<SourceProgress>(p => _busy.Report(p.Percent, p.Message)), cancellationToken);

    private async Task<string> ExportAsync(BrowseRequest request, IProgress<SourceProgress>? progress, CancellationToken cancellationToken)
    {
        _fileSystem.CreateDirectory(TemporaryDirectory);
        var name = string.Create(
            CultureInfo.InvariantCulture,
            $"{WinPath.GetFileNameWithoutExtension(request.ImageFile)}-{request.Edition.Index}-{DateTime.Now:yyyyMMddHHmmss}.wim");
        var destination = WinPath.Combine(TemporaryDirectory, name);

        // Compression rapide : le fichier ne sert qu'à la consultation et il est supprimé au démontage.
        var arguments = request.Kind == SourceKind.Swm
            ? DismArgs.ExportImageFromSwm(request.ImageFile, SourceClassifier.SplitPattern(request.ImageFile), request.Edition.Index, destination, CompressionKind.Fast)
            : DismArgs.ExportImage(request.ImageFile, request.Edition.Index, destination, CompressionKind.Fast, checkIntegrity: false);
        var message = $"Export de « {request.Edition.Name} » vers un WIM temporaire…";
        progress?.Report(new SourceProgress(message));
        try
        {
            await _dism.RunAsync(arguments, Percent(progress, message, canCancel: true), output: null, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            DeleteQuietly(destination);
            throw;
        }

        return destination;
    }

    private MountedImageInfo? FindReusable(IReadOnlyList<MountedImageInfo> mounted, BrowseRequest request, bool readOnly) =>
        mounted.FirstOrDefault(m => m.GetStatus() == MountStatus.Ok
            && m.Index == request.Edition.Index
            && m.ReadWrite != readOnly
            && WinPath.EqualsPath(m.ImageFile, request.ImageFile)
            && IsBrowseFolder(m.MountDir));

    /// <summary>Premier dossier de consultation libre : ni monté, ni occupé par les restes d'un montage.</summary>
    private string ChooseBrowseDirectory(IReadOnlyList<MountedImageInfo> mounted)
    {
        foreach (var folder in BrowseFolders())
        {
            if (!mounted.Any(m => WinPath.EqualsPath(m.MountDir, folder)) && !IsOccupied(folder))
            {
                return folder;
            }
        }

        throw new SourceOperationException(
            $"Tous les dossiers de montage sont occupés ({BrowseDirectory}, …).",
            "Nettoyez les anciens montages sur la page « Espace de travail ».");
    }

    private IEnumerable<string> BrowseFolders()
    {
        yield return BrowseDirectory;
        for (var i = 2; i <= MaxBrowseFolders; i++)
        {
            yield return BrowseDirectory + i.ToString(CultureInfo.InvariantCulture);
        }
    }

    private IEnumerable<string> KnownMountFolders()
    {
        var layout = Layout;
        return Enum.GetValues<ImageTargetKind>()
            .Select(layout.MountDirectoryFor)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Concat(BrowseFolders());
    }

    private bool ContainsWindows(string folder) => _fileSystem.DirectoryExists(WinPath.Combine(folder, "Windows"));

    private bool IsOccupied(string folder) =>
        _fileSystem.DirectoryExists(folder)
        && (ContainsWindows(folder)
            || _fileSystem.DirectoryExists(WinPath.Combine(folder, "Users"))
            || _fileSystem.EnumerateFiles(folder, "*", recurse: false).Any());

    private bool IsBrowseFolder(string directory) =>
        WinPath.GetDirectoryName(directory) is { } parent
        && WinPath.EqualsPath(parent, Layout.MountDirectory)
        && WinPath.GetFileName(directory).StartsWith(BrowseFolderName, StringComparison.OrdinalIgnoreCase);

    private bool IsTemporaryFile(string imageFile) =>
        imageFile.Length > 0 && WinPath.GetDirectoryName(imageFile) is { } parent && WinPath.EqualsPath(parent, TemporaryDirectory);

    private LeftoverMount ToLeftover(MountedImageInfo image) => new()
    {
        MountDirectory = image.MountDir,
        ImageFile = image.ImageFile,
        Index = image.Index,
        ReadWrite = image.ReadWrite,
        Kind = image.GetStatus() switch
        {
            MountStatus.Ok => LeftoverKind.Mounted,
            MountStatus.NeedsRemount => LeftoverKind.NeedsRemount,
            MountStatus.Invalid => LeftoverKind.Invalid,
            _ => LeftoverKind.Unknown,
        },
        IsInWorkspace = WinPath.IsUnder(image.MountDir, Layout.Root),
        IsBrowseFolder = IsBrowseFolder(image.MountDir),
    };

    private async Task<WimImageInfo?> DescribeEditionAsync(LeftoverMount leftover, CancellationToken cancellationToken)
    {
        if (WinPath.EqualsPath(leftover.ImageFile, _session.InstallImagePath)
            && _session.Editions.FirstOrDefault(e => e.Index == leftover.Index) is { } known)
        {
            return known;
        }

        try
        {
            return await _dism.GetImageInfoAsync(leftover.ImageFile, leftover.Index, cancellationToken).ConfigureAwait(false);
        }
        catch (DismException ex)
        {
            _log.Warning($"Édition montée non identifiée ({leftover.ImageFile}, index {leftover.Index}) : {SourceErrors.DescribeForLog(ex)}");
            return null;
        }
    }

    private async Task<bool> IsHealthyAsync(string mountDirectory)
    {
        try
        {
            var mounted = await _dism.GetMountedImagesAsync(CancellationToken.None).ConfigureAwait(false);
            return mounted.Any(m => WinPath.EqualsPath(m.MountDir, mountDirectory) && m.GetStatus() == MountStatus.Ok);
        }
        catch (DismException)
        {
            // État inconnu : l'image reste affichée comme montée, l'utilisateur peut réessayer.
            return true;
        }
    }

    /// <summary>
    /// Une autre page peut démonter elle-même l'image consultée (« Appliquer » le propose avant de lancer un plan) : le WIM
    /// temporaire dont elle provenait ne sert alors plus à rien.
    /// </summary>
    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectSession.Mounted)
            && _temporaryImage is { } temporary
            && !WinPath.EqualsPath(_session.Mounted?.ImageFile, temporary))
        {
            _temporaryImage = null;
            DeleteQuietly(temporary);
        }
    }

    /// <summary>Lit dans le registre de l'image la version que son fichier ne dit pas (2004 à 22H2), et la donne à l'édition de la source.</summary>
    private async Task<MountedImageState> IdentifyAsync(MountedImageState state)
    {
        if (state.Info is not { } info || WindowsReleases.Of(info) is not { Candidates.Count: > 0 })
        {
            return state;
        }

        var known = info.WithInstalledBuild(await _session.Contents.ReadBuildAsync(state.MountDirectory).ConfigureAwait(false));
        await _dispatcher.InvokeAsync(() =>
        {
            if (_session.Editions.Any(e => ReferenceEquals(e, info) || (e.Index == state.Index && WinPath.EqualsPath(_session.InstallImagePath, state.ImageFile))))
            {
                _session.ReplaceEdition(known);
            }
        }).ConfigureAwait(false);
        return state with { Info = known };
    }

    private Task SetMountedAsync(MountedImageState? state, string? temporaryImage) => _dispatcher.InvokeAsync(() =>
    {
        _temporaryImage = temporaryImage;
        _session.Mounted = state;
        _messenger.Send(new ImageContentsChanged());
    });

    private void DeleteFolder(string folder)
    {
        try
        {
            _fileSystem.Delete(folder, recurse: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SourceOperationException(
                $"Le dossier {folder} n'a pas pu être supprimé : {ex.Message}",
                "Fermez les fenêtres ouvertes dans ce dossier, ou redémarrez Windows.",
                ex);
        }
    }

    private void DeleteUnusedTemporaryImages(IReadOnlyList<MountedImageInfo> mounted)
    {
        foreach (var file in _fileSystem.EnumerateFiles(TemporaryDirectory, "*.wim", recurse: false).ToList())
        {
            if (WinPath.EqualsPath(file, _temporaryImage) || mounted.Any(m => WinPath.EqualsPath(m.ImageFile, file)))
            {
                continue;
            }

            if (DeleteQuietly(file))
            {
                _log.Info($"WIM temporaire inutilisé supprimé : {file}");
            }
        }
    }

    private bool DeleteQuietly(string? file)
    {
        if (string.IsNullOrEmpty(file))
        {
            return false;
        }

        try
        {
            if (!_fileSystem.FileExists(file))
            {
                return false;
            }

            _fileSystem.Delete(file, recurse: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning($"Le fichier temporaire {file} n'a pas pu être supprimé : {ex.Message}");
            return false;
        }
    }

    private static ImmediateProgress<double>? Percent(IProgress<SourceProgress>? progress, string message, bool canCancel) =>
        progress is null ? null : new ImmediateProgress<double>(percent => progress.Report(new SourceProgress(message, percent, canCancel)));
}
