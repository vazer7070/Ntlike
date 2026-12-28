using System.Text.Json.Serialization;

namespace Ntlike.Core.Security;

/// <summary>Mode de stockage d'un secret dans un preset.</summary>
public enum SecretStorage
{
    /// <summary>Texte en clair (déconseillé : le preset contient le mot de passe).</summary>
    Plain,

    /// <summary>Chiffré par un protecteur (DPAPI utilisateur/machine sous Windows). Non portable entre machines/comptes.</summary>
    Protected,

    /// <summary>Lu dans une variable d'environnement au moment de la construction (nom dans <see cref="SecretValue.Data"/>).</summary>
    Environment,

    /// <summary>Demandé à l'utilisateur au moment de la construction.</summary>
    Prompt,
}

/// <summary>Valeur secrète (mot de passe, jeton d'API) référencée par un preset.</summary>
public sealed class SecretValue
{
    public SecretStorage Storage { get; set; } = SecretStorage.Plain;

    /// <summary>Texte clair, charge utile chiffrée (base64), nom de variable d'environnement ou libellé de saisie selon <see cref="Storage"/>.</summary>
    public string? Data { get; set; }

    /// <summary>Identifiant du protecteur pour <see cref="SecretStorage.Protected"/> (ex. <c>dpapi-user</c>).</summary>
    public string? Protector { get; set; }

    [JsonIgnore]
    public bool IsEmpty => Storage switch
    {
        SecretStorage.Prompt => false,
        _ => string.IsNullOrEmpty(Data),
    };

    public static SecretValue FromPlain(string value) => new() { Storage = SecretStorage.Plain, Data = value };

    public static SecretValue FromEnvironment(string variableName) => new() { Storage = SecretStorage.Environment, Data = variableName };

    public static SecretValue PromptAtBuild(string? label = null) => new() { Storage = SecretStorage.Prompt, Data = label };

    public static SecretValue FromProtected(string protectorId, string payload) =>
        new() { Storage = SecretStorage.Protected, Protector = protectorId, Data = payload };

    public override string ToString() => Storage switch
    {
        SecretStorage.Plain => "(clair)",
        SecretStorage.Protected => $"(chiffré : {Protector})",
        SecretStorage.Environment => $"(variable d'environnement : {Data})",
        SecretStorage.Prompt => "(demandé à la construction)",
        _ => "(?)",
    };
}

/// <summary>Chiffre/déchiffre des secrets (implémentation DPAPI dans Ntlike.Platform.Windows).</summary>
public interface ISecretProtector
{
    /// <summary>Identifiant stocké dans <see cref="SecretValue.Protector"/>.</summary>
    string Id { get; }

    /// <summary>Faux si le protecteur n'est pas utilisable sur cet hôte (ex. DPAPI hors Windows).</summary>
    bool IsAvailable { get; }

    string Protect(string plainText);

    string Unprotect(string payload);
}

/// <summary>Résout un <see cref="SecretValue"/> en texte clair au moment de la construction.</summary>
public interface ISecretResolver
{
    /// <summary>Retourne le secret en clair, ou null si <paramref name="secret"/> est null/vide.</summary>
    /// <param name="secret">Secret à résoudre.</param>
    /// <param name="purpose">Libellé lisible (ex. « Mot de passe du compte de jonction ») utilisé pour la saisie et les erreurs.</param>
    /// <exception cref="SecretResolutionException">Le secret ne peut pas être résolu.</exception>
    string? Resolve(SecretValue? secret, string purpose);

    /// <inheritdoc cref="Resolve(SecretValue?, string)"/>
    /// <param name="path">Chemin du secret dans le preset ; null s'il n'est pas connu.</param>
    string? Resolve(SecretValue? secret, string purpose, string? path) => Resolve(secret, purpose);

    /// <summary>Vrai si <paramref name="value"/> tient lieu du secret (aperçu, vérification) : son contenu ne doit pas être jugé.</summary>
    bool IsPlaceholder(string value) => false;
}

public sealed class SecretResolutionException : Exception
{
    public SecretResolutionException(string message)
        : base(message)
    {
    }

    public SecretResolutionException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>Résolveur standard : clair, variable d'environnement, protecteurs enregistrés et saisie (mise en cache par libellé).</summary>
public sealed class SecretResolver : ISecretResolver
{
    private readonly IReadOnlyDictionary<string, ISecretProtector> _protectors;
    private readonly Func<string, string?>? _prompt;
    private readonly Func<string, string?> _environment;
    private readonly Dictionary<string, string?> _promptCache = new(StringComparer.Ordinal);

    public SecretResolver(
        IEnumerable<ISecretProtector>? protectors = null,
        Func<string, string?>? prompt = null,
        Func<string, string?>? environment = null)
    {
        _protectors = (protectors ?? []).ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        _prompt = prompt;
        _environment = environment ?? System.Environment.GetEnvironmentVariable;
    }

    /// <summary>Résolveur sans protecteur ni saisie (tests, génération multiplateforme).</summary>
    public static SecretResolver Basic { get; } = new();

    public string? Resolve(SecretValue? secret, string purpose)
    {
        if (secret is null)
        {
            return null;
        }

        switch (secret.Storage)
        {
            case SecretStorage.Plain:
                return string.IsNullOrEmpty(secret.Data) ? null : secret.Data;

            case SecretStorage.Environment:
                if (string.IsNullOrWhiteSpace(secret.Data))
                {
                    throw new SecretResolutionException($"{purpose} : aucun nom de variable d'environnement n'est indiqué.");
                }

                return _environment(secret.Data)
                    ?? throw new SecretResolutionException($"{purpose} : la variable d'environnement « {secret.Data} » n'est pas définie.");

            case SecretStorage.Protected:
                if (secret.Protector is null || !_protectors.TryGetValue(secret.Protector, out var protector))
                {
                    throw new SecretResolutionException($"{purpose} : protecteur « {secret.Protector} » indisponible sur cet ordinateur.");
                }

                if (!protector.IsAvailable)
                {
                    throw new SecretResolutionException($"{purpose} : le protecteur « {protector.Id} » n'est pas utilisable ici.");
                }

                try
                {
                    return protector.Unprotect(secret.Data ?? string.Empty);
                }
                catch (Exception ex) when (ex is not SecretResolutionException)
                {
                    throw new SecretResolutionException(
                        $"{purpose} : impossible de déchiffrer le secret (preset créé sur un autre ordinateur ou par un autre utilisateur ?).",
                        ex);
                }

            case SecretStorage.Prompt:
                var key = purpose + "|" + secret.Data;
                if (_promptCache.TryGetValue(key, out var cached))
                {
                    return cached;
                }

                if (_prompt is null)
                {
                    throw new SecretResolutionException($"{purpose} : saisie requise mais aucune interface de saisie n'est disponible.");
                }

                var value = _prompt(secret.Data ?? purpose);
                _promptCache[key] = value;
                return value;

            default:
                throw new SecretResolutionException($"{purpose} : mode de stockage inconnu.");
        }
    }
}
