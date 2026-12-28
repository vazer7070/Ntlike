using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Identifiants de l'API FOG (hiérarchie fermée). Les secrets restent des <see cref="SecretValue"/> jusqu'à leur emploi.</summary>
public abstract class FogCredentials
{
    private protected FogCredentials()
    {
    }

    /// <summary>Choisit les identifiants d'après le preset (voir <see cref="FogAuthMode"/>) ; null si aucun n'est renseigné.</summary>
    /// <exception cref="InvalidOperationException">Le mode demandé n'a pas les valeurs nécessaires.</exception>
    public static FogCredentials? FromPreset(FogOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        static bool Has(SecretValue? secret) => secret is not null && !secret.IsEmpty;

        switch (options.AuthMode)
        {
            case FogAuthMode.BearerToken:
                return Has(options.ApiToken)
                    ? new FogBearerTokenCredentials { Token = options.ApiToken! }
                    : throw new InvalidOperationException("Authentification par jeton porteur demandée sans jeton d'API.");
            case FogAuthMode.OAuthClientCredentials:
                return !string.IsNullOrWhiteSpace(options.OAuthClientId) && Has(options.OAuthClientSecret)
                    ? new FogOAuthClientCredentials { ClientId = options.OAuthClientId.Trim(), ClientSecret = options.OAuthClientSecret!, Scope = options.OAuthScope }
                    : throw new InvalidOperationException("Authentification OAuth demandée sans identifiant ou secret de client.");
            case FogAuthMode.LegacyTokens:
                return Has(options.ApiToken) && Has(options.UserToken)
                    ? new FogLegacyTokenCredentials { ApiToken = options.ApiToken!, UserToken = options.UserToken! }
                    : throw new InvalidOperationException("Authentification historique demandée sans les deux jetons (API et utilisateur).");
            default:
                if (!string.IsNullOrWhiteSpace(options.OAuthClientId) && Has(options.OAuthClientSecret))
                {
                    return new FogOAuthClientCredentials { ClientId = options.OAuthClientId.Trim(), ClientSecret = options.OAuthClientSecret!, Scope = options.OAuthScope };
                }

                if (Has(options.ApiToken) && Has(options.UserToken) && !LooksLikeBearer(options.ApiToken!))
                {
                    return new FogLegacyTokenCredentials { ApiToken = options.ApiToken!, UserToken = options.UserToken! };
                }

                return Has(options.ApiToken) ? new FogBearerTokenCredentials { Token = options.ApiToken! } : null;
        }
    }

    /// <summary>Jetons du preset qu'une commande de NTLike lira pour joindre l'API ; aucun sans serveur.</summary>
    internal static IReadOnlyList<HostedSecret> SecretsOf(FogOptions options, ISecretResolver resolver) => string.IsNullOrWhiteSpace(options.ServerUrl) ? [] :
    [
        .. HostedSecret.Of("deployment.fog.apiToken", "Jeton d'API FOG", options.ApiToken, resolver),
        .. HostedSecret.Of("deployment.fog.userToken", "Jeton d'API de l'utilisateur FOG", options.UserToken, resolver),
        .. HostedSecret.Of("deployment.fog.oAuthClientSecret", "Secret du client OAuth FOG", options.OAuthClientSecret, resolver),
    ];

    /// <summary>Jeton en clair commençant par <c>fog_</c> (forme des jetons porteurs de FOG 1.8).</summary>
    private static bool LooksLikeBearer(SecretValue token) =>
        token.Storage == SecretStorage.Plain && token.Data?.StartsWith("fog_", StringComparison.Ordinal) == true;
}

/// <summary>Jeton porteur (<c>Authorization: Bearer fog_…</c>), méthode recommandée par FOG 1.8.</summary>
public sealed class FogBearerTokenCredentials : FogCredentials
{
    /// <summary>Jeton porteur (secret, résolu au moment de la requête).</summary>
    public required SecretValue Token { get; init; }

    /// <summary>Description sans la valeur du secret (seul le mode de stockage est indiqué).</summary>
    public override string ToString() => "Jeton porteur " + Token;
}

/// <summary>Client OAuth 2 <c>client_credentials</c> (<c>POST oauth/token</c>, jeton mis en cache jusqu'à son expiration).</summary>
public sealed class FogOAuthClientCredentials : FogCredentials
{
    /// <summary>Identifiant du client OAuth.</summary>
    public required string ClientId { get; init; }

    /// <summary>Secret du client OAuth (résolu au moment de la demande de jeton).</summary>
    public required SecretValue ClientSecret { get; init; }

    /// <summary>Portées séparées par des espaces ; null = portées du client.</summary>
    public string? Scope { get; init; }

    /// <summary>Description sans la valeur du secret (seul le mode de stockage est indiqué).</summary>
    public override string ToString() => $"Client OAuth {ClientId} " + ClientSecret;
}

/// <summary>Paire historique <c>fog-api-token</c> + <c>fog-user-token</c> (valeurs base64 envoyées telles qu'affichées par FOG).</summary>
public sealed class FogLegacyTokenCredentials : FogCredentials
{
    /// <summary>Jeton d'API du serveur (en-tête <c>fog-api-token</c>).</summary>
    public required SecretValue ApiToken { get; init; }

    /// <summary>Jeton de l'utilisateur (en-tête <c>fog-user-token</c>).</summary>
    public required SecretValue UserToken { get; init; }

    /// <summary>Description sans la valeur des secrets (seul le mode de stockage est indiqué).</summary>
    public override string ToString() => "Jetons historiques " + ApiToken + " " + UserToken;
}

/// <summary>Configuration de <see cref="FogApiClient"/> (copiable avec <c>with</c>).</summary>
public sealed record FogApiClientOptions
{
    /// <summary>Adresse du serveur (racine web et base <c>…/api/v1/</c>).</summary>
    public required FogServerAddress Server { get; init; }

    /// <summary>Identifiants ; null = accès anonyme (routes publiques comme <c>system/info</c>).</summary>
    public FogCredentials? Credentials { get; init; }

    /// <summary>Résolution des secrets des identifiants.</summary>
    public ISecretResolver Secrets { get; init; } = SecretResolver.Basic;

    /// <summary>Autorise l'envoi des identifiants en HTTP (avertissement consigné) ; refusé sinon.</summary>
    public bool AllowInsecureHttp { get; init; }

    /// <summary>Empreinte SHA-256 de la racine de FOG à épingler.</summary>
    public string? PinnedCaFingerprint { get; init; }

    /// <summary>Certificat de la racine épinglée, déjà vérifié (voir <see cref="FogApiClient.DownloadPinnedCaAsync"/>).</summary>
    public X509Certificate2? PinnedCaCertificate { get; init; }

    /// <summary>Accepte tout certificat (déconseillé ; ignoré si une empreinte est épinglée).</summary>
    public bool IgnoreCertificateErrors { get; init; }

    /// <summary>Reçoit les avertissements (français, sans secret).</summary>
    public Action<string>? Warning { get; init; }

    /// <summary>Délai maximal d'une requête HTTP (100 secondes par défaut), allongé selon la taille d'un fichier envoyé.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(100);

    /// <summary>Nouvelles tentatives sur 429 / 503 (en respectant <c>Retry-After</c>).</summary>
    public int MaxRetries { get; init; } = 3;

    /// <summary>Délai maximal entre deux tentatives.</summary>
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Attente (injectable pour les tests).</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    /// <summary>Horloge (expiration des jetons OAuth, délais d'attente).</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Génère la valeur de l'en-tête <c>Idempotency-Key</c> des requêtes POST (ASCII imprimable, 1 à 255 caractères).</summary>
    public Func<string> IdempotencyKeyFactory { get; init; } = () => Guid.NewGuid().ToString("N");

    /// <summary>Valeur de l'en-tête <c>User-Agent</c>.</summary>
    public string UserAgent { get; init; } = "NTLike";

    /// <summary>Marge de renouvellement d'un jeton OAuth avant son expiration.</summary>
    public TimeSpan TokenRefreshMargin { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Empreinte effectivement épinglée : celle configurée, sinon celle de <see cref="PinnedCaCertificate"/>.</summary>
    public string? EffectivePinnedFingerprint =>
        PinnedCaFingerprint ?? (PinnedCaCertificate is { } certificate ? FogCertificatePinning.ComputeFingerprint(certificate) : null);

    /// <summary>
    /// Configuration d'après le preset (adresse, identifiants, HTTP, épinglage). Si <see cref="FogOptions.CaCertificatePath"/>
    /// est renseigné, le certificat est lu (exécution, pas planification) et doit correspondre à l'empreinte éventuelle.
    /// </summary>
    /// <exception cref="FormatException">URL du serveur ou empreinte invalide.</exception>
    /// <exception cref="FogCertificateException">Certificat illisible ou d'empreinte différente.</exception>
    public static FogApiClientOptions FromPreset(FogOptions options, ISecretResolver? secrets = null, Action<string>? warning = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        string? fingerprint = null;
        if (!string.IsNullOrWhiteSpace(options.CaFingerprint))
        {
            fingerprint = FogCertificatePinning.NormalizeFingerprint(options.CaFingerprint);
        }

        X509Certificate2? root = null;
        if (!string.IsNullOrWhiteSpace(options.CaCertificatePath))
        {
            root = LoadCaCertificate(options.CaCertificatePath.Trim(), fingerprint);
        }

        return new FogApiClientOptions
        {
            Server = FogServerAddress.Parse(options.ServerUrl),
            Credentials = FogCredentials.FromPreset(options),
            Secrets = secrets ?? SecretResolver.Basic,
            AllowInsecureHttp = options.AllowInsecureHttp,
            PinnedCaFingerprint = fingerprint,
            PinnedCaCertificate = root,
            IgnoreCertificateErrors = options.IgnoreCertificateErrors,
            Warning = warning,
        };
    }

    private static X509Certificate2 LoadCaCertificate(string path, string? fingerprint)
    {
        X509Certificate2 certificate;
        try
        {
            certificate = FogCertificatePinning.LoadCertificate(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            throw new FogCertificateException($"Impossible de lire le certificat de l'autorité de FOG « {path} » : {ex.Message}", ex);
        }

        if (fingerprint is not null && !FogCertificatePinning.MatchesFingerprint(certificate, fingerprint))
        {
            certificate.Dispose();
            throw new FogCertificateException($"Le certificat « {path} » ne correspond pas à l'empreinte indiquée.");
        }

        return certificate;
    }
}

/// <summary>Réponse du point <c>oauth/token</c>.</summary>
internal sealed class FogOAuthToken
{
    [JsonPropertyName("access_token")]
    public string? AccessToken { get; set; }

    [JsonPropertyName("token_type")]
    public string? TokenType { get; set; }

    [JsonPropertyName("expires_in")]
    public int? ExpiresIn { get; set; }

    [JsonPropertyName("scope")]
    public string? Scope { get; set; }
}

/// <summary>Résultat de l'attente d'une tâche.</summary>
public enum FogTaskOutcome
{
    /// <summary>Tâche terminée avec succès.</summary>
    Completed,
    /// <summary>Tâche annulée.</summary>
    Cancelled,
    /// <summary>Tâche en échec.</summary>
    Failed,
    /// <summary>Délai d'attente écoulé avant la fin de la tâche (la tâche continue sur le serveur).</summary>
    TimedOut,

    /// <summary>La tâche n'existe plus (ou n'est pas visible avec ces droits).</summary>
    NotFound,
}

/// <summary>Progression d'une tâche (rapportée à chaque interrogation).</summary>
public sealed record FogTaskProgress(
    int TaskId,
    int? StateId,
    string State,
    int? Percent,
    string? TimeElapsed,
    string? TimeRemaining,
    string? DataCopied,
    string? DataTotal,
    string? Bpm)
{
    internal static FogTaskProgress From(int taskId, FogTask task) => new(
        taskId,
        task.StateId,
        FogTaskStates.Describe(task.StateId),
        task.Pct,
        task.TimeElapsed,
        task.TimeRemaining,
        task.DataCopied,
        task.DataTotal,
        task.Bpm);
}

/// <summary>Résultat final de <see cref="FogApiClient.WaitForTaskAsync"/>.</summary>
public sealed record FogTaskResult(FogTaskOutcome Outcome, FogTask? LastState);

/// <summary>Autorité de certification publiée par un serveur FOG, à vérifier avant de l'épingler.</summary>
/// <param name="Fingerprint">Empreinte SHA-256 (64 chiffres hexadécimaux), valeur de <c>CaFingerprint</c>.</param>
/// <param name="Name">Nom de l'autorité.</param>
/// <param name="ExpiresAt">Fin de validité (UTC).</param>
public sealed record FogPublishedAuthority(string Fingerprint, string Name, DateTime ExpiresAt);

/// <summary>Résultat d'un test de connexion.</summary>
/// <param name="Version">Version de FOG.</param>
/// <param name="Identity">Réponse de <c>whoami</c> : identité du serveur ; null sans identifiants.</param>
public sealed record FogConnectionInfo(string? Version, System.Text.Json.JsonElement? Identity)
{
    /// <summary>Nom du serveur FOG, s'il le publie (<c>NET_hostname</c>).</summary>
    public string? ServerName =>
        Identity is { ValueKind: System.Text.Json.JsonValueKind.Object } identity
        && identity.TryGetProperty("NET_hostname", out var name)
        && name.ValueKind == System.Text.Json.JsonValueKind.String
        && name.GetString() is { Length: > 0 } text
            ? text
            : null;
}
