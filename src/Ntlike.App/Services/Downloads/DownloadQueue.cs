using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Source;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Execution;

namespace Ntlike.App.Services.Downloads;

/// <summary>Téléchargement en cours, pour la barre d'état.</summary>
public interface IDownloadStatus : INotifyPropertyChanged
{
    /// <summary>Un téléchargement ou une préparation est en cours.</summary>
    bool IsActive { get; }

    /// <summary>Image en cours (ex. « Windows 11 25H2 ») ; null sinon.</summary>
    string? Name { get; }

    /// <summary>Pourcentage (0 à 100) ; null s'il est inconnu ou si rien n'est en cours.</summary>
    double? Percent { get; }

    /// <summary>Texte prêt à afficher (ex. « Windows 11 25H2 · 43 % ») ; null si rien n'est en cours.</summary>
    string? Text { get; }

    /// <summary>Téléchargements en attente, en pause ou en échec.</summary>
    int PendingCount { get; }
}

/// <summary>
/// File des téléchargements : un seul à la fois, indépendante des pages, mise en pause à la fermeture et retrouvée au démarrage
/// suivant. Ses membres s'appellent sur le fil de l'interface.
/// </summary>
public sealed partial class DownloadQueue : ObservableObject, IDownloadStatus
{
    private readonly ImageDownloader _downloader;
    private readonly AppSettings _settings;
    private readonly IUiDispatcher _dispatcher;
    private readonly ActivityLog _log;
    private readonly IHostEnvironment _host;
    private readonly ISleepBlocker _sleep;

    private DownloadItem? _current;
    private CancellationTokenSource? _cancellation;
    private Task _running = Task.CompletedTask;
    private bool _abandonCurrent;
    private bool _isClosing;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private string? _name;

    [ObservableProperty]
    private double? _percent;

    [ObservableProperty]
    private string? _text;

    [ObservableProperty]
    private int _pendingCount;

    public DownloadQueue(
        ImageDownloader downloader,
        AppSettings settings,
        IUiDispatcher dispatcher,
        ActivityLog log,
        IHostEnvironment host,
        ISleepBlocker sleep,
        AppLifetime lifetime)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _sleep = sleep ?? throw new ArgumentNullException(nameof(sleep));
        lifetime.AddShutdownTask("Téléchargements", CloseAsync);
    }

    /// <summary>L'image d'un téléchargement est prête, ou la bibliothèque a changé.</summary>
    public event EventHandler? LibraryChanged;

    /// <summary>Une image vient d'être téléchargée et peut servir de source.</summary>
    public event EventHandler<LibraryItem>? ImageReady;

    /// <summary>Une image ne peut pas être reprise sans son empreinte.</summary>
    public event EventHandler<DownloadItem>? ChecksumNeeded;

    /// <summary>Téléchargements en cours, en attente, en pause ou en échec.</summary>
    public ObservableCollection<DownloadItem> Items { get; } = new();

    /// <summary>Dossier des images.</summary>
    public string Folder => string.IsNullOrWhiteSpace(_settings.ImagesFolder) ? Path.Combine(WorkspaceRoot, "Images") : _settings.ImagesFolder;

    /// <summary>Bibliothèque du dossier actuel.</summary>
    public ImageLibrary Library => new(Folder);

    /// <summary>Raison qui empêche la préparation d'un fichier <c>.esd</c> sur ce poste ; null si elle est possible.</summary>
    public string? PreparationBlocker =>
        !_host.IsWindows ? "La préparation demande Windows."
        : !_host.IsElevated ? "La préparation demande de relancer NTLike en administrateur."
        : null;

    /// <summary>Télécharge une image du catalogue.</summary>
    /// <exception cref="DownloadException">Image inutilisable ou dossier inaccessible.</exception>
    public DownloadItem Add(DownloadableImage image) => Enqueue(Library, library => library.Add(image));

    /// <summary>Télécharge un fichier d'une distribution Linux.</summary>
    /// <exception cref="DownloadException">Fichier inutilisable ou dossier inaccessible.</exception>
    public DownloadItem Add(LinuxDownload file) => Enqueue(Library, library => library.Add(file));

    /// <summary>Télécharge ou copie une adresse personnelle.</summary>
    /// <exception cref="DownloadException">Adresse refusée ou dossier inaccessible.</exception>
    public DownloadItem Add(string address, string? sha256, bool allowInsecure)
    {
        ArgumentNullException.ThrowIfNull(address);
        var source = address.Trim().Trim('"');
        var hash = string.IsNullOrWhiteSpace(sha256) ? null : sha256.Trim();
        if (hash is not null && Items.FirstOrDefault(i => i is { NeedsChecksum: true, HasFailed: true } && i.Library?.Folder == Folder && i.Entry.Address == source) is { } failed
            && FileDownloader.Check(new DownloadRequest { Address = source, Destination = string.Empty, Checksum = hash, AllowInsecure = allowInsecure }) is null)
        {
            // L'empreinte demandée est fournie : ce téléchargement remplace celui qui a échoué.
            Cancel(failed);
        }

        return Enqueue(Library, library => library.Add(address, hash, allowInsecure));
    }

    /// <summary>Donne un lien renouvelé au téléchargement inachevé du même fichier ; <see cref="Add(string, string?, bool)"/> le reprend ensuite.</summary>
    public Task RenewAsync(string address, string? sha256, bool allowInsecure)
    {
        var library = Library;
        var running = _current is { Library: { } current } item && current.Folder == library.Folder ? item.Entry.Name : null;
        return Task.Run(() => _downloader.RenewAsync(library, address, sha256, allowInsecure, e => e.Name.Equals(running, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Prépare un fichier <c>.esd</c> déjà téléchargé.</summary>
    public DownloadItem Prepare(LibraryEntry entry) => Enqueue(Library, _ => entry);

    /// <summary>Ajoute un téléchargement qui n'est pas une image de la bibliothèque.</summary>
    public DownloadItem Add(DownloadJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (Items.FirstOrDefault(i => i.Job?.Key == job.Key) is { } existing)
        {
            Resume(existing);
            return existing;
        }

        var item = new DownloadItem(job);
        Items.Add(item);
        Pump();
        return item;
    }

    /// <summary>Propose de nouveau, en pause, les téléchargements inachevés du dossier.</summary>
    public async Task RestoreAsync()
    {
        var library = Library;
        var items = await Task.Run(library.List).ConfigureAwait(false);
        await _dispatcher.InvokeAsync(() =>
        {
            foreach (var item in items.Where(i => i is { State: LibraryState.Incomplete, Entry: not null }).Reverse())
            {
                if (Find(item.Entry!) is null)
                {
                    Items.Add(new DownloadItem(library, item, DownloadItemState.Paused));
                }
            }

            UpdateStatus();
        }).ConfigureAwait(false);
    }

    public void Pause(DownloadItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.CanPause)
        {
            return;
        }

        if (item == _current)
        {
            _cancellation?.Cancel();
        }
        else
        {
            item.State = DownloadItemState.Paused;
            UpdateStatus();
        }
    }

    public void Resume(DownloadItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.CanResume && Items.Contains(item))
        {
            item.Message = null;
            item.State = DownloadItemState.Waiting;
            Pump();
        }
    }

    /// <summary>Abandonne : ce qui est reçu est supprimé ; un fichier complet reste dans la bibliothèque.</summary>
    public void Cancel(DownloadItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item == _current)
        {
            _abandonCurrent = true;
            _cancellation?.Cancel();
        }
        else if (Items.Contains(item))
        {
            Abandon(item);
            UpdateStatus();
        }
    }

    /// <summary>Attend que plus rien ne soit en cours.</summary>
    public async Task WhenIdleAsync()
    {
        // La fin d'un téléchargement vide _current avant d'avoir rangé la liste : sa tâche compte aussi.
        do
        {
            await _running.ConfigureAwait(true);
        }
        while (_current is not null);
    }

    private DownloadItem? Find(LibraryEntry entry) =>
        Items.FirstOrDefault(i => string.Equals(i.Entry.Name, entry.Name, StringComparison.OrdinalIgnoreCase) && i.Library?.Folder == Folder);

    private string WorkspaceRoot => string.IsNullOrWhiteSpace(_settings.WorkspaceRoot) ? new AppSettings().WorkspaceRoot : _settings.WorkspaceRoot;

    private DownloadItem Enqueue(ImageLibrary library, Func<ImageLibrary, LibraryEntry> add)
    {
        WorkspaceFolders.Prepare(library.Folder, WorkspaceRoot);
        var entry = add(library);
        if (Find(entry) is { } existing)
        {
            Resume(existing);
            return existing;
        }

        var item = new DownloadItem(library, library.Describe(entry), DownloadItemState.Waiting);
        Items.Add(item);
        Pump();
        return item;
    }

    private void Pump()
    {
        if (_current is null && !_isClosing && Items.FirstOrDefault(i => i.State == DownloadItemState.Waiting) is { } next)
        {
            _current = next;
            _abandonCurrent = false;

            // Pas de Dispose : une annulation tardive reste sans effet, et la source n'a pas de minuterie.
            _cancellation = new CancellationTokenSource();
            next.State = DownloadItemState.Downloading;
            _running = RunAsync(next, _cancellation.Token);
        }

        UpdateStatus();
    }

    private async Task RunAsync(DownloadItem item, CancellationToken cancellationToken)
    {
        var options = new ImageDownloaderOptions { KeepEsd = _settings.KeepDownloadedEsd, PreparationBlocker = () => PreparationBlocker };
        var progress = new ImmediateProgress<DownloadProgress>(p => _dispatcher.Post(() =>
        {
            if (item == _current)
            {
                item.Report(p);
                UpdateStatus();
            }
        }));
        LibraryItem? result = null;
        Exception? error = null;
        var isReceived = false;
        using (_sleep.Begin())
        {
            try
            {
                if (item.Job is { } job)
                {
                    await Task.Run(() => job.RunAsync(progress, cancellationToken), CancellationToken.None).ConfigureAwait(false);
                }
                else if (item.Library is { } library)
                {
                    var entry = library.Find(item.Entry.Name) ?? item.Entry;
                    result = await Task.Run(() => _downloader.RunAsync(library, entry, options, progress, cancellationToken), CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                error = ex;
            }
        }

        if (result is null && item.Library is { } images)
        {
            isReceived = images.Describe(images.Find(item.Entry.Name) ?? item.Entry).State == LibraryState.ToPrepare;
        }

        await _dispatcher.InvokeAsync(() => Finish(item, result, error, isReceived)).ConfigureAwait(false);
    }

    /// <param name="item">Téléchargement terminé.</param>
    /// <param name="result">Image obtenue.</param>
    /// <param name="error">Échec ou interruption.</param>
    /// <param name="isReceived">Le fichier est complet : seule sa préparation a été interrompue, il rejoint la bibliothèque.</param>
    private void Finish(DownloadItem item, LibraryItem? result, Exception? error, bool isReceived)
    {
        _current = null;
        _cancellation = null;
        if (error is null)
        {
            item.Percent = 100;
            item.State = DownloadItemState.Done;
            Items.Remove(item);
            if (item.Job is { } job)
            {
                _log.Success($"Téléchargé : {item.Title}.");
                job.Complete();
            }
            else if (result?.State == LibraryState.ToPrepare)
            {
                _log.Warning($"{item.Title} : fichier téléchargé. {PreparationBlocker}");
            }
            else
            {
                _log.Success($"Image prête : {item.Title}{(result?.Entry?.IsVerified == false ? ", non vérifiable sans empreinte" : string.Empty)}.");
            }
        }
        else if (error is OperationCanceledException)
        {
            if (_abandonCurrent || isReceived)
            {
                Abandon(item, delete: _abandonCurrent);
            }
            else
            {
                item.State = DownloadItemState.Paused;
            }
        }
        else
        {
            item.State = DownloadItemState.Failed;
            item.Message = error is DownloadException || SourceErrors.IsExpected(error) ? error.Message : "Erreur inattendue : " + error.Message;
            _log.Error($"{item.Title} : {item.Message}");
            item.NeedsChecksum = item.Job is null && error is DownloadException { Kind: DownloadErrorKind.VersionUnknown };
            if (item.NeedsChecksum)
            {
                ChecksumNeeded?.Invoke(this, item);
            }
        }

        if (item.Job is null)
        {
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }

        if (error is null && result is { State: LibraryState.Ready })
        {
            ImageReady?.Invoke(this, result);
        }

        Pump();
    }

    private void Abandon(DownloadItem item, bool delete = true)
    {
        Items.Remove(item);
        if (item.Library is not { } library)
        {
            item.Job?.Discard();
            return;
        }

        var state = library.Describe(library.Find(item.Entry.Name) ?? item.Entry);
        if (delete && state.State == LibraryState.Incomplete)
        {
            try
            {
                library.Delete(state);
            }
            catch (DownloadException ex)
            {
                _log.Error($"{item.Title} : {ex.Message}");
            }
        }
    }

    private void UpdateStatus()
    {
        IsActive = _current is not null;
        Name = _current?.Title;
        Percent = _current?.Percent;
        Text = _current is null ? null : _current.Percent is null ? _current.Title : $"{_current.Title} · {_current.PercentText}";
        PendingCount = Items.Count - (_current is null ? 0 : 1);
    }

    private async Task CloseAsync(CancellationToken cancellationToken)
    {
        _isClosing = true;
        if (_current is null)
        {
            return;
        }

        _cancellation?.Cancel();
        await _running.WaitAsync(cancellationToken).ConfigureAwait(false);
    }
}
