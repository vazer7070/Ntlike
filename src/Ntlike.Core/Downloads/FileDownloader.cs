using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Downloads;

/// <summary>Fichier à télécharger.</summary>
public sealed record DownloadRequest
{
    /// <summary>Adresse https ou http, chemin réseau (<c>\\serveur\iso\x.iso</c>) ou chemin local.</summary>
    public required string Address { get; init; }

    /// <summary>Fichier final ; il n'apparaît sous ce nom que complet et vérifié.</summary>
    public required string Destination { get; init; }

    /// <summary>Taille attendue ; une autre taille est refusée dès la réponse du serveur.</summary>
    public long? Size { get; init; }

    public string? Sha256 { get; init; }

    /// <summary>Utilisée seulement sans <see cref="Sha256"/>.</summary>
    public string? Sha1 { get; init; }

    /// <summary>Empreinte d'un autre algorithme (<see cref="FileChecksum"/>), utilisée seulement sans les deux autres.</summary>
    public string? Checksum { get; init; }

    /// <summary>Langue attendue dans le nom du fichier servi (lien permanent) ; null pour ne pas vérifier.</summary>
    public string? Language { get; init; }

    /// <summary>Empreinte à contrôler ; null si aucune n'est connue.</summary>
    internal string? Expected => (Sha256 ?? Sha1 ?? Checksum)?.Trim().ToLowerInvariant();

    /// <summary>
    /// L'adresse mène à plusieurs miroirs, dont chacun donne sa propre marque de version : une reprise ne s'y fie pas si une empreinte est connue.
    /// </summary>
    public bool IsMirrored { get; init; }

    /// <summary>Accepte une adresse http sans empreinte.</summary>
    public bool AllowInsecure { get; init; }

    /// <summary>Place libre nécessaire en plus du fichier (préparation).</summary>
    public long ExtraSpace { get; init; }

    /// <summary>
    /// Contrôle le fichier complet (chemin provisoire, résultat) et rend son chemin final ; null = <see cref="Destination"/>. Un refus sans
    /// espoir (<see cref="DownloadException.CanRetry"/>) supprime ce qui est reçu ; le fichier remplacé, lui, reste en place.
    /// </summary>
    internal Func<string, DownloadResult, string>? Place { get; init; }
}

/// <summary>Fichier obtenu.</summary>
/// <param name="Path">Fichier final.</param>
/// <param name="Size">Taille.</param>
/// <param name="Sha256">Empreinte SHA-256 ; null si seul un SHA-1 était publié.</param>
/// <param name="IsVerified">Le contenu correspond à l'empreinte attendue.</param>
/// <param name="FileName">Nom du fichier chez l'expéditeur.</param>
public sealed record DownloadResult(string Path, long Size, string? Sha256, bool IsVerified, string FileName);

/// <summary>Réglages du téléchargement.</summary>
public sealed record FileDownloaderOptions
{
    /// <summary>Attentes entre deux tentatives sans aucun octet reçu ; leur nombre fixe celui des tentatives.</summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; } =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60)];

    /// <summary>Attente maximale d'une réponse ou de données.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Intervalle entre deux avancements.</summary>
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Quantité reçue entre deux enregistrements de l'état sur le disque.</summary>
    public long CheckpointBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>Recommencements complets acceptés quand le serveur ne permet pas la reprise.</summary>
    public int MaxRestarts { get; init; } = 3;

    /// <summary>Place libre du disque d'un chemin ; null si elle est inconnue.</summary>
    public Func<string, long?> FreeSpace { get; init; } = DiskSpace.Free;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Ouverture du fichier partiel (remplacée par les tests).</summary>
    internal Func<string, Stream> OpenPart { get; init; } = static path =>
        new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.Asynchronous);
}

/// <summary>
/// Téléchargement avec reprise. Le fichier s'écrit dans <c>&lt;nom&gt;.partiel</c>, accompagné d'un petit fichier d'état ; annuler le
/// jeton met en pause, relancer la même demande reprend, <see cref="Discard"/> abandonne.
/// </summary>
public sealed partial class FileDownloader(HttpClient http, FileDownloaderOptions? options = null)
{
    /// <summary>Extension du fichier en cours.</summary>
    public const string PartialExtension = ".partiel";

    private const int BufferSize = 256 * 1024;

    private readonly FileDownloaderOptions _options = options ?? new FileDownloaderOptions();

    /// <summary>Fichier en cours d'une destination.</summary>
    public static string PartialPath(string destination) => destination + PartialExtension;

    /// <summary>Octets déjà reçus pour une destination.</summary>
    public static long ReceivedBytes(string destination)
    {
        var file = new FileInfo(PartialPath(destination));
        return file.Exists ? Math.Min(file.Length, ReadState(destination)?.Received ?? 0) : 0;
    }

    /// <summary>Supprime ce qui a été reçu pour une destination.</summary>
    public static void Discard(string destination)
    {
        try
        {
            // Le fichier d'abord : un autre programme qui le télécharge en interdit la suppression, et garde son état.
            File.Delete(PartialPath(destination));
            File.Delete(StatePath(destination));
        }
        catch (DirectoryNotFoundException)
        {
            // Annulé avant la création du dossier : rien n'a été reçu.
        }
    }

    /// <summary>Vérifie une demande ; null si elle est acceptable, sinon la raison en une phrase.</summary>
    public static string? Check(DownloadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Size is < 0)
        {
            return "La taille attendue ne peut pas être négative.";
        }

        if (request.Sha256 is { } sha256 && !IsHash(sha256, SHA256.HashSizeInBytes))
        {
            return "L'empreinte SHA-256 doit compter 64 caractères hexadécimaux.";
        }

        if (request.Checksum is not null && FileChecksum.AlgorithmOf(request.Checksum) is null)
        {
            return "Empreinte illisible : SHA-256, SHA-512, SHA-1 ou MD5 attendue.";
        }

        if (DownloadHttp.ParseAddress(request.Address) is { } uri)
        {
            return uri.Scheme == Uri.UriSchemeHttp && request.Expected is null && !request.AllowInsecure
                ? "Adresse http sans empreinte : le fichier peut être modifié en route."
                : null;
        }

        return IsFilePath(request.Address) ? null : "Adresse invalide : indiquez une adresse https ou un chemin réseau.";
    }

    /// <summary>Télécharge ou reprend un fichier.</summary>
    /// <exception cref="DownloadException">Échec ; ce qui est reçu est gardé, sauf si l'empreinte est fausse.</exception>
    /// <exception cref="OperationCanceledException">Mise en pause ; ce qui est reçu est gardé.</exception>
    public async Task<DownloadResult> DownloadAsync(DownloadRequest request, IProgress<DownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (Check(request) is { } refusal)
        {
            throw new DownloadException(DownloadErrorKind.InvalidAddress, refusal);
        }

        IDownloadOrigin origin = DownloadHttp.ParseAddress(request.Address) is { } uri
            ? new HttpOrigin(http, uri, _options.Time)
            : new FileOrigin(LocalPath(request.Address));
        await using var session = new Session(this, request, origin, progress);
        return await session.RunAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// L'adresse sert le fichier commencé pour cette destination : même marque de version (ETag ou date), même taille, reprise acceptée.
    /// Rien n'est écrit ; un doute ou un échec donne faux.
    /// </summary>
    internal async Task<bool> CanContinueAsync(DownloadRequest request, CancellationToken cancellationToken)
    {
        var received = ReceivedBytes(request.Destination);
        if (received == 0 || Check(request) is not null || DownloadHttp.ParseAddress(request.Address) is not { } uri
            || ReadState(request.Destination) is not { Validator: { } validator, Size: { } size })
        {
            return false;
        }

        try
        {
            using var stall = new StallGuard(_options, cancellationToken);
            await using var content = await stall.RunAsync(token => new HttpOrigin(http, uri, _options.Time).OpenAsync(received, validator, token)).ConfigureAwait(false);
            return content.Offset == received && content.Total == size && IsSameVersion(validator, content.Validator);
        }
        catch (Exception ex) when (ex is DownloadException or TransientDownloadException or UnusableRangeException)
        {
            return false;
        }
    }

    /// <summary>
    /// La réponse à une reprise confirme la version de départ. Une date envoyée par <c>If-Range</c> n'est pas toujours répétée ; un ETag l'est.
    /// </summary>
    private static bool IsSameVersion(string? expected, string? received) =>
        expected is not null && (received == expected || (received is null && !expected.StartsWith('"')));

    /// <summary>Le texte est un chemin de fichier, local ou réseau.</summary>
    internal static bool IsFilePath(string address)
    {
        var path = LocalPath(address);
        return path.IndexOfAny(['\0', '\r', '\n', '"', '<', '>', '|', '?', '*']) < 0
            && (path.StartsWith(@"\\", StringComparison.Ordinal) || Path.IsPathFullyQualified(path));
    }

    private static string LocalPath(string address)
    {
        var text = address.Trim().Trim('"');
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.IsFile && text.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? uri.LocalPath : text;
    }

    private static bool IsHash(string text, int bytes) => text.Trim().Length == bytes * 2 && text.Trim().All(char.IsAsciiHexDigit);

    private static string StatePath(string destination) => PartialPath(destination) + ".json";

    private static PartialState? ReadState(string destination)
    {
        try
        {
            var path = StatePath(destination);
            return File.Exists(path) ? NtlikeJson.Deserialize<PartialState>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static DownloadException DiskError(Exception ex)
    {
        const int DiskFull = unchecked((int)0x80070070);
        const int HandleDiskFull = unchecked((int)0x80070027);
        const int NoSpaceOnDevice = 28;
        return ex.HResult is DiskFull or HandleDiskFull or NoSpaceOnDevice
            ? new DownloadException(DownloadErrorKind.DiskFull, "Le disque est plein : libérez de la place, puis reprenez.", ex)
            : ex is UnauthorizedAccessException
                ? new DownloadException(DownloadErrorKind.Disk, "Écriture refusée dans le dossier de destination.", ex)
                : new DownloadException(DownloadErrorKind.Disk, "Écriture impossible dans le dossier de destination.", ex);
    }

    [GeneratedRegex(@"[?#].*$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex QueryPattern();

    /// <summary>État enregistré à côté du fichier partiel.</summary>
    private sealed class PartialState
    {
        /// <summary>Adresse sans sa partie secrète éventuelle (après « ? »).</summary>
        public string? Address { get; set; }

        public long? Size { get; set; }

        public string? Validator { get; set; }

        public string? Checksum { get; set; }

        /// <summary>Octets sûrement écrits sur le disque.</summary>
        public long Received { get; set; }
    }

    /// <summary>Un téléchargement, du premier octet au fichier final.</summary>
    private sealed class Session : IAsyncDisposable
    {
        private readonly FileDownloaderOptions _options;
        private readonly DownloadRequest _request;
        private readonly IDownloadOrigin _origin;
        private readonly IProgress<DownloadProgress>? _progress;
        private readonly TransferRate _rate;
        private readonly byte[] _buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        private readonly string? _checksum;
        private readonly HashAlgorithmName _algorithm;

        private Stream? _part;
        private IncrementalHash _hash;
        private long _position;
        private long _savedPosition;
        private long _written;
        private long? _total;
        private string? _validator;
        private string _fileName = string.Empty;
        private long _lastReport;
        private int _restarts;
        private bool _rangesRefused;

        public Session(FileDownloader owner, DownloadRequest request, IDownloadOrigin origin, IProgress<DownloadProgress>? progress)
        {
            _options = owner._options;
            _request = request;
            _origin = origin;
            _progress = progress;
            _rate = new TransferRate(_options.Time);
            _checksum = request.Expected;
            _algorithm = FileChecksum.AlgorithmOf(_checksum) ?? HashAlgorithmName.SHA256;
            _hash = IncrementalHash.CreateHash(_algorithm);
            _total = request.Size;
        }

        private string SafeAddress => QueryPattern().Replace(_request.Address.Trim(), string.Empty);

        public async Task<DownloadResult> RunAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OpenPart();
            await ResumeAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            CheckSpace();
            var attempt = 0;
            // Une taille attendue de zéro ne prouve ni l'existence ni la taille réelle de la source.
            while (_position == 0 || _position != _total)
            {
                var before = _written;
                DownloadException error;
                TimeSpan? retryAfter = null;
                try
                {
                    if (await ReceiveAsync(cancellationToken).ConfigureAwait(false))
                    {
                        break;
                    }

                    error = new DownloadException(DownloadErrorKind.Network, "Connexion perdue pendant le téléchargement.");
                }
                catch (TransientDownloadException ex)
                {
                    error = ex.Error;
                    retryAfter = ex.RetryAfter;
                }
                catch
                {
                    SaveStateQuietly();
                    throw;
                }

                SaveState();
                attempt = _written > before ? 0 : attempt + 1;
                if (attempt >= _options.RetryDelays.Count)
                {
                    throw error;
                }

                var delay = _options.RetryDelays[attempt];
                if (retryAfter is { } asked && asked > delay)
                {
                    delay = asked < TimeSpan.FromMinutes(5) ? asked : TimeSpan.FromMinutes(5);
                }

                _rate.Reset();
                Report(DownloadStage.Download, _position, _total, error.Message);
                await Task.Delay(delay, _options.Time, cancellationToken).ConfigureAwait(false);
            }

            Report(DownloadStage.Download, _position, _total ?? _position);
            if (cancellationToken.IsCancellationRequested)
            {
                SaveStateQuietly();
                cancellationToken.ThrowIfCancellationRequested();
            }

            return Complete();
        }

        public async ValueTask DisposeAsync()
        {
            ArrayPool<byte>.Shared.Return(_buffer);
            _hash.Dispose();
            if (_part is not null)
            {
                await _part.DisposeAsync().ConfigureAwait(false);
            }
        }

        private void OpenPart()
        {
            try
            {
                if (Path.GetDirectoryName(Path.GetFullPath(_request.Destination)) is { Length: > 0 } folder)
                {
                    Directory.CreateDirectory(folder);
                }

                _part = _options.OpenPart(PartialPath(_request.Destination));
            }
            catch (IOException ex) when (ex.HResult is unchecked((int)0x80070020) or 11)
            {
                throw new DownloadException(DownloadErrorKind.InUse, "Ce fichier est déjà en cours de téléchargement.", ex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw DiskError(ex);
            }
        }

        /// <summary>Reprend ce qui est sûr dans le fichier partiel, en recalculant l'empreinte.</summary>
        private async Task ResumeAsync(CancellationToken cancellationToken)
        {
            var state = ReadState(_request.Destination);
            var usable = state is not null && state.Checksum == _checksum
                && (_checksum is not null || state.Address == SafeAddress)
                && (_request.Size is null || state.Size is null || state.Size == _request.Size);
            var keep = usable ? Math.Min(_part!.Length, state!.Received) : 0;
            if (keep <= 0 || keep > (_request.Size ?? long.MaxValue))
            {
                Truncate();
                return;
            }

            _validator = state!.Validator;
            _total = _request.Size ?? state.Size;
            _part!.Position = 0;
            while (_position < keep)
            {
                int read;
                try
                {
                    read = await _part.ReadAsync(_buffer.AsMemory(0, (int)Math.Min(BufferSize, keep - _position)), cancellationToken).ConfigureAwait(false);
                }
                catch (IOException ex)
                {
                    throw new DownloadException(DownloadErrorKind.Disk, "Lecture impossible du fichier déjà reçu.", ex);
                }

                if (read == 0)
                {
                    break;
                }

                _hash.AppendData(_buffer, 0, read);
                _position += read;
                ReportThrottled(DownloadStage.Verify, _position, keep);
            }

            // Ce qui dépasse n'a pas été confirmé : il est reçu de nouveau.
            Shrink(_position);
            _savedPosition = _position;
            _rate.Reset();
        }

        private void CheckSpace()
        {
            if (_total is not { } total || _options.FreeSpace(Path.GetFullPath(_request.Destination)) is not { } free)
            {
                return;
            }

            var needed = total - _part!.Length + _request.ExtraSpace;
            if (needed > free)
            {
                throw new DownloadException(
                    DownloadErrorKind.DiskFull, $"Place insuffisante : il faut {DownloadText.Size(needed)}, il reste {DownloadText.Size(free)}.");
            }
        }

        /// <summary>Une connexion ; vrai si le fichier est complet.</summary>
        private async Task<bool> ReceiveAsync(CancellationToken cancellationToken)
        {
            using var stall = new StallGuard(_options, cancellationToken);

            var validator = _request.IsMirrored && _checksum is not null ? null : _validator;
            // Sans empreinte ni version de départ, une plage de la bonne taille peut appartenir à un autre fichier.
            var offset = _rangesRefused || (_checksum is null && validator is null) ? 0 : _position;
            await using var content = await OpenAsync(stall, offset, validator).ConfigureAwait(false);
            Accept(content);
            if (content.Offset == _position && content.Total == _position)
            {
                return true;
            }

            while (true)
            {
                var read = await stall.RunAsync(token => ReadAsync(content.Stream, token)).ConfigureAwait(false);
                if (read == 0)
                {
                    if (_total is null)
                    {
                        _total = _position;
                    }

                    return _position == _total;
                }

                if (content.RangeEnd is { } end && read > end + 1 - _position)
                {
                    throw new DownloadException(DownloadErrorKind.SizeMismatch, "Le serveur dépasse la plage d'octets annoncée.");
                }

                if (read > (_total ?? long.MaxValue) - _position)
                {
                    throw new DownloadException(DownloadErrorKind.SizeMismatch, "Le serveur envoie plus de données qu'annoncé.");
                }

                await WriteAsync(read, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Ouvre le fichier ; après une réponse inutilisable à une reprise, le demande une fois entier, puis plus jamais par plage.</summary>
        private async Task<OriginContent> OpenAsync(StallGuard stall, long offset, string? validator)
        {
            if (offset > 0)
            {
                try
                {
                    var part = await stall.RunAsync(token => _origin.OpenAsync(offset, validator, token)).ConfigureAwait(false);
                    if (HasKnownEnd(part))
                    {
                        return part;
                    }

                    await part.DisposeAsync().ConfigureAwait(false);
                }
                catch (UnusableRangeException)
                {
                    // La partie reçue reste jusqu'à la réponse complète.
                }

                _rangesRefused = true;
            }

            var content = await stall.RunAsync(token => _origin.OpenAsync(0, validator, token)).ConfigureAwait(false);
            if (_rangesRefused && content.RangeEnd is not null)
            {
                await content.DisposeAsync().ConfigureAwait(false);
                throw new DownloadException(DownloadErrorKind.Server, "Le serveur répond par une partie inattendue du fichier.");
            }

            return content;
        }

        /// <summary>La fin d'une plage ne prouve pas la fin du fichier. Le total peut aussi provenir du catalogue ou de la reprise.</summary>
        private bool HasKnownEnd(OriginContent content) => content.RangeEnd is not { } end || ((content.Total ?? _total) is { } size && end < size);

        private async Task<int> ReadAsync(Stream stream, CancellationToken cancellationToken)
        {
            try
            {
                return await stream.ReadAsync(_buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (DownloadHttp.IsNetworkError(ex))
            {
                throw new TransientDownloadException(DownloadHttp.FromNetwork(ex));
            }
        }

        private async Task WriteAsync(int count, CancellationToken cancellationToken)
        {
            try
            {
                await _part!.WriteAsync(_buffer.AsMemory(0, count), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw DiskError(ex);
            }

            _hash.AppendData(_buffer, 0, count);
            _position += count;
            _written += count;
            _rate.Add(_position);
            if (_position - _savedPosition >= _options.CheckpointBytes)
            {
                SaveState();
            }

            ReportThrottled(DownloadStage.Download, _position, _total);
            cancellationToken.ThrowIfCancellationRequested();
        }

        /// <summary>Contrôle la réponse avant d'écrire quoi que ce soit.</summary>
        private void Accept(OriginContent content)
        {
            _fileName = content.FileName;
            if (_request.Language is { } language && MediaCatalogParser.LanguageIn(content.FileName) is { } actual
                && !actual.Equals(language, StringComparison.OrdinalIgnoreCase))
            {
                throw new DownloadException(DownloadErrorKind.WrongLanguage, $"Le serveur propose une autre langue ({actual}).");
            }

            if (!HasKnownEnd(content))
            {
                throw new DownloadException(DownloadErrorKind.Server, "La taille totale du fichier est inconnue ou incompatible avec la plage reçue.");
            }

            if (_request.Size is { } expected && content.Total is { } announced && announced != expected)
            {
                throw new DownloadException(
                    DownloadErrorKind.SizeMismatch, $"Le fichier a changé sur le serveur : {DownloadText.Size(announced)} au lieu de {DownloadText.Size(expected)}.");
            }

            var resumed = _position > 0;
            // Certains serveurs ignorent If-Range. Sans empreinte finale, exiger la même version avant de raccorder les octets.
            var changed = resumed && (content.Offset != _position
                || (_checksum is null && !IsSameVersion(_validator, content.Validator))
                || (_total is not null && content.Total is not null && content.Total != _total)
                || content.Total < _position);
            if (changed)
            {
                Restart(content);
            }

            if (!resumed || changed || !IsSameVersion(_validator, content.Validator))
            {
                _validator = content.Validator;
            }

            if (content.Total is not null)
            {
                _total = content.Total;
            }

            _rate.Add(_position);
            if (!resumed || changed)
            {
                CheckSpace();
            }

            SaveState();
        }

        private void Restart(OriginContent content)
        {
            var isUnversioned = _checksum is null && _validator is null && !_rangesRefused;
            var fileChanged = content.Validator != _validator || (_total is not null && content.Total is not null && content.Total != _total);
            if (++_restarts > _options.MaxRestarts)
            {
                throw isUnversioned
                    ? new DownloadException(
                        DownloadErrorKind.VersionUnknown, "Le serveur n'identifie pas la version du fichier : indiquez son empreinte SHA-256 pour permettre la reprise.")
                    : new DownloadException(DownloadErrorKind.ResumeNotSupported, "Le serveur coupe la connexion et ne permet pas la reprise.");
            }

            Truncate();
            _total = _request.Size;
            var reason = fileChanged ? "Le fichier a changé sur le serveur"
                : isUnversioned ? "Le serveur n'identifie pas la version du fichier"
                : "Le serveur ne permet pas la reprise";
            Report(DownloadStage.Download, 0, content.Total, reason + " : téléchargement repris du début.");
            if (content.Offset != 0)
            {
                throw new TransientDownloadException(new DownloadException(DownloadErrorKind.Server, "Le fichier a changé sur le serveur."));
            }
        }

        private void Truncate()
        {
            Shrink(0);
            _hash.Dispose();
            _hash = IncrementalHash.CreateHash(_algorithm);
            _position = 0;
            _savedPosition = 0;
            _validator = null;
            _rate.Reset();
        }

        private void Shrink(long length)
        {
            try
            {
                _part!.SetLength(length);
                _part.Position = length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw DiskError(ex);
            }
        }

        private DownloadResult Complete()
        {
            var hash = Convert.ToHexStringLower(_hash.GetHashAndReset());
            if (_checksum is not null && hash != _checksum)
            {
                _part!.Dispose();
                _part = null;
                Discard(_request.Destination);
                throw new DownloadException(DownloadErrorKind.ChecksumMismatch, "Empreinte incorrecte : le fichier reçu est altéré et a été supprimé.");
            }

            var partial = PartialPath(_request.Destination);
            var result = new DownloadResult(
                _request.Destination, _position, _algorithm == HashAlgorithmName.SHA256 ? hash : null, _checksum is not null, _fileName);
            try
            {
                Flush();
                _part!.Dispose();
                _part = null;
                if (_request.Place is { } place)
                {
                    result = result with { Path = place(partial, result) };
                }

                FileTree.Replace(partial, result.Path);
                File.Delete(StatePath(_request.Destination));
            }
            catch (DownloadException ex) when (!ex.CanRetry)
            {
                Discard(_request.Destination);
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw DiskError(ex);
            }

            return result;
        }

        private void SaveState()
        {
            try
            {
                Flush();
                var state = new PartialState { Address = SafeAddress, Size = _total, Validator = _validator, Checksum = _checksum, Received = _position };
                AtomicFile.Write(StatePath(_request.Destination), Encoding.UTF8.GetBytes(NtlikeJson.Serialize(state)));
                _savedPosition = _position;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw DiskError(ex);
            }
        }

        private void SaveStateQuietly()
        {
            try
            {
                SaveState();
            }
            catch (DownloadException)
            {
                // L'erreur d'origine est plus utile ; le dernier état enregistré reste valable.
            }
        }

        private void Flush()
        {
            if (_part is FileStream file)
            {
                file.Flush(flushToDisk: true);
            }
            else
            {
                _part?.Flush();
            }
        }

        private void ReportThrottled(DownloadStage stage, long bytes, long? total)
        {
            if (_lastReport == 0 || _options.Time.GetElapsedTime(_lastReport) >= _options.ProgressInterval)
            {
                Report(stage, bytes, total);
            }
        }

        private void Report(DownloadStage stage, long bytes, long? total, string? notice = null)
        {
            _lastReport = _options.Time.GetTimestamp();
            var rate = stage == DownloadStage.Download ? _rate.BytesPerSecond(bytes) : null;
            _progress?.Report(new DownloadProgress(stage, bytes, total, rate, TransferRate.Remaining(bytes, total, rate)) { Notice = notice });
        }
    }

    /// <summary>Limite l'attente de chaque lecture sans la confondre avec une annulation.</summary>
    private sealed class StallGuard(FileDownloaderOptions options, CancellationToken cancellationToken) : IDisposable
    {
        private readonly CancellationTokenSource _timeout = new(Timeout.InfiniteTimeSpan, options.Time);
        private CancellationTokenSource? _linked;

        public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> action)
        {
            if (_linked is null)
            {
                _linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _timeout.Token);
            }

            _timeout.CancelAfter(options.StallTimeout);
            try
            {
                return await action(_linked.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested
                && (ex is OperationCanceledException || (ex is TransientDownloadException && _timeout.IsCancellationRequested)))
            {
                throw new TransientDownloadException(new DownloadException(DownloadErrorKind.Network, "Le serveur ne répond plus.", ex));
            }
            catch (TransientDownloadException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            finally
            {
                if (!_timeout.IsCancellationRequested)
                {
                    _timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                }
            }
        }

        public void Dispose()
        {
            _linked?.Dispose();
            _timeout.Dispose();
        }
    }
}

/// <summary>Place libre des disques.</summary>
public static class DiskSpace
{
    /// <summary>Place libre du disque d'un chemin ; null si elle est inconnue (partage réseau, disque absent).</summary>
    public static long? Free(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var drive = DriveInfo.GetDrives()
                .Where(d => full.StartsWith(d.RootDirectory.FullName, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                .MaxBy(d => d.RootDirectory.FullName.Length);
            return drive is { IsReady: true } ? drive.AvailableFreeSpace : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
