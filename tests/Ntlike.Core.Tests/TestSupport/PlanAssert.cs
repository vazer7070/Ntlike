using Ntlike.Core.Planning;
using Ntlike.Core.Registry;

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

    /// <summary>
    /// Vérifie les invariants communs : identifiants uniques et non vides, titres non vides, portées équilibrées, ruches
    /// chargées avant d'être modifiées puis déchargées (voir <see cref="HivesAreBalanced"/>).
    /// </summary>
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

        HivesAreBalanced(steps);
    }

    /// <summary>
    /// Ruches hors ligne : <see cref="ApplyRegistryAction"/> et <see cref="UnhidePackagesAction"/> ne modifient que des ruches
    /// chargées (<c>reg load</c>) auparavant, et chaque ruche chargée est déchargée avant d'être rechargée et avant la fin.
    /// </summary>
    public static void HivesAreBalanced(IEnumerable<PlanStep> steps)
    {
        var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in steps)
        {
            foreach (var action in step.Actions.Concat(step.Finally))
            {
                switch (action)
                {
                    case RunProcessAction process when RegCommands.LoadedMountKey(process) is { } mount:
                        Assert.True(loaded.Add(mount), $"Ruche déjà chargée : {mount} (étape {step.Id})");
                        break;
                    case RunProcessAction process when RegCommands.UnloadedMountKey(process) is { } mount:
                        loaded.Remove(mount);
                        break;
                    case ApplyRegistryAction registry:
                        Assert.All(registry.Operations, o => AssertLoaded(loaded, string.Join('\\', o.Key.Split('\\').Take(2)), step));
                        break;
                    case UnhidePackagesAction unhide:
                        var problem = CbsPackages.MountKeyProblem(unhide.SoftwareMountKey);
                        Assert.True(problem is null, $"{problem} (étape {step.Id})");
                        AssertLoaded(loaded, unhide.SoftwareMountKey, step);
                        break;
                }
            }
        }

        Assert.True(loaded.Count == 0, "Ruches jamais déchargées : " + string.Join(", ", loaded));
    }

    private static void AssertLoaded(HashSet<string> loaded, string mount, PlanStep step) =>
        Assert.True(loaded.Contains(mount), $"Ruche modifiée sans avoir été chargée : {mount} (étape {step.Id})");
}
