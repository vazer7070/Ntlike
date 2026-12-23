using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Downloads.Linux;

/// <summary>Page lue chez un éditeur.</summary>
/// <param name="Address">Adresse demandée, ou celle de la redirection quand elle reste chez l'éditeur.</param>
/// <param name="Final">Adresse qui a vraiment répondu.</param>
/// <param name="Text">Contenu.</param>
internal sealed record PublisherPage(Uri Address, Uri Final, string Text)
{
    /// <summary>Le contenu vient du site de l'éditeur, et non d'un miroir vers lequel il renvoie.</summary>
    public bool IsFromPublisher => IsSameSite(Final, Address);

    /// <summary>Même domaine : <c>channels.nixos.org</c> et <c>releases.nixos.org</c>.</summary>
    public static bool IsSameSite(Uri left, Uri right) => SiteOf(left) == SiteOf(right);

    private static string SiteOf(Uri address) => string.Join('.', address.IdnHost.ToLowerInvariant().Split('.').TakeLast(2));
}

/// <summary>Ce qui s'est passé pendant une lecture : date la plus ancienne des pages utilisées, sites muets.</summary>
internal sealed class ReadReport
{
    private readonly ConcurrentDictionary<string, string> _errors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();
    private int _requests;

    public DateTimeOffset? Date { get; private set; }

    public IReadOnlyList<string> Errors => _errors.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Key} : {e.Value}").ToList();

    public void Used(DateTimeOffset date)
    {
        lock (_lock)
        {
            Date = Date is null || date < Date ? date : Date;
        }
    }

    public void Fail(string host, string message) => _errors[host] = message;

    /// <summary>Compte une page ; faux quand la limite est atteinte.</summary>
    public bool TryCount(int limit) => Interlocked.Increment(ref _requests) <= limit;
}

/// <summary>Lit de petites pages publiques en https, quelques-unes à la fois, avec un cache daté sur le disque.</summary>
internal sealed class PageReader(HttpClient http, string cacheFolder, TimeProvider time)
{
    /// <summary>Requêtes simultanées, tous sites confondus.</summary>
    private const int ParallelReads = 4;

    private const long MaxSize = 16L * 1024 * 1024;

    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(45);

    private readonly SemaphoreSlim _slots = new(ParallelReads);

    /// <summary>Attente avant une seconde tentative.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Page, ou null si elle n'existe pas chez l'éditeur ou s'il ne répond pas (dit dans <paramref name="report"/>).</summary>
    /// <param name="address">Adresse https.</param>
    /// <param name="lifetime">Âge maximal d'une copie.</param>
    /// <param name="refresh">Relit même si la copie est récente.</param>
    /// <param name="report">Compte rendu.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<PublisherPage?> ReadAsync(Uri address, TimeSpan lifetime, bool refresh, ReadReport report, CancellationToken cancellationToken)
    {
        await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = Path.Combine(cacheFolder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(address.AbsoluteUri)))[..32] + ".json");
            var copy = ReadCopy(path, address);
            if (copy is not null && !refresh && time.GetUtcNow() - copy.Date < lifetime && copy.Date <= time.GetUtcNow())
            {
                return Use(copy, address, report);
            }

            try
            {
                var fresh = await FetchAsync(address, cancellationToken).ConfigureAwait(false);
                WriteCopy(path, fresh);
                return Use(fresh, address, report);
            }
            catch (DownloadException ex)
            {
                if (copy is not null)
                {
                    return Use(copy, address, report);
                }

                report.Fail(address.Host, ex.Message);
                return null;
            }
        }
        finally
        {
            _slots.Release();
        }
    }

    private static PublisherPage? Use(PageCopy copy, Uri address, ReadReport report)
    {
        report.Used(copy.Date);
        if (copy.Text is null)
        {
            return null;
        }

        var final = DownloadHttp.ParseAddress(copy.Final) ?? address;
        return new PublisherPage(PublisherPage.IsSameSite(final, address) ? final : address, final, copy.Text);
    }

    private async Task<PageCopy> FetchAsync(Uri address, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var timeout = new CancellationTokenSource(ReadTimeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            try
            {
                var content = await DownloadHttp.GetBytesAsync(http, request, MaxSize, linked.Token).ConfigureAwait(false);
                return new PageCopy { Address = address.AbsoluteUri, Final = request.RequestUri?.AbsoluteUri, Date = time.GetUtcNow(), Text = Encoding.UTF8.GetString(content) };
            }
            catch (DownloadException ex) when (ex.Kind is DownloadErrorKind.NotFound or DownloadErrorKind.Forbidden or DownloadErrorKind.InvalidAddress)
            {
                // Page absente, ou déplacée vers un site sans https : la réponse se garde comme une autre.
                return new PageCopy { Address = address.AbsoluteUri, Date = time.GetUtcNow() };
            }
            catch (DownloadException ex) when (attempt == 0 && ex.Kind is (DownloadErrorKind.Network or DownloadErrorKind.Server))
            {
                await Task.Delay(RetryDelay, time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new DownloadException(DownloadErrorKind.Network, "Le serveur ne répond pas.", ex);
            }
        }
    }

    private static PageCopy? ReadCopy(string path, Uri address)
    {
        try
        {
            return File.Exists(path) && NtlikeJson.Deserialize<PageCopy>(File.ReadAllText(path)) is { } copy && copy.Address == address.AbsoluteUri ? copy : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void WriteCopy(string path, PageCopy copy)
    {
        try
        {
            Directory.CreateDirectory(cacheFolder);
            AtomicFile.Write(path, Encoding.UTF8.GetBytes(NtlikeJson.Serialize(copy, indented: false)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sans cache, la page sera relue la prochaine fois.
        }
    }

    /// <summary>Copie d'une page ; <see cref="Text"/> null = page absente chez l'éditeur.</summary>
    private sealed class PageCopy
    {
        public string Address { get; set; } = string.Empty;

        public string? Final { get; set; }

        public DateTimeOffset Date { get; set; }

        public string? Text { get; set; }
    }
}
