using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Spectre.Console;

namespace Ntlike.Cli;

/// <summary>Affiche l'avancement d'un plan dans la console (étapes, avertissements, progression, sortie détaillée).</summary>
public sealed class ConsoleExecutionObserver : IExecutionObserver
{
    private readonly IAnsiConsole _console;
    private readonly bool _verbose;
    private int _lastProgressDecile = -1;

    /// <param name="console">Console de sortie (injectée, jamais <c>AnsiConsole</c> statique).</param>
    /// <param name="verbose">Affiche les actions et la sortie des processus.</param>
    public ConsoleExecutionObserver(IAnsiConsole console, bool verbose = false)
    {
        _console = console ?? throw new ArgumentNullException(nameof(console));
        _verbose = verbose;
    }

    public void StepStarted(PlanStep step, int stepNumber, int stepCount)
    {
        _lastProgressDecile = -1;
        _console.MarkupLineInterpolated($"[bold]({stepNumber}/{stepCount})[/] {step.Title}");
    }

    public void ActionStarted(PlanStep step, PlanAction action)
    {
        if (_verbose)
        {
            _console.MarkupLineInterpolated($"  [grey]→ {DescribeAction(action)}[/]");
        }
    }

    public void Output(string line)
    {
        if (_verbose && !string.IsNullOrWhiteSpace(line))
        {
            _console.MarkupLineInterpolated($"    [grey]{line}[/]");
        }
    }

    public void Progress(double percent)
    {
        var decile = (int)Math.Clamp(Math.Floor(percent / 10), 0, 10);
        if (_verbose && decile > _lastProgressDecile)
        {
            _lastProgressDecile = decile;
            _console.MarkupLineInterpolated($"    [grey]{decile * 10} %[/]");
        }
    }

    public void Warning(string message) =>
        _console.MarkupLineInterpolated($"  [yellow]Avertissement :[/] {message}");

    public void StepCompleted(PlanStep step, StepResult result)
    {
        var (color, label) = result.Outcome switch
        {
            StepOutcome.Succeeded => ("green", "réussie"),
            StepOutcome.SucceededWithWarnings => ("yellow", "réussie avec avertissements"),
            StepOutcome.Skipped => ("grey", "ignorée"),
            StepOutcome.Cancelled => ("yellow", "annulée"),
            _ => ("red", "en échec"),
        };
        var duration = result.Duration.TotalSeconds >= 1 ? $" ({result.Duration.TotalSeconds:0} s)" : string.Empty;
        _console.MarkupLine($"  [{color}]Étape {Markup.Escape(label)}{Markup.Escape(duration)}[/]");
        if (!string.IsNullOrWhiteSpace(result.Error))
        {
            _console.MarkupLineInterpolated($"  [red]{result.Error}[/]");
        }
    }

    /// <summary>Description courte d'une action (sans contenu sensible).</summary>
    public static string DescribeAction(PlanAction action) => action switch
    {
        WriteTextFileAction write => $"Écriture de {write.Path}" + (write.Sensitive ? " (contenu sensible masqué)" : string.Empty),
        RunProcessAction run => string.IsNullOrWhiteSpace(action.Description) ? $"{run.FileName} {run.Arguments}" : action.Description!,
        _ => string.IsNullOrWhiteSpace(action.Description) ? action.GetType().Name : action.Description!,
    };
}

/// <summary>Résolution des secrets en ligne de commande : protecteurs disponibles et saisie masquée si la console est interactive.</summary>
public static class ConsoleSecretResolver
{
    public static ISecretResolver Create(IAnsiConsole console, IEnumerable<ISecretProtector> protectors, bool allowPrompt = true)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(protectors);
        return new SecretResolver(
            protectors.Where(p => p.IsAvailable),
            prompt: label =>
            {
                if (!allowPrompt || !console.Profile.Capabilities.Interactive)
                {
                    throw new SecretResolutionException(
                        $"{label} : saisie impossible (console non interactive). Utilisez un secret « Environment » ou « Protected » dans le preset.");
                }

                return console.Prompt(new TextPrompt<string>($"{Markup.Escape(label)} :").Secret());
            });
    }
}
