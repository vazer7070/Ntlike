using Ntlike.Core.Planning;

namespace Ntlike.Core.Components;

/// <summary>
/// Suppression (Appx, capacités, fonctionnalités, paquets, fichiers) et ajouts (fonctionnalités, capacités, Appx).
/// MODULE : Composants. Stub du squelette : à implémenter.
/// </summary>
public static class ComponentPlanner
{
    public static IEnumerable<PlanStep> RemoveComponents(PlanContext context) => [];

    public static IEnumerable<PlanStep> EnableFeatures(PlanContext context) => [];
}
