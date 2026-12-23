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
        steps.SelectMany(s => s.Actions)
            .SelectMany(a => a is RunProcessAction { FileName: "dism.exe" } process ? [process.Arguments] : a is PowerShellAction script ? Calls(script) : [])
            .Select(a => a.Replace(ComponentPlannerTests.Tail, string.Empty, StringComparison.Ordinal))
            .ToList();

    /// <summary>Commandes d'un script qui ajoute des paquets un à un.</summary>
    private static IEnumerable<string> Calls(PowerShellAction script) => script.Script
        .Split("\r\n")
        .Select(l => l.Trim().TrimEnd(',').Trim('\''))
        .Where(l => l.StartsWith("/Image:", StringComparison.Ordinal));
}
