using System.Net.Security;
using System.Net.Sockets;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>
/// Serveur FOG injoignable ou connexion refusée (nom, réseau, certificat, délai). Le message, en français, dit quoi vérifier ;
/// la cause d'origine, en anglais ou dans la langue de Windows, reste dans <see cref="Exception.InnerException"/>.
/// </summary>
public sealed class FogConnectionException : HttpRequestException
{
    private FogConnectionException(HttpRequestError error, string message, Exception? cause)
        : base(error, message, cause)
    {
    }

    /// <summary>
    /// Le certificat du serveur a été refusé : autorité inconnue, autre autorité que celle épinglée ou nom différent.
    /// <see cref="FogApiClient.ReadPublishedAuthorityAsync"/> donne l'empreinte à vérifier puis à épingler.
    /// </summary>
    public bool IsCertificateError { get; private init; }

    /// <summary>Traduit l'échec d'une requête.</summary>
    /// <param name="server">Serveur appelé.</param>
    /// <param name="cause">Erreur de <see cref="HttpClient"/>.</param>
    /// <param name="certificateErrors">Erreurs relevées pendant la validation du certificat ; null si aucun certificat n'a été refusé.</param>
    /// <param name="pinned">L'autorité de FOG est épinglée.</param>
    internal static FogConnectionException FromRequest(FogServerAddress server, HttpRequestException cause, SslPolicyErrors? certificateErrors = null, bool pinned = false)
    {
        if (cause is FogConnectionException known)
        {
            return known;
        }

        var endpoint = $"{server.Host}:{server.WebRootUri.Port}";
        if (certificateErrors is { } errors)
        {
            return new(HttpRequestError.SecureConnectionError, DescribeCertificate(server, errors, pinned), cause) { IsCertificateError = true };
        }

        var socket = Find<SocketException>(cause)?.SocketErrorCode;
        var message = cause.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError =>
                $"Le serveur « {server.Host} » est introuvable : vérifiez l'adresse et le DNS.",
            HttpRequestError.ConnectionError when socket == SocketError.ConnectionRefused =>
                $"{endpoint} refuse la connexion : vérifiez l'adresse, le port et le serveur web de FOG.",
            HttpRequestError.ConnectionError when socket is SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable =>
                $"{endpoint} ne répond pas : vérifiez l'adresse, le réseau et le pare-feu.",
            HttpRequestError.SecureConnectionError =>
                $"Connexion chiffrée impossible avec {endpoint} : {Innermost(cause).Message}",
            HttpRequestError.InvalidResponse or HttpRequestError.ResponseEnded =>
                $"{endpoint} n'a pas répondu comme un serveur web : vérifiez le port et http ou https.",
            _ => $"Connexion à {endpoint} impossible : {Innermost(cause).Message}",
        };
        return new(cause.HttpRequestError, message, cause);
    }

    /// <summary>Délai de réponse dépassé.</summary>
    internal static FogConnectionException FromTimeout(FogServerAddress server, TimeSpan timeout, Exception cause) =>
        new(HttpRequestError.ConnectionError, $"{server.Host}:{server.WebRootUri.Port} n'a pas répondu en {timeout.TotalSeconds:0} s.", cause);

    private static string DescribeCertificate(FogServerAddress server, SslPolicyErrors errors, bool pinned)
    {
        if ((errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0)
        {
            return $"Le certificat du serveur n'est pas établi pour « {server.Host} ».";
        }

        return pinned
            ? "Le certificat du serveur ne dépend pas de l'autorité épinglée : vérifiez son empreinte dans FOG."
            : "Le certificat du serveur n'est pas reconnu : indiquez l'empreinte de l'autorité (FOG Configuration > Certificates).";
    }

    private static T? Find<T>(Exception? exception)
        where T : Exception
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is T found)
            {
                return found;
            }
        }

        return null;
    }

    private static Exception Innermost(Exception exception)
    {
        while (exception.InnerException is { } inner)
        {
            exception = inner;
        }

        return exception;
    }
}
