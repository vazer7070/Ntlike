using Ntlike.Core.Planning;

namespace Ntlike.Core.Updates;

/// <summary>
/// Intégration des mises à jour ciblant <see cref="PlanContext.Target"/> (ordre automatique) et nettoyage du magasin de composants.
/// MODULE : Composants. Stub du squelette : à implémenter.
/// </summary>
public static class UpdatePlanner
{
    public static IEnumerable<PlanStep> IntegrateUpdates(PlanContext context) => [];

    public static IEnumerable<PlanStep> Cleanup(PlanContext context) => [];
}
