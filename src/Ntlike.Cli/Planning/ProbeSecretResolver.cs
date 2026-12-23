using System.Globalization;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;

namespace Ntlike.Cli.Planning;

/// <summary>
/// Premier passage d'une génération partielle : chaque secret reçoit une valeur fictive distincte, ce qui permet de savoir
/// lesquels figurent réellement dans les étapes conservées. Seuls ceux-là sont ensuite lus, demandés ou déchiffrés.
/// </summary>
internal sealed class ProbeSecretResolver : ISecretResolver
{
    private readonly Dictionary<string, string> _placeholders = new(StringComparer.Ordinal);

    public string? Resolve(SecretValue? secret, string purpose)
    {
        if (secret is null || secret.IsEmpty)
        {
            return null;
        }

        var key = Key(secret, purpose);
        if (!_placeholders.TryGetValue(key, out var placeholder))
        {
            // Largeur fixe : aucune valeur fictive n'en contient une autre.
            placeholder = "Secret-non-resolu-" + (_placeholders.Count + 1).ToString("D4", CultureInfo.InvariantCulture);
            _placeholders.Add(key, placeholder);
        }

        return placeholder;
    }

    public bool IsPlaceholder(string value) => _placeholders.ContainsValue(value);

    /// <summary>Clés des secrets dont la valeur fictive figure dans <paramref name="steps"/>, en clair ou encodée pour un fichier de réponses.</summary>
    public IReadOnlySet<string> FindUsed(IEnumerable<PlanStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var actions = steps.SelectMany(s => s.Actions).ToList();
        var texts = actions.SelectMany(Texts).ToList();
        return _placeholders
            .Where(p => Forms(p.Value).Any(form => texts.Exists(t => t.Contains(form, StringComparison.Ordinal)))
                || actions.OfType<HostedAction>().Any(a => a.UsesSecret(p.Value)))
            .Select(p => p.Key)
            .ToHashSet(StringComparer.Ordinal);
    }

    internal static string Key(SecretValue secret, string purpose) => string.Join('\u001f', secret.Storage, secret.Protector, secret.Data, purpose);

    private static IEnumerable<string> Forms(string value) =>
        [value, UnattendPassword.Encode(value), UnattendPassword.Encode(value, UnattendPasswordKind.AdministratorPassword)];

    private static IEnumerable<string> Texts(PlanAction action) => action switch
    {
        WriteTextFileAction file => [file.Content],
        PowerShellAction script => [script.Script],
        RunProcessAction process => [process.Arguments],
        _ => [],
    };
}

/// <summary>Second passage : valeur réelle des secrets utiles, valeur fictive des autres (jamais demandés ni déchiffrés).</summary>
internal sealed class SelectiveSecretResolver(IReadOnlySet<string> used, ISecretResolver real, ISecretResolver probe) : ISecretResolver
{
    public string? Resolve(SecretValue? secret, string purpose) =>
        secret is not null && used.Contains(ProbeSecretResolver.Key(secret, purpose)) ? real.Resolve(secret, purpose) : probe.Resolve(secret, purpose);

    public bool IsPlaceholder(string value) => probe.IsPlaceholder(value) || real.IsPlaceholder(value);
}
