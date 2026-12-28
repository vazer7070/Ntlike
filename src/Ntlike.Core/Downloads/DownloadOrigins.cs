using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace Ntlike.Core.Downloads;

/// <summary>Contenu ouvert à une position donnée.</summary>
/// <param name="Stream">Flux à lire.</param>
/// <param name="Offset">Position réelle du premier octet : 0 si la reprise a été refusée.</param>
/// <param name="Total">Taille complète, si connue.</param>
/// <param name="Validator">Marque de version du fichier (ETag ou date), si connue.</param>
/// <param name="FileName">Nom donné par le serveur, sinon celui de l'adresse après redirection.</param>
/// <param name="Owner">Ressource à libérer avec le flux.</param>
internal sealed record OriginContent(Stream Stream, long Offset, long? Total, string? Validator, string FileName, IDisposable? Owner) : IAsyncDisposable
{
    /// <summary>Dernier octet inclus d'une réponse HTTP partielle, distinct de la fin du fichier.</summary>
    public long? RangeEnd { get; init; }

    public async ValueTask DisposeAsync()
    {
        await Stream.DisposeAsync().ConfigureAwait(false);
        Owner?.Dispose();
    }
}

/// <summary>Échec passager : la tentative suivante peut réussir.</summary>
internal sealed class TransientDownloadException(DownloadException error, TimeSpan? retryAfter = null) : Exception(error.Message, error)
{
    public DownloadException Error { get; } = error;

    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>La réponse à une demande de reprise ne peut pas être raccordée : le fichier entier reste à demander.</summary>
internal sealed class UnusableRangeException(DownloadException error) : Exception(error.Message, error);

/// <summary>Origine d'un fichier : serveur HTTP ou dossier du réseau.</summary>
internal interface IDownloadOrigin
{
    Task<OriginContent> OpenAsync(long offset, string? validator, CancellationToken cancellationToken);
}

/// <summary>Fichier d'un serveur HTTP, avec reprise par <c>Range</c> et <c>If-Range</c>.</summary>
internal sealed class HttpOrigin(HttpClient client, Uri address, TimeProvider time) : IDownloadOrigin
{
    public async Task<OriginContent> OpenAsync(long offset, string? validator, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
        if (offset > 0)
        {
            request.Headers.Range = new RangeHeaderValue(offset, null);
            if (ParseValidator(validator) is { } condition)
            {
                request.Headers.IfRange = condition;
            }
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (DownloadHttp.IsNetworkError(ex))
        {
            var error = DownloadHttp.FromNetwork(ex);
            throw error.Kind == DownloadErrorKind.ProxyAuthentication ? error : new TransientDownloadException(error);
        }

        try
        {
            return await ReadAsync(response, offset, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private async Task<OriginContent> ReadAsync(HttpResponseMessage response, long offset, CancellationToken cancellationToken)
    {
        var validator = ValidatorOf(response);
        var name = NameOf(response.Content.Headers.ContentDisposition) ?? Uri.UnescapeDataString((response.RequestMessage?.RequestUri ?? address).Segments[^1]);
        if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType is "text/html")
        {
            throw new DownloadException(DownloadErrorKind.InvalidAddress, "L'adresse mène à une page web, pas à un fichier.");
        }

        switch (response.StatusCode)
        {
            case HttpStatusCode.PartialContent:
                if (response.Content.Headers.ContentRange is not { From: { } from, To: { } to } range ||
                    !range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) || from != offset || to == long.MaxValue ||
                    (response.Content.Headers.ContentLength is { } length && length != to - from + 1))
                {
                    throw Unusable("Le serveur répond par une partie inattendue du fichier.");
                }

                return new OriginContent(await BodyAsync(response, cancellationToken).ConfigureAwait(false), offset, range.Length, validator, name, response)
                {
                    RangeEnd = to,
                };

            case HttpStatusCode.OK:
                // L'en-tête n'a pas de sens ici ; il ne compte que s'il annonce une partie du fichier.
                if (response.Content.Headers.ContentRange is { From: { } first, To: { } last } given && (first != 0 || (given.Length is { } size && last != size - 1)))
                {
                    throw Unusable("Le serveur présente une partie du fichier comme un fichier complet.");
                }

                return new OriginContent(
                    await BodyAsync(response, cancellationToken).ConfigureAwait(false), 0, response.Content.Headers.ContentLength, validator, name, response);

            case HttpStatusCode.RequestedRangeNotSatisfiable when offset > 0:
                // Tout est déjà reçu, ou le fichier a changé : l'appelant compare la taille annoncée.
                if (response.Content.Headers.ContentRange is not { HasRange: false, Length: { } total } unsatisfied ||
                    !unsatisfied.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) || total > offset)
                {
                    throw Unusable("Le serveur refuse la reprise sans confirmer la taille du fichier.");
                }

                return new OriginContent(Stream.Null, offset, total, validator, name, response);

            case HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError:
                throw new TransientDownloadException(DownloadHttp.FromStatus(response.StatusCode), RetryAfter(response));

            default:
                throw DownloadHttp.FromStatus(response.StatusCode);
        }

        Exception Unusable(string message)
        {
            var error = new DownloadException(DownloadErrorKind.Server, message);
            return offset > 0 ? new UnusableRangeException(error) : error;
        }
    }

    private static string? NameOf(ContentDispositionHeaderValue? header) =>
        (header?.FileNameStar ?? header?.FileName)?.Trim().Trim('"') is { Length: > 0 } name ? name[(name.LastIndexOfAny(['\\', '/']) + 1)..] : null;

    private static async Task<Stream> BodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (DownloadHttp.IsNetworkError(ex))
        {
            throw new TransientDownloadException(DownloadHttp.FromNetwork(ex));
        }
    }

    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        return header?.Delta ?? (header?.Date is { } date ? date - time.GetUtcNow() : null);
    }

    private static string? ValidatorOf(HttpResponseMessage response) =>
        response.Headers.ETag is { IsWeak: false } tag ? tag.Tag
        : response.Content.Headers.LastModified is { } date ? date.ToString("O", CultureInfo.InvariantCulture)
        : null;

    private static RangeConditionHeaderValue? ParseValidator(string? validator) =>
        validator is null ? null
        : validator.StartsWith('"') ? EntityTagHeaderValue.TryParse(validator, out var tag) ? new RangeConditionHeaderValue(tag) : null
        : DateTimeOffset.TryParseExact(validator, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? new RangeConditionHeaderValue(date)
        : null;
}

/// <summary>Fichier d'un partage réseau ou d'un disque.</summary>
internal sealed class FileOrigin(string path) : IDownloadOrigin
{
    public Task<OriginContent> OpenAsync(long offset, string? validator, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var version = File.GetLastWriteTimeUtc(path).ToString("O", CultureInfo.InvariantCulture);
            var start = offset <= stream.Length && (validator is null || validator == version) ? offset : 0;
            stream.Position = start;
            return Task.FromResult(new OriginContent(stream, start, stream.Length, version, Path.GetFileName(path), null));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException)
        {
            throw new DownloadException(DownloadErrorKind.NotFound, "Fichier introuvable à cet emplacement.", ex);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new DownloadException(DownloadErrorKind.Forbidden, "Accès refusé à cet emplacement.", ex);
        }
        catch (IOException ex)
        {
            throw new TransientDownloadException(new DownloadException(DownloadErrorKind.Network, "Partage réseau injoignable.", ex));
        }
    }
}
