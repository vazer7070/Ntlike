using Ntlike.Core.Planning;

namespace Ntlike.Core.Additions;

/// <summary>
/// Ajouts à l'édition montée (<c>additions</c>, <c>settings.appearance</c>) : écrits hors ligne quand Windows le permet, sinon
/// confiés à la post-installation (<see cref="PlanContributions.SetupCompleteHooks"/>).
/// </summary>
public static class AdditionsPlanner
{
    /// <summary>Étapes de l'édition courante, après les fichiers du preset et avant le domaine.</summary>
    public static IEnumerable<PlanStep> Apply(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [];
    }
}
