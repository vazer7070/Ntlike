using Ntlike.Core.Planning;

namespace Ntlike.Core.Registry;

/// <summary>
/// Registre hors ligne : réglages du catalogue, opérations personnalisées, fichiers .reg, services, informations OEM,
/// démasquage des paquets CBS, LabConfig dans boot.wim.
/// MODULE : Registre. Stub du squelette : à implémenter.
/// </summary>
public static class RegistryPlanner
{
    /// <summary>Avant la suppression des composants, si <c>Components.UnhidePackages</c>.</summary>
    public static IEnumerable<PlanStep> UnhidePackages(PlanContext context) => [];

    /// <summary>Réglages, opérations, fichiers .reg, services et OEM sur l'édition montée.</summary>
    public static IEnumerable<PlanStep> ApplyRegistry(PlanContext context) => [];

    /// <summary>Registre de boot.wim (ex. LabConfig pour l'index 2).</summary>
    public static IEnumerable<PlanStep> ApplyBootImageRegistry(PlanContext context) => [];
}
