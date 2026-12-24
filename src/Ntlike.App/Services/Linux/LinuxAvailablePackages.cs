using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Integrate;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;

namespace Ntlike.App.Services.Linux;

/// <summary>Paquets que proposent les dépôts de l'image ouverte, tels que le preset les change : lus une fois, communs aux pages.</summary>
public sealed partial class LinuxAvailablePackages : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly LinuxPackageIndexReader _reader;
    private readonly BuildService _build;
    private readonly ISecretResolver _secrets;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly IUiDispatcher _dispatcher;
    private CancellationTokenSource? _reading;
    private string? _pendingLine;

    /// <param name="session">Image et preset.</param>
    /// <param name="reader">Lecture des dépôts, et listes gardées.</param>
    /// <param name="build">Espace de travail et dossier du preset.</param>
    /// <param name="secrets">Secrets des dépôts et du disque ; appelé hors du fil de l'interface.</param>
    /// <param name="busy">Barre d'état.</param>
    /// <param name="log">Journal.</param>
    /// <param name="dispatcher">Fil de l'interface.</param>
    public LinuxAvailablePackages(ProjectSession session, LinuxPackageIndexReader reader, BuildService build, ISecretResolver secrets, BusyService busy, ActivityLog log, IUiDispatcher dispatcher)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _build = build ?? throw new ArgumentNullException(nameof(build));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _busy = busy ?? throw new ArgumentNullException(nameof(busy));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    /// <summary>Lecture en cours.</summary>
    [ObservableProperty]
    private bool _isReading;

    /// <summary>Dernière ligne du gestionnaire de paquets.</summary>
    [ObservableProperty]
    private string? _progress;

    /// <summary>Échec de la dernière lecture, ou null.</summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>Une lecture vient de finir : les noms peuvent être contrôlés.</summary>
    public event EventHandler? Changed;

    /// <summary>Liste déjà lue pour l'image et les dépôts actuels, ou null.</summary>
    public async Task<LinuxPackageIndex?> FindAsync()
    {
        if (_session.LinuxImage is not { } image)
        {
            return null;
        }

        var preset = Copy();
        return await Task.Run(() => _reader.Store.Find(image, preset));
    }

    /// <summary>Lit les dépôts ; une lecture en cours est annulée d'abord.</summary>
    /// <returns>Vrai si une nouvelle liste est rangée.</returns>
    public async Task<bool> ReadAsync()
    {
        Cancel();
        if (_session.LinuxImage is not { } image || string.IsNullOrWhiteSpace(_session.SourcePath))
        {
            return false;
        }

        using var cancellation = new CancellationTokenSource();
        _reading = cancellation;
        (IsReading, Error, Progress) = (true, null, null);
        try
        {
            var request = new LinuxPackageIndexRequest(Copy(), _session.SourcePath, image, _build.CreateRequest());
            using (_busy.Begin("Lecture des dépôts…", cancellation))
            {
                await Task.Run(() => _reader.ReadAsync(request, _secrets, Show, _log.Warning, cancellation.Token), cancellation.Token);
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is LinuxHostException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (ReferenceEquals(_reading, cancellation))
            {
                Error = ex.Message;
                _log.Error(ex.Message);
            }

            return false;
        }
        finally
        {
            if (ReferenceEquals(_reading, cancellation))
            {
                _reading = null;
                (IsReading, Progress) = (false, null);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Arrête la lecture en cours.</summary>
    public void Cancel()
    {
        _reading?.Cancel();
        _reading = null;
        (IsReading, Progress) = (false, null);
    }

    private Preset Copy() => NtlikeJson.Clone(_session.Preset);

    /// <summary>Des milliers de lignes arrivent à la fois : seule la dernière s'affiche.</summary>
    private void Show(string line)
    {
        if (Interlocked.Exchange(ref _pendingLine, line) is null)
        {
            _dispatcher.Post(() =>
            {
                var last = Interlocked.Exchange(ref _pendingLine, null);
                if (IsReading)
                {
                    Progress = last;
                }
            });
        }
    }
}
