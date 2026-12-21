using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Erreur de validation d'un champ (<c>errors[]</c> d'une réponse RFC 9457).</summary>
public sealed record FogValidationError(string? Field, string? Code, string? Message);

/// <summary>
/// Erreur renvoyée par l'API FOG : réponse <c>application/problem+json</c> (RFC 9457) ou erreur OAuth 2.
/// Brancher sur <see cref="Code"/> (voir <see cref="FogProblemCodes"/>), jamais sur le texte. Le message ne contient aucun secret.
/// </summary>
public sealed class FogApiException : Exception
{
    /// <summary>Crée l'erreur à partir des champs de la réponse ; le message est composé en français, sans secret.</summary>
    public FogApiException(
        HttpStatusCode statusCode,
        string? code,
        string? title,
        string? detail,
        string? instance = null,
        string? problemType = null,
        string? requestId = null,
        IReadOnlyList<FogValidationError>? errors = null,
        TimeSpan? retryAfter = null,
        string? requiredScope = null,
        Exception? innerException = null)
        : base(BuildMessage(statusCode, code, title, detail, instance, errors, requiredScope), innerException)
    {
        StatusCode = statusCode;
        Code = code;
        Title = title;
        Detail = detail;
        Instance = instance;
        ProblemType = problemType;
        RequestId = requestId;
        Errors = errors ?? [];
        RetryAfter = retryAfter;
        RequiredScope = requiredScope;
    }

    /// <summary>Statut HTTP de la réponse.</summary>
    public HttpStatusCode StatusCode { get; }

    /// <summary>Code stable (ex. <c>auth.tls_required</c>, <c>resource.duplicate</c>, <c>invalid_client</c>).</summary>
    public string? Code { get; }

    /// <summary>Titre court du problème.</summary>
    public string? Title { get; }

    /// <summary>Détail (masqué par le serveur pour les erreurs 5xx).</summary>
    public string? Detail { get; }

    /// <summary>Référence de la requête (<c>urn:fog:request:&lt;id&gt;</c>), à citer à l'administrateur FOG.</summary>
    public string? Instance { get; }

    /// <summary>URI du type de problème.</summary>
    public string? ProblemType { get; }

    /// <summary>En-tête <c>FOG-Request-Id</c>.</summary>
    public string? RequestId { get; }

    /// <summary>Erreurs de validation par champ (vide si aucune).</summary>
    public IReadOnlyList<FogValidationError> Errors { get; }

    /// <summary>Délai demandé par le serveur (<c>Retry-After</c>).</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>Portée manquante (<c>WWW-Authenticate: Bearer error="insufficient_scope", scope="…"</c>).</summary>
    public string? RequiredScope { get; }

    /// <summary>Authentification absente ou refusée (401).</summary>
    public bool IsUnauthorized => StatusCode == HttpStatusCode.Unauthorized;

    /// <summary>Accès interdit (403).</summary>
    public bool IsForbidden => StatusCode == HttpStatusCode.Forbidden;

    /// <summary>Ressource introuvable (404).</summary>
    public bool IsNotFound => StatusCode == HttpStatusCode.NotFound;

    /// <summary>Conflit (409), par exemple tâche déjà active ou doublon.</summary>
    public bool IsConflict => StatusCode == HttpStatusCode.Conflict;

    /// <summary>Le serveur refuse les identifiants hors HTTPS.</summary>
    public bool IsTlsRequired => Code == FogProblemCodes.AuthTlsRequired;

    /// <summary>Jeton expiré ou invalide (un nouveau jeton OAuth peut résoudre le problème).</summary>
    public bool IsTokenRejected => Code is FogProblemCodes.AuthTokenExpired or FogProblemCodes.AuthTokenInvalid or FogProblemCodes.AuthTokenRevoked;

    /// <summary>Le serveur demande de réessayer plus tard (429 ou 503).</summary>
    public bool IsRetryable => StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable;

    /// <summary>Construit l'exception à partir d'une réponse HTTP en échec (lit le corps sans le journaliser).</summary>
    public static async Task<FogApiException> FromResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(response);
        var body = response.Content is null ? string.Empty : await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return FromResponse(response.StatusCode, body, response.Headers);
    }

    /// <summary>Construit l'exception à partir du statut, du corps et des en-têtes (fonction pure, testable).</summary>
    public static FogApiException FromResponse(HttpStatusCode statusCode, string? body, HttpResponseHeaders? headers = null)
    {
        string? code = null, title = null, detail = null, instance = null, type = null;
        var errors = new List<FogValidationError>();
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    code = GetString(root, "code");
                    title = GetString(root, "title");
                    detail = GetString(root, "detail");
                    instance = GetString(root, "instance");
                    type = GetString(root, "type");
                    var error = GetString(root, "error");
                    var errorDescription = GetString(root, "error_description");
                    if (errorDescription is not null)
                    {
                        // Erreur OAuth 2 : {"error":"invalid_client","error_description":"…"}.
                        code ??= error;
                        detail ??= errorDescription;
                    }
                    else if (error is not null)
                    {
                        // Forme historique {"error":"…"} : un code (sans espace, avec « _ » ou « . ») ou un message.
                        var looksLikeCode = !error.Contains(' ', StringComparison.Ordinal) && error.IndexOfAny(['_', '.']) > 0;
                        if (code is null && looksLikeCode)
                        {
                            code = error;
                        }
                        else if (!string.Equals(error, code, StringComparison.Ordinal))
                        {
                            detail ??= error;
                        }
                    }

                    if (root.TryGetProperty("errors", out var list) && list.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in list.EnumerateArray())
                        {
                            if (item.ValueKind == JsonValueKind.Object)
                            {
                                errors.Add(new FogValidationError(GetString(item, "field"), GetString(item, "code"), GetString(item, "message")));
                            }
                        }
                    }
                }
            }
            catch (JsonException)
            {
                detail = Truncate(body.Trim(), 300);
            }
        }

        string? requestId = null;
        TimeSpan? retryAfter = null;
        string? scope = null;
        if (headers is not null)
        {
            if (headers.TryGetValues("FOG-Request-Id", out var ids))
            {
                requestId = ids.FirstOrDefault();
            }

            if (headers.RetryAfter is { } retry)
            {
                retryAfter = retry.Delta ?? (retry.Date is { } date ? date - DateTimeOffset.UtcNow : null);
                if (retryAfter < TimeSpan.Zero)
                {
                    retryAfter = TimeSpan.Zero;
                }
            }

            scope = ParseRequiredScope(headers.WwwAuthenticate);
        }

        if (requestId is null && instance is not null && instance.StartsWith("urn:fog:request:", StringComparison.OrdinalIgnoreCase))
        {
            requestId = instance["urn:fog:request:".Length..];
        }

        return new FogApiException(statusCode, code, title, detail, instance, type, requestId, errors, retryAfter, scope);
    }

    /// <summary>Extrait la portée manquante d'un en-tête <c>WWW-Authenticate: Bearer error="insufficient_scope", scope="…"</c>.</summary>
    internal static string? ParseRequiredScope(HttpHeaderValueCollection<AuthenticationHeaderValue> challenges)
    {
        foreach (var challenge in challenges)
        {
            if (!string.Equals(challenge.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) || challenge.Parameter is not { } parameter
                || !parameter.Contains("insufficient_scope", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            const string marker = "scope=\"";
            var start = parameter.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (start >= 0)
            {
                start += marker.Length;
                var end = parameter.IndexOf('"', start);
                if (end > start)
                {
                    return parameter[start..end];
                }
            }
        }

        return null;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            }
            : null;

    private static string Truncate(string text, int length) => text.Length <= length ? text : text[..length] + "…";

    private static string BuildMessage(HttpStatusCode status, string? code, string? title, string? detail, string? instance, IReadOnlyList<FogValidationError>? errors, string? scope)
    {
        var text = $"Erreur de l'API FOG ({(int)status}{(code is null ? string.Empty : " " + code)})";
        var explanation = Explain(code, status, scope);
        var reason = detail ?? title;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            text += " : " + reason;
        }

        if (explanation is not null)
        {
            text += " — " + explanation;
        }

        if (errors is { Count: > 0 })
        {
            text += " (" + string.Join("; ", errors.Select(e => $"{e.Field}: {e.Message ?? e.Code}")) + ")";
        }

        if (!string.IsNullOrWhiteSpace(instance))
        {
            text += $" [référence {instance}]";
        }

        return text;
    }

    private static string? Explain(string? code, HttpStatusCode status, string? scope) => code switch
    {
        FogProblemCodes.AuthTlsRequired => "le serveur n'accepte les identifiants qu'en HTTPS.",
        FogProblemCodes.AuthTokenExpired => "le jeton a expiré.",
        FogProblemCodes.AuthTokenInvalid => "le jeton n'est pas valide.",
        FogProblemCodes.AuthTokenRevoked => "le jeton a été révoqué.",
        FogProblemCodes.AuthNetworkDenied => "le réseau d'origine n'est pas autorisé pour ce rôle.",
        FogProblemCodes.ResourceDuplicate => "un objet portant ce nom ou cette adresse MAC existe déjà.",
        FogProblemCodes.RequestPreconditionFailed => "l'objet a été modifié entre-temps (If-Match).",
        FogProblemCodes.RateLimitExceeded or FogProblemCodes.RateLimitAuthFailures => "trop de requêtes ; réessayez plus tard.",
        FogProblemCodes.ServerBusy => "le serveur est occupé ; réessayez plus tard.",
        FogProblemCodes.OAuthInvalidClient => "identifiant ou secret du client OAuth refusé.",
        FogProblemCodes.OAuthInvalidScope => "portée OAuth refusée.",
        _ when scope is not null => $"portée manquante : {scope}.",
        _ when (int)status >= 500 => "erreur interne du serveur (détail masqué) ; citez la référence à l'administrateur FOG.",
        _ => null,
    };
}

/// <summary>Motif de refus d'une tâche avant son envoi.</summary>
public enum FogPreconditionReason
{
    /// <summary>L'hôte n'existe pas.</summary>
    HostNotFound,
    /// <summary>L'hôte n'a pas d'image associée.</summary>
    HostWithoutImage,
    /// <summary>L'image associée n'existe pas.</summary>
    ImageNotFound,
    /// <summary>L'image associée est désactivée.</summary>
    ImageDisabled,
    /// <summary>L'hôte a déjà une tâche active.</summary>
    HostHasActiveTask,
    /// <summary>Le groupe n'existe pas.</summary>
    GroupNotFound,
    /// <summary>Le groupe n'a aucun membre.</summary>
    GroupEmpty,
}

/// <summary>
/// Condition préalable non remplie, vérifiée avant de créer une tâche (le serveur renverrait une erreur 500 au détail masqué).
/// </summary>
public sealed class FogPreconditionException : Exception
{
    /// <summary>Crée l'erreur avec son motif, un message français et, le cas échéant, la tâche active en cause.</summary>
    public FogPreconditionException(FogPreconditionReason reason, string message, int? activeTaskId = null)
        : base(message)
    {
        Reason = reason;
        ActiveTaskId = activeTaskId;
    }

    /// <summary>Motif du refus.</summary>
    public FogPreconditionReason Reason { get; }

    /// <summary>Tâche active de l'hôte (pour <see cref="FogPreconditionReason.HostHasActiveTask"/>).</summary>
    public int? ActiveTaskId { get; }
}

/// <summary>Échec de vérification du certificat de l'autorité de FOG (empreinte épinglée).</summary>
public sealed class FogCertificateException : Exception
{
    /// <summary>Crée l'erreur avec un message français et l'exception d'origine éventuelle.</summary>
    public FogCertificateException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
