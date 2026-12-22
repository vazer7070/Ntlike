using Ntlike.Core.Security;

namespace Ntlike.Core.Execution;

/// <summary>
/// Résolveur de secrets qui mémorise les valeurs résolues pendant la planification, afin de les masquer ensuite dans le
/// journal et les messages de l'exécution (<see cref="ExecutionOptions.SensitiveValues"/>).
/// </summary>
/// <remarks>
/// <para>Usage : passer l'instance à <see cref="Planning.PlanBuilder.Build"/>, puis <see cref="Values"/> à
/// <see cref="ExecutionOptions.SensitiveValues"/>. Le masquage par valeur complète la détection automatique de
/// <see cref="SecretMasker"/> (options <c>/password:…</c>), qui ne reconnaît pas un secret placé ailleurs (argument
/// positionnel, sortie d'un programme).</para>
/// <para>Les valeurs restent en mémoire, en clair, tant que l'instance existe : la limiter à une construction de plan et
/// à son exécution. Les appels concurrents sont pris en charge.</para>
/// </remarks>
public sealed class RecordingSecretResolver : ISecretResolver
{
    private readonly ISecretResolver _inner;
    private readonly object _sync = new();
    private readonly List<string> _values = new();

    /// <param name="inner">Résolveur réel (protecteurs, variables d'environnement, saisie).</param>
    public RecordingSecretResolver(ISecretResolver inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    /// <summary>Valeurs résolues non vides, sans doublon, dans l'ordre de leur première résolution.</summary>
    public IReadOnlyList<string> Values
    {
        get
        {
            lock (_sync)
            {
                return _values.ToArray();
            }
        }
    }

    /// <inheritdoc />
    public string? Resolve(SecretValue? secret, string purpose)
    {
        var value = _inner.Resolve(secret, purpose);
        if (!string.IsNullOrEmpty(value))
        {
            lock (_sync)
            {
                if (!_values.Contains(value, StringComparer.Ordinal))
                {
                    _values.Add(value);
                }
            }
        }

        return value;
    }

    /// <inheritdoc />
    public bool IsPlaceholder(string value) => _inner.IsPlaceholder(value);
}
