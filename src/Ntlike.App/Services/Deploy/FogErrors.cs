using System.Net.Sockets;
using System.Security.Cryptography;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Security;

namespace Ntlike.App.Services.Deploy;

/// <summary>Erreur en une ligne, et ce que le serveur ou le système en dit.</summary>
public sealed record FogError(string Message, string? Detail = null);

/// <summary>Traduction des erreurs du serveur FOG, du réseau et de SSH.</summary>
public static class FogErrors
{
    /// <summary>Erreur attendue d'une opération : elle est montrée, l'application continue.</summary>
    public static bool IsExpected(Exception exception) => exception
        is FogApiException
        or FogCertificateException
        or FogPreconditionException
        or FogServerShellException
        or SecretResolutionException
        or HttpRequestException
        or SocketException
        or IOException
        or InvalidDataException
        or UnauthorizedAccessException
        or TimeoutException
        or InvalidOperationException
        or ArgumentException
        or FormatException
        or NotSupportedException
        or CryptographicException
        or System.Text.Json.JsonException
        or System.ComponentModel.Win32Exception
        or OperationCanceledException;

    public static FogError Describe(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is FogApiException api)
        {
            return new FogError(Describe(api), Detail(api));
        }

        if (exception is OperationCanceledException)
        {
            return new FogError("Le serveur n'a pas répondu à temps.", exception.Message);
        }

        var lines = Lines(exception.Message);
        var message = lines.Length == 0 ? exception.GetType().Name : lines[0];
        if (exception is FogCertificateException { InnerException: HttpRequestException or OperationCanceledException } && message.Split(" : ", 2) is [_, var cause])
        {
            // Serveur injoignable pendant la lecture de son autorité : seule la cause compte.
            message = cause;
        }

        var detail = lines.Skip(1).Concat(Causes(exception)).Distinct(StringComparer.Ordinal).Where(l => !message.Contains(l, StringComparison.Ordinal)).ToList();
        return new FogError(message, detail.Count == 0 ? null : string.Join(Environment.NewLine, detail));
    }

    private static string Describe(FogApiException error)
    {
        if (error.IsTlsRequired)
        {
            return "FOG exige une adresse en https.";
        }

        if (error.IsUnauthorized)
        {
            return error.Code == FogProblemCodes.AuthTokenExpired ? "Le jeton FOG a expiré." : "FOG refuse ces identifiants.";
        }

        if (error.IsForbidden)
        {
            return error.RequiredScope is { Length: > 0 } scope ? $"Ce compte FOG n'a pas le droit « {scope} »." : "Ce compte FOG n'a pas ce droit.";
        }

        if (error.Errors.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e.Message ?? e.Field)) is { } field)
        {
            return "FOG refuse la demande : " + string.Join(", ", new[] { field.Field, field.Message }.Where(t => !string.IsNullOrWhiteSpace(t))) + ".";
        }

        return error switch
        {
            { Code: FogProblemCodes.ResourceDuplicate } => "Ce nom existe déjà sur le serveur FOG.",
            { IsNotFound: true } => "Introuvable sur le serveur FOG.",
            { IsRetryable: true } => "Le serveur FOG est occupé.",
            _ => $"FOG a répondu par une erreur ({(int)error.StatusCode}).",
        };
    }

    private static string Detail(FogApiException error) => string.Join(
        Environment.NewLine,
        new[]
        {
            error.Message,
            error.Code is null ? null : "Code : " + error.Code,
            error.RequestId is null ? null : "Requête : " + error.RequestId,
        }.OfType<string>());

    private static string[] Lines(string text) => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IEnumerable<string> Causes(Exception exception)
    {
        for (var cause = exception.InnerException; cause is not null; cause = cause.InnerException)
        {
            foreach (var line in Lines(cause.Message))
            {
                yield return line;
            }
        }
    }
}
