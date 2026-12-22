using Ntlike.Core.Execution;
using Ntlike.Core.Planning;

namespace Ntlike.App.Services.Finish;

/// <summary>Ligne de l'aperçu : une étape du plan, ou le plan entier.</summary>
public sealed record PlanRow
{
    /// <summary>Numéro de l'étape (à partir de 1) ; 0 pour le plan entier.</summary>
    public int Number { get; init; }

    public required string Title { get; init; }

    /// <summary>Phase, image visée (si ce n'est pas celle qui est montée) et particularités : « Montage · install.wim #6 · longue ».</summary>
    public string? Caption { get; init; }

    /// <summary>Pour un montage : jusqu'où l'image reste montée.</summary>
    public string? ScopeNote { get; init; }

    /// <summary>Retrait à l'écran : l'étape se déroule pendant qu'une image est montée.</summary>
    public double Indent { get; init; }

    /// <summary>Description complète, secrets masqués.</summary>
    public required string Text { get; init; }

    public bool IsWholePlan => Number == 0;
}

/// <summary>Découpe l'aperçu texte du moteur (<see cref="BuildService.Render"/>) par étape, pour l'afficher à côté de la liste des étapes.</summary>
public static class PlanOutline
{
    private const double IndentPerScope = 14;

    /// <param name="plan">Plan à décrire.</param>
    /// <param name="includeCommands">Détaille les lignes de commande et les scripts.</param>
    /// <returns>Le plan entier, puis une ligne par étape.</returns>
    public static IReadOnlyList<PlanRow> Describe(BuildPlan plan, bool includeCommands)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var text = BuildService.Render(plan, includeCommands);
        var sections = SplitSteps(text, plan.Steps.Count);
        var masker = BuildService.GetMasker(plan);
        var rows = new List<PlanRow>(plan.Steps.Count + 1)
        {
            new() { Title = "Plan complet", Caption = StepCount(plan), Text = text },
        };
        // Image visée par chaque portée ouverte : ses étapes n'ont pas besoin de la répéter.
        var scopes = new Stack<string?>();
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            var step = plan.Steps[i];
            if (step.ClosesScope is not null)
            {
                scopes.TryPop(out _);
            }

            string?[] facts =
            [
                PlanTextRenderer.PhaseLabel(step.Phase),
                scopes.TryPeek(out var mounted) && string.Equals(mounted, step.TargetLabel, StringComparison.Ordinal) ? null : step.TargetLabel,
                step.IsLongRunning ? "longue" : null,
                step.OnFailure == FailurePolicy.Continue ? "facultative" : null,
            ];
            rows.Add(new PlanRow
            {
                Number = i + 1,
                Title = masker.Apply(step.Title),
                Caption = masker.Apply(string.Join(" · ", facts.Where(f => !string.IsNullOrWhiteSpace(f)))),
                ScopeNote = ClosingStep(plan, i) is { } closing ? $"Image montée jusqu'à l'étape {closing}" : null,
                Indent = scopes.Count * IndentPerScope,
                Text = sections is null ? text : sections[i],
            });
            if (step.OpensScope is not null)
            {
                scopes.Push(step.TargetLabel);
            }
        }

        return rows;
    }

    /// <summary>« 34 étapes, dont 20 longues ».</summary>
    public static string StepCount(BuildPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var longSteps = plan.Steps.Count(s => s.IsLongRunning);
        var count = FinishText.Count(plan.Steps.Count, "étape");
        return longSteps == 0 ? count : $"{count}, dont {FinishText.Count(longSteps, "longue")}";
    }

    /// <summary>Numéro de l'étape qui ferme la portée ouverte par l'étape <paramref name="index"/>.</summary>
    private static int? ClosingStep(BuildPlan plan, int index)
    {
        if (plan.Steps[index].OpensScope is not { } scope)
        {
            return null;
        }

        var closing = plan.Steps.FindIndex(index + 1, s => string.Equals(s.ClosesScope?.ScopeId, scope.ScopeId, StringComparison.Ordinal));
        return closing < 0 ? null : closing + 1;
    }

    /// <summary>
    /// Texte de chaque étape : son en-tête « N. Titre » est la seule ligne sans retrait. Null si le format n'est pas
    /// reconnu.
    /// </summary>
    private static IReadOnlyList<string>? SplitSteps(string text, int count)
    {
        var starts = new List<int>(count);
        var position = 0;
        for (var number = 1; number <= count; number++)
        {
            var found = text.IndexOf($"\n{number}. ", position, StringComparison.Ordinal);
            if (found < 0)
            {
                return null;
            }

            position = found + 1;
            starts.Add(position);
        }

        return starts.Select((start, i) => text[start..(i + 1 < count ? starts[i + 1] : text.Length)].TrimEnd()).ToList();
    }
}
