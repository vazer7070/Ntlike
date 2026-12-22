using Ntlike.Core.Execution;
using Ntlike.Core.Security;
using Spectre.Console;

namespace Ntlike.Cli.Planning;

/// <summary>Traitement des secrets du preset par une commande.</summary>
internal enum SecretMode
{
    /// <summary>Valeurs fictives : aucun secret n'est lu, demandé ni déchiffré (aperçu, contrôle, script sans contenu sensible).</summary>
    Placeholder,

    /// <summary>Valeurs réelles : variables d'environnement, protecteurs et saisie masquée.</summary>
    Resolve,
}

/// <summary>Résolution des secrets d'une commande : les valeurs résolues sont mémorisées pour être masquées partout.</summary>
internal sealed class SecretSession
{
    private readonly RecordingSecretResolver _resolver;

    private SecretSession(SecretMode mode, ISecretResolver inner)
    {
        Mode = mode;
        _resolver = new RecordingSecretResolver(inner);
    }

    public SecretMode Mode { get; }

    public ISecretResolver Resolver => _resolver;

    /// <summary>Valeurs résolues jusqu'ici (à transmettre à l'exécuteur et à l'export).</summary>
    public IReadOnlyList<string> Values => _resolver.Values;

    /// <summary>Masqueur des valeurs résolues jusqu'ici.</summary>
    public SecretMasker CreateMasker() => new(Values);

    /// <param name="mode">Traitement des secrets.</param>
    /// <param name="console">Console des saisies.</param>
    /// <param name="protectors">Protecteurs connus.</param>
    /// <param name="host">Hôte (variables d'environnement).</param>
    public static SecretSession Create(SecretMode mode, IAnsiConsole console, IEnumerable<ISecretProtector> protectors, IHostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return new SecretSession(mode, mode == SecretMode.Resolve
            ? ConsoleSecretResolver.Create(console, protectors, environment: host.GetEnvironmentVariable)
            : new PlaceholderSecretResolver());
    }
}

/// <summary>
/// Remplace chaque secret renseigné par une valeur fictive : la planification reste complète sans lire, demander ni
/// déchiffrer de mot de passe.
/// </summary>
internal sealed class PlaceholderSecretResolver : ISecretResolver
{
    /// <summary>Valeur fictive (caractères acceptés partout : mot de passe Windows, jeton d'API, script).</summary>
    public const string Placeholder = "Secret-non-resolu-1";

    public string? Resolve(SecretValue? secret, string purpose) => secret is null || secret.IsEmpty ? null : Placeholder;
}
