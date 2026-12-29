using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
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
    private readonly FailureRecorder _failures;

    private SecretSession(SecretMode mode, ISecretResolver inner)
    {
        Mode = mode;
        _failures = new FailureRecorder(inner);
        _resolver = new RecordingSecretResolver(_failures);
    }

    public SecretMode Mode { get; }

    public ISecretResolver Resolver => _resolver;

    /// <summary>Valeurs résolues jusqu'ici (à transmettre à l'exécuteur et à l'export).</summary>
    public IReadOnlyList<string> Values => _resolver.Values;

    /// <summary>Ce qu'une personne devra saisir, d'après les demandes faites jusqu'ici.</summary>
    public IReadOnlyList<string> Prompted => _failures.Prompted;

    /// <summary>Masqueur des valeurs résolues jusqu'ici.</summary>
    public SecretMasker CreateMasker() => new(Values);

    /// <summary>
    /// Ajoute une erreur pour chaque secret qui n'a pas pu être résolu et que le moteur n'a pas signalé : un fichier ne doit
    /// jamais être produit en silence avec un mot de passe vide.
    /// </summary>
    public void ReportFailures(ICollection<ValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        foreach (var message in _failures.Messages.Where(m => !issues.Any(i => i.Message.Contains(m, StringComparison.Ordinal))).ToList())
        {
            issues.Add(new ValidationIssue(IssueSeverity.Error, PlanContext.SecretIssueCode, message));
        }
    }

    /// <param name="mode">Traitement des secrets.</param>
    /// <param name="console">Console des saisies.</param>
    /// <param name="protectors">Protecteurs connus.</param>
    /// <param name="host">Hôte (variables d'environnement).</param>
    /// <param name="cancellationToken">Annulation d'une saisie (Ctrl+C).</param>
    public static SecretSession Create(SecretMode mode, IAnsiConsole console, IEnumerable<ISecretProtector> protectors, IHostEnvironment host, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        return new SecretSession(mode, mode == SecretMode.Resolve
            ? ConsoleSecretResolver.Create(console, protectors, environment: host.GetEnvironmentVariable, cancellationToken: cancellationToken)
            : new PlaceholderSecretResolver());
    }

    /// <summary>Mémorise les saisies demandées et les échecs de résolution (messages sans valeur secrète) avant de les laisser remonter.</summary>
    private sealed class FailureRecorder(ISecretResolver inner) : ISecretResolver
    {
        public List<string> Messages { get; } = [];

        public List<string> Prompted { get; } = [];

        public string? Resolve(SecretValue? secret, string purpose)
        {
            if (secret is { Storage: SecretStorage.Prompt, IsEmpty: false } && !Prompted.Contains(purpose, StringComparer.Ordinal))
            {
                Prompted.Add(purpose);
            }

            try
            {
                return inner.Resolve(secret, purpose);
            }
            catch (SecretResolutionException ex)
            {
                if (!Messages.Contains(ex.Message, StringComparer.Ordinal))
                {
                    Messages.Add(ex.Message);
                }

                throw;
            }
        }

        public bool IsPlaceholder(string value) => inner.IsPlaceholder(value);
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

    public bool IsPlaceholder(string value) => value == Placeholder;
}
