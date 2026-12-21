using Ntlike.Core.Planning;

namespace Ntlike.Core.Tests.TestSupport;

/// <summary>Aides pour inspecter des étapes de plan.</summary>
public static class PlanAssert
{
    public static IEnumerable<PlanAction> Actions(this IEnumerable<PlanStep> steps) =>
        steps.SelectMany(s => s.Actions.Concat(s.Finally));

    public static IEnumerable<T> ActionsOf<T>(this IEnumerable<PlanStep> steps)
        where T : PlanAction => steps.Actions().OfType<T>();

    /// <summary>Lignes de commande complètes des processus (<c>fichier arguments</c>).</summary>
    public static IReadOnlyList<string> CommandLines(this IEnumerable<PlanStep> steps) =>
        steps.ActionsOf<RunProcessAction>().Select(a => a.FileName + " " + a.Arguments).ToList();

    /// <summary>Contenu du fichier écrit au chemin donné (insensible à la casse).</summary>
    public static WriteTextFileAction WrittenFile(this IEnumerable<PlanStep> steps, string path) =>
        steps.ActionsOf<WriteTextFileAction>().Single(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>Vérifie les invariants communs : identifiants uniques et non vides, titres non vides, portées équilibrées.</summary>
    public static void WellFormed(IReadOnlyCollection<PlanStep> steps)
    {
        Assert.All(steps, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Id));
            Assert.False(string.IsNullOrWhiteSpace(s.Title));
        });
        Assert.Equal(steps.Count, steps.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count());

        var open = new Stack<string>();
        foreach (var step in steps)
        {
            if (step.OpensScope is { } opened)
            {
                open.Push(opened.ScopeId);
            }

            if (step.ClosesScope is { } closed)
            {
                Assert.True(open.Count > 0 && open.Peek() == closed.ScopeId, $"Portée fermée hors ordre : {closed.ScopeId}");
                open.Pop();
            }
        }
    }
}
