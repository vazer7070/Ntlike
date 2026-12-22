using Ntlike.Core.Planning;

namespace Ntlike.Core.Components.System;

/// <summary>
/// Retrait de ce que DISM ne gère pas dans l'édition montée : applications système, tâches planifiées, services et pilotes
/// fournis avec Windows.
/// </summary>
public static class SystemContentPlanner
{
    /// <summary>Étapes de retrait de l'édition courante, après les retraits de <see cref="ComponentPlanner"/>.</summary>
    public static IEnumerable<PlanStep> Remove(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [];
    }
}
