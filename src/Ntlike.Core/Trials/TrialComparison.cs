namespace Ntlike.Core.Trials;

/// <summary>Contrôle qui n'a pas le même résultat dans deux essais.</summary>
/// <param name="Scenario">Scénario.</param>
/// <param name="Section">Groupe.</param>
/// <param name="Name">Contrôle.</param>
/// <param name="Before">Dans le premier essai ; null s'il n'y est pas.</param>
/// <param name="After">Dans le second ; null s'il n'y est pas.</param>
public sealed record TrialDifference(string Scenario, string Section, string Name, TrialCheck? Before, TrialCheck? After)
{
    /// <summary>Le second essai est moins bon.</summary>
    public bool IsWorse => Rank(After) > Rank(Before);

    public bool IsBetter => Rank(After) < Rank(Before);

    private static int Rank(TrialCheck? check) => check?.State switch { TrialCheckState.Failed => 2, TrialCheckState.Review => 1, _ => 0 };
}

/// <summary>Deux images essayées de la même façon : ce qui a changé de l'une à l'autre.</summary>
public sealed record TrialComparison(TrialReport Before, TrialReport After, IReadOnlyList<TrialDifference> Differences)
{
    public bool IsWorse => Differences.Any(d => d.IsWorse);

    public string Verdict => (Differences.Count(d => d.IsWorse), Differences.Count(d => d.IsBetter)) switch
    {
        (0, 0) => Differences.Count == 0 ? "Mêmes résultats" : "Résultats équivalents",
        (0, var better) => $"{better} mieux",
        (var worse, 0) => $"{worse} moins bien",
        var (worse, better) => $"{worse} moins bien, {better} mieux",
    };

    public static TrialComparison Compare(TrialReport before, TrialReport after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var (first, second) = (Checks(before), Checks(after));
        var differences = new List<TrialDifference>();
        foreach (var key in first.Keys.Concat(second.Keys.Where(k => !first.ContainsKey(k))))
        {
            var (a, b) = (first.GetValueOrDefault(key), second.GetValueOrDefault(key));
            if (a is null || b is null || a.State != b.State || (a.State != TrialCheckState.Right && !string.Equals(a.Actual, b.Actual, StringComparison.Ordinal)))
            {
                differences.Add(new TrialDifference(key.Scenario, (a ?? b)!.Section, (a ?? b)!.Name, a, b));
            }
        }

        return new TrialComparison(before, after, [.. differences.OrderByDescending(d => d.IsWorse).ThenByDescending(d => d.IsBetter)]);
    }

    /// <summary>Contrôles par scénario ; le pire de ceux qui portent le même nom.</summary>
    private static Dictionary<(string Scenario, string Key), TrialCheck> Checks(TrialReport report) => report.Results
        .SelectMany(r => r.Checks.Select(c => (Key: (TrialText.Name(r.Scenario), c.Key), Check: c)))
        .GroupBy(c => c.Key)
        .ToDictionary(g => g.Key, g => g.Select(c => c.Check).MaxBy(c => c.State switch { TrialCheckState.Failed => 3, TrialCheckState.Review => 2, TrialCheckState.Right => 1, _ => 0 })!);
}
