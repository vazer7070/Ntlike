using Ntlike.Core.Planning;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Components;

/// <summary>Aides d'inspection d'une étape seule (tests du module Composants, Pilotes et Mises à jour).</summary>
internal static class StepExtensions
{
    /// <summary>Lignes de commande complètes des processus d'une étape.</summary>
    public static IReadOnlyList<string> CommandLines(this PlanStep step) => new[] { step }.CommandLines();

    /// <summary>Arguments DISM d'une étape, sans les options globales (<c>/English /LogPath /ScratchDir</c>).</summary>
    public static IReadOnlyList<string> DismArguments(this IEnumerable<PlanStep> steps) =>
        steps.ActionsOf<RunProcessAction>()
            .Where(a => a.FileName == "dism.exe")
            .Select(a => a.Arguments.Replace(ComponentPlannerTests.Tail, string.Empty, StringComparison.Ordinal))
            .ToList();
}
