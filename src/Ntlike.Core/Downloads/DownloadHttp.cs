using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;

namespace Ntlike.Core.Downloads;

/// <summary>Client HTTP des téléchargements et messages d'erreur communs.</summary>
public static class DownloadHttp
{
    /// <summary>Nom annoncé aux serveurs (<c>NTLike/0.1.0</c>).</summary>
    public static ProductInfoHeaderValue UserAgent { get; } = new("NTLike", ProductVersion());

    /// <summary>
    /// Client à garder pour toute la durée du programme : proxy du système avec les identifiants de la session, redirections,
    /// aucun délai global (chaque lecture a le sien).
    /// </summary>
    /// <param name="followRedirects">Faux pour lire la destination d'une redirection sans la suivre.</param>
    public static HttpClient CreateClient(bool followRedirects = true)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = followRedirects,
            MaxAutomaticRedirections = 10,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(30),
            DefaultProxyCredentials = CredentialCache.DefaultCredentials,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseCookies = false,
            UseProxy = true,
        };
        return Configure(new HttpClient(handler, disposeHandler: true));
    }

    /// <summary>Applique les réglages communs à un client.</summary>
    public static HttpClient Configure(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        client.Timeout = Timeout.InfiniteTimeSpan;
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(UserAgent.Product!));
        return client;
    }

    /// <summary>Lit une adresse http ou https ; null sinon.</summary>
    internal static Uri? ParseAddress(string? address) =>
        Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri : null;

    /// <summary>Première destination d'une redirection, sans la suivre ; null si l'adresse ne redirige pas ou n'existe plus.</summary>
    /// <exception cref="DownloadException">Serveur injoignable ou en erreur.</exception>
    internal static async Task<Uri?> GetRedirectAsync(HttpClient client, Uri address, CancellationToken cancellationToken)
    {
        try
        {
            // Un serveur peut refuser HEAD : la même demande part alors en GET, sans lire le contenu.
            foreach (var method in new[] { HttpMethod.Head, HttpMethod.Get })
            {
                using var request = new HttpRequestMessage(method, address);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.ProxyAuthenticationRequired
                    || (response.StatusCode >= HttpStatusCode.InternalServerError && response.StatusCode != HttpStatusCode.NotImplemented))
                {
                    throw FromStatus(response.StatusCode);
                }

                if (response.Headers.Location is { } location)
                {
                    return new Uri(address, location);
                }

                if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented or HttpStatusCode.BadRequest))
                {
                    return null;
                }
            }

            return null;
        }
        catch (Exception ex) when (IsNetworkError(ex))
        {
            throw FromNetwork(ex);
        }
    }

    /// <summary>Contenu d'un petit fichier.</summary>
    internal static async Task<byte[]> GetBytesAsync(HttpClient client, HttpRequestMessage request, long maxSize, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw FromStatus(response.StatusCode);
            }

            if (response.Content.Headers.ContentLength > maxSize)
            {
                throw TooLarge();
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (memory.Length + read > maxSize)
                {
                    throw TooLarge();
                }

                memory.Write(buffer, 0, read);
            }

            return memory.ToArray();
        }
        catch (Exception ex) when (IsNetworkError(ex))
        {
            throw FromNetwork(ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DownloadException(DownloadErrorKind.Network, "Le serveur ne répond pas.", ex);
        }

        static DownloadException TooLarge() => new(DownloadErrorKind.InvalidCatalog, "Fichier trop volumineux pour un catalogue Microsoft.");
    }

    /// <summary>Erreur de connexion, par opposition à une erreur de disque ou de programme.</summary>
    internal static bool IsNetworkError(Exception ex) => ex is HttpRequestException or SocketException or IOException or AuthenticationException;

    internal static DownloadException FromNetwork(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is AuthenticationException)
            {
                return new DownloadException(DownloadErrorKind.Network, "Connexion sécurisée refusée : vérifiez la date du poste et le proxy.", ex);
            }
        }

        if (ex is HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError } proxy)
        {
            return proxy.StatusCode == HttpStatusCode.ProxyAuthenticationRequired
                ? FromStatus(HttpStatusCode.ProxyAuthenticationRequired, ex)
                : new DownloadException(DownloadErrorKind.Network, "Le proxy refuse la connexion à ce serveur.", ex);
        }

        return ex is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError }
            ? new DownloadException(DownloadErrorKind.Network, "Serveur injoignable : vérifiez la connexion à Internet.", ex)
            : new DownloadException(DownloadErrorKind.Network, "Connexion perdue pendant le téléchargement.", ex);
    }

    internal static DownloadException FromStatus(HttpStatusCode status, Exception? inner = null) => status switch
    {
        HttpStatusCode.NotFound or HttpStatusCode.Gone => new(DownloadErrorKind.NotFound, "Fichier introuvable sur le serveur (404).", inner),
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
            new(DownloadErrorKind.Forbidden, $"Accès refusé par le serveur ({(int)status}) : l'adresse a peut-être expiré.", inner),
        HttpStatusCode.ProxyAuthenticationRequired => new(DownloadErrorKind.ProxyAuthentication, "Le proxy refuse la connexion (407).", inner),
        >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest =>
            new(DownloadErrorKind.InvalidAddress, "Redirection refusée par sécurité.", inner),
        _ => new(DownloadErrorKind.Server, $"Le serveur répond par une erreur ({(int)status}).", inner),
    };

    private static string ProductVersion()
    {
        var version = typeof(DownloadHttp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? version : version[..plus];
    }
}
