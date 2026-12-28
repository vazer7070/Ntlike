using Ntlike.Core.Planning;

namespace Ntlike.Core.Execution;

/// <summary>
/// Analyse des portées d'un plan (<see cref="PlanStep.OpensScope"/> / <see cref="PlanStep.ClosesScope"/>), commune à
/// l'exécuteur, à l'export PowerShell et aux interfaces (reprise).
/// </summary>
/// <remarks>
/// Convention d'exécution : une portée est ouverte au <b>début</b> de son étape d'ouverture (un montage interrompu doit
/// aussi être annulé) et fermée à la <b>réussite</b> de l'étape qui la ferme. La fermeture retire la dernière portée
/// ouverte portant le même identifiant.
/// </remarks>
public static class PlanScopes
{
    /// <summary>
    /// Étapes d'ouverture des portées encore ouvertes au début de l'étape d'index <paramref name="stepIndex"/>, de la plus
    /// externe à la plus interne.
    /// </summary>
    public static IReadOnlyList<PlanStep> OpenScopesBefore(IReadOnlyList<PlanStep> steps, int stepIndex)
    {
        ArgumentNullException.ThrowIfNull(steps);
        if (stepIndex < 0 || stepIndex > steps.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(stepIndex));
        }

        var open = new List<PlanStep>();
        for (var i = 0; i < stepIndex; i++)
        {
            var step = steps[i];
            if (step.OpensScope is not null)
            {
                open.Add(step);
            }

            if (step.ClosesScope is { } closed)
            {
                var index = open.FindLastIndex(s => string.Equals(s.OpensScope!.ScopeId, closed.ScopeId, StringComparison.Ordinal));
                if (index >= 0)
                {
                    open.RemoveAt(index);
                }
            }
        }

        return open;
    }

    /// <summary>
    /// Index de l'étape qui ferme la portée ouverte par l'étape <paramref name="openingIndex"/> (cette étape elle-même si
    /// elle ferme sa propre portée), ou de la dernière étape du plan si la portée n'est jamais fermée.
    /// </summary>
    /// <exception cref="ArgumentException">L'étape n'ouvre aucune portée.</exception>
    public static int LastStepOf(IReadOnlyList<PlanStep> steps, int openingIndex)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentOutOfRangeException.ThrowIfNegative(openingIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(openingIndex, steps.Count);
        var scopeId = steps[openingIndex].OpensScope?.ScopeId
                      ?? throw new ArgumentException($"L'étape « {steps[openingIndex].Id} » n'ouvre aucune portée.", nameof(openingIndex));
        var depth = 0;
        for (var i = openingIndex; i < steps.Count; i++)
        {
            if (string.Equals(steps[i].OpensScope?.ScopeId, scopeId, StringComparison.Ordinal))
            {
                depth++;
            }

            if (string.Equals(steps[i].ClosesScope?.ScopeId, scopeId, StringComparison.Ordinal) && --depth == 0)
            {
                return i;
            }
        }

        return steps.Count - 1;
    }

    /// <summary>
    /// Étape qui vérifie le dossier de montage juste avant l'ouverture <paramref name="openingIndex"/>, ou -1. Sans elle, le montage échouerait
    /// dans un dossier occupé et son retour arrière démonterait l'image d'un autre.
    /// </summary>
    internal static int MountCheckOf(IReadOnlyList<PlanStep> steps, int openingIndex) =>
        openingIndex > 0 && steps[openingIndex].OpensScope is not null && StepFingerprint.Name(steps[openingIndex - 1].Id).EndsWith(":mount.verify", StringComparison.Ordinal) ? openingIndex - 1 : -1;

    /// <summary>Index d'une étape par identifiant (exact, puis insensible à la casse), ou -1.</summary>
    public static int IndexOf(IReadOnlyList<PlanStep> steps, string stepId)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(stepId);
        for (var i = 0; i < steps.Count; i++)
        {
            if (string.Equals(steps[i].Id, stepId, StringComparison.Ordinal))
            {
                return i;
            }
        }

        var candidates = Enumerable.Range(0, steps.Count)
            .Where(i => string.Equals(steps[i].Id, stepId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return candidates.Count == 1 ? candidates[0] : -1;
    }

    /// <summary>
    /// Point de reprise sûr pour <paramref name="stepId"/> : l'étape d'ouverture de la portée englobante la plus externe
    /// (le retour arrière en a annulé les modifications), sinon l'étape elle-même.
    /// </summary>
    /// <exception cref="ArgumentException">Étape introuvable.</exception>
    public static string SafeResumeStepId(BuildPlan plan, string stepId)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var index = IndexOf(plan.Steps, stepId);
        if (index < 0)
        {
            throw new ArgumentException($"Étape introuvable : {stepId}", nameof(stepId));
        }

        var open = OpenScopesBefore(plan.Steps, index);
        return open.Count > 0 ? open[0].Id : plan.Steps[index].Id;
    }
}
