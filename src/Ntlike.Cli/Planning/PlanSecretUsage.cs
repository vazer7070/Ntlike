using Ntlike.Core.Planning;

namespace Ntlike.Cli.Planning;

/// <summary>Recherche d'une valeur secrète dans les actions d'un plan, hors contenus déjà traités comme sensibles.</summary>
internal static class PlanSecretUsage
{
    /// <summary>
    /// Étapes dont une action (ligne de commande, script, fichier non sensible, registre) contient <paramref name="value"/>.
    /// Les fichiers sensibles sont exclus : le script exporté les demande à son lancement.
    /// </summary>
    public static IReadOnlyList<string> FindOutsideSensitiveFiles(BuildPlan plan, string value)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrEmpty(value);
        return plan.Steps
            .Where(step => step.Actions.Concat(step.Finally).Concat(step.OpensScope?.Rollback ?? []).Any(Uses))
            .Select(step => step.Id)
            .ToList();

        bool Uses(PlanAction action) => Has(action.Description) || action switch
        {
            RunProcessAction process => Has(process.Arguments),
            PowerShellAction script => Has(script.Script),
            WriteTextFileAction file => !file.Sensitive && Has(file.Content),
            ApplyRegistryAction registry => registry.Operations.Any(o => Has(o.Data)),
            _ => false,
        };

        bool Has(string? text) => text is not null && text.Contains(value, StringComparison.Ordinal);
    }
}
