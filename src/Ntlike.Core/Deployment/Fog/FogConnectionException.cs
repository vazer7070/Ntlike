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
                $"Le serveur « {server.Host} » est introuvable : ce nom n'est pas résolu. Vérifiez l'adresse de FOG et le DNS.",
            HttpRequestError.ConnectionError when socket == SocketError.ConnectionRefused =>
                $"{endpoint} refuse la connexion : vérifiez l'adresse, le port et que le serveur web de FOG est démarré.",
            HttpRequestError.ConnectionError when socket is SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable =>
                $"{endpoint} ne répond pas : vérifiez l'adresse, le réseau et le pare-feu.",
            HttpRequestError.SecureConnectionError =>
                $"Connexion chiffrée impossible avec {endpoint} : ce port n'est peut-être pas celui du HTTPS de FOG ({Innermost(cause).Message})",
            HttpRequestError.InvalidResponse or HttpRequestError.ResponseEnded =>
                $"{endpoint} n'a pas répondu comme un serveur web : vérifiez l'adresse, le port et le protocole (http ou https).",
            _ => $"Connexion à {endpoint} impossible : {Innermost(cause).Message}",
        };
        return new(cause.HttpRequestError, message, cause);
    }

    /// <summary>Délai de réponse dépassé.</summary>
    internal static FogConnectionException FromTimeout(FogServerAddress server, TimeSpan timeout, Exception cause) =>
        new(HttpRequestError.ConnectionError, $"{server.Host}:{server.WebRootUri.Port} n'a pas répondu en {timeout.TotalSeconds:0} s : vérifiez l'adresse, le réseau et la charge du serveur.", cause);

    private static string DescribeCertificate(FogServerAddress server, SslPolicyErrors errors, bool pinned)
    {
        if ((errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0)
        {
            return $"Le certificat du serveur n'est pas établi pour « {server.Host} » : utilisez un nom qui y figure, ou renouvelez le certificat de FOG avec ce nom.";
        }

        return pinned
            ? "Le certificat du serveur ne dépend pas de l'autorité épinglée (CaFingerprint) : connexion refusée. Si l'autorité de FOG a été "
                + "recréée, vérifiez sa nouvelle empreinte dans FOG Configuration > Certificates, ligne Root."
            : "Le certificat du serveur n'est pas reconnu par cet ordinateur. FOG utilise sa propre autorité de certification : épinglez son "
                + "empreinte SHA-256 (CaFingerprint ; elle est affichée dans FOG Configuration > Certificates, ligne Root) ou installez cette "
                + "autorité sur l'ordinateur.";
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
