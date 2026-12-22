using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Integrate;

/// <summary>Modification d'une liste de noms et de motifs à jokers du preset depuis une liste d'éléments connus.</summary>
internal static class PatternEditing
{
    /// <summary>
    /// Fait en sorte qu'aucun motif ne vise plus <paramref name="item"/> : ses noms exacts sont retirés ; un motif à jokers
    /// est remplacé par les noms des autres éléments qu'il visait, pour ne changer que l'élément demandé.
    /// </summary>
    /// <param name="patterns">Liste du preset, modifiée sur place.</param>
    /// <param name="all">Éléments connus (contenu de l'image ou catalogue).</param>
    /// <param name="names">Noms d'un élément reconnus par les motifs ; le premier est celui qui est écrit dans le preset.</param>
    /// <returns>Motifs à jokers remplacés.</returns>
    public static IReadOnlyList<string> Exclude<T>(List<string> patterns, T item, IEnumerable<T> all, Func<T, IReadOnlyList<string>> names)
        where T : class
    {
        var excluded = names(item);
        patterns.RemoveAll(p => !string.IsNullOrWhiteSpace(p) && !Wildcard.HasWildcards(p) && excluded.Contains(p.Trim(), StringComparer.OrdinalIgnoreCase));
        var replaced = patterns.Where(p => !string.IsNullOrWhiteSpace(p) && excluded.Any(n => Wildcard.IsMatch(n, p.Trim()))).ToList();
        if (replaced.Count == 0)
        {
            return [];
        }

        var others = all
            .Where(other => !ReferenceEquals(other, item))
            .Select(names)
            .Where(n => !n.Intersect(excluded, StringComparer.OrdinalIgnoreCase).Any() && replaced.Any(p => n.Any(name => Wildcard.IsMatch(name, p.Trim()))))
            .Select(n => n[0])
            .ToList();
        patterns.RemoveAll(replaced.Contains);
        foreach (var name in others.Where(name => !patterns.Contains(name, StringComparer.OrdinalIgnoreCase)))
        {
            patterns.Add(name);
        }

        return replaced;
    }

    /// <summary>
    /// Contrôle une valeur avec le validateur du moteur : première erreur signalée pour <paramref name="propertyPath"/>
    /// (vocabulaire de l'interface), ou null.
    /// </summary>
    /// <param name="preset">Preset provisoire qui ne contient que la valeur à contrôler.</param>
    public static string? FirstError(Preset preset, string propertyPath) =>
        PresetValidator.Validate(preset, PresetValidationContexts.FromCatalogs())
            .Where(i => i.Severity == IssueSeverity.Error && i.Path?.StartsWith(propertyPath, StringComparison.OrdinalIgnoreCase) == true)
            .Select(i => IntegrationText.ForInterface(i.Message))
            .FirstOrDefault();
}

/// <summary>
/// Regroupe des demandes rapprochées (cases cochées en série) en un seul appel, au retour du fil de l'interface à sa file
/// d'attente. Sans contexte de synchronisation, l'appel est immédiat.
/// </summary>
internal sealed class DeferredAction(Action action)
{
    private bool _isPending;

    public void Request()
    {
        if (SynchronizationContext.Current is not { } context)
        {
            action();
            return;
        }

        if (_isPending)
        {
            return;
        }

        _isPending = true;
        context.Post(
            _ =>
            {
                _isPending = false;
                action();
            },
            null);
    }
}
