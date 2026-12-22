using System.Globalization;
using Ntlike.Core.Execution;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Ntlike.Cli.Reports;

/// <summary>Compte rendu d'une exécution : tableau des étapes, durée, avertissements, code de sortie.</summary>
internal static class ExecutionReport
{
    /// <summary>Code de sortie correspondant à l'issue de l'exécution.</summary>
    public static int ExitCode(ExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Cancelled)
        {
            return ExitCodes.Cancelled;
        }

        if (result.Success)
        {
            return ExitCodes.Success;
        }

        return result.ErrorCode switch
        {
            ExecutionErrorCodes.PlanHasErrors => ExitCodes.ValidationFailed,
            ExecutionErrorCodes.ResumeStepNotFound or ExecutionErrorCodes.ResumeInsideScope => ExitCodes.InvalidArguments,
            ExecutionErrorCodes.AlreadyRunning => ExitCodes.Busy,
            ExecutionErrorCodes.ChecksFailed => ExitCodes.ChecksFailed,
            ExecutionErrorCodes.CompletedWithErrors => ExitCodes.CompletedWithErrors,
            _ => result.Completed ? ExitCodes.CompletedWithErrors : ExitCodes.ExecutionFailed,
        };
    }

    /// <param name="console">Console de sortie.</param>
    /// <param name="result">Résultat de l'exécution.</param>
    /// <param name="masker">Masqueur des secrets.</param>
    /// <param name="operation">Opération exécutée, nom féminin (« Construction », « Création de l'ISO »).</param>
    public static void Write(IAnsiConsole console, ExecutionResult result, SecretMasker masker, string operation = "Construction")
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(masker);
        var table = ConsoleOutput.CreateTable("N°", "Étape", "Résultat", "Durée", "Avertissements");
        if (result.Checks is { } checks)
        {
            AddRow(string.Empty, checks);
        }

        for (var i = 0; i < result.Steps.Count; i++)
        {
            AddRow((i + 1).ToString(CultureInfo.InvariantCulture), result.Steps[i]);
        }

        console.WriteFull(table);
        var warnings = result.Warnings.Count();
        var tail = $" — durée {DurationText.Format(result.Duration)}, {(warnings == 0 ? "aucun avertissement" : warnings == 1 ? "1 avertissement" : $"{warnings} avertissements")}.";
        var (color, title) = Headline(result, operation);
        console.WriteMarkupLine($"[bold {color}]{title}[/]{tail}");
        if (!result.Success && !string.IsNullOrWhiteSpace(result.Error))
        {
            console.WriteMarkupLine($"[red]{(result.ErrorCode is null ? string.Empty : result.ErrorCode + " : ")}{masker.Apply(result.Error)}[/]");
        }

        foreach (var rollback in result.RollbackErrors)
        {
            console.WriteWarning("Retour arrière : " + masker.Apply(rollback));
        }

        if (result.RebootRequired && !result.WhatIf)
        {
            console.WriteNote("Opérations finalisées au premier démarrage de l'image (code 3010).");
        }

        void AddRow(string number, StepResult step)
        {
            var executed = step.Outcome is not (StepOutcome.Skipped or StepOutcome.NotRun);
            table.AddRow(
            [
                Cell(number),
                Cell(masker.Apply(step.Title)),
                ConsoleOutput.Styled($"[{ConsoleExecutionObserver.OutcomeColor(step.Outcome)}]{ConsoleExecutionObserver.OutcomeLabel(step.Outcome)}[/]"),
                Cell(executed ? DurationText.Format(step.Duration) : "—"),
                Cell(step.Warnings.Count == 0 ? string.Empty : step.Warnings.Count.ToString(CultureInfo.InvariantCulture)),
            ]);
        }
    }

    private static (string Color, string Title) Headline(ExecutionResult result, string operation)
    {
        var what = result.WhatIf ? "Simulation" : operation;
        return result switch
        {
            { Cancelled: true } => ("yellow", $"{what} annulée"),
            { Success: true } => ("green", $"{what} terminée"),
            { Completed: true } => ("yellow", $"{what} terminée avec des étapes en échec"),
            _ => ("red", $"{what} interrompue"),
        };
    }

    private static IRenderable Cell(string text) => new Text(text);
}
