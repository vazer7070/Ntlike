using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Commands;

/// <summary>Commandes libres du preset (<c>commands</c>), exécutées sur l'ordinateur de construction.</summary>
public static class BuildCommandPlanner
{
    /// <summary>
    /// Étapes des commandes du moment indiqué, pour l'image montée ou l'ensemble de la construction.
    /// <see cref="BuildStage.RegistryLoaded"/> est traité par le planificateur du registre (<see cref="Actions"/>), ruches chargées.
    /// </summary>
    public static IEnumerable<PlanStep> At(PlanContext context, BuildStage stage)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [];
    }

    /// <summary>Actions des commandes du moment indiqué, à placer dans une étape existante.</summary>
    public static IReadOnlyList<PlanAction> Actions(PlanContext context, BuildStage stage)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [];
    }
}
