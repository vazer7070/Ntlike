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
    private readonly SecretMasker _masker;
    private readonly bool _simulation;
    private int _lastProgressDecile = -1;

    /// <param name="console">Console de sortie (injectée, jamais <c>AnsiConsole</c> statique).</param>
    /// <param name="verbose">Affiche les actions et la sortie des processus.</param>
    /// <param name="masker">Masqueur des secrets (valeurs résolues comprises) ; détection automatique seule par défaut.</param>
    /// <param name="simulation">Simulation : le titre de chaque action est toujours affiché.</param>
    public ConsoleExecutionObserver(IAnsiConsole console, bool verbose = false, SecretMasker? masker = null, bool simulation = false)
    {
        _console = console ?? throw new ArgumentNullException(nameof(console));
        _verbose = verbose;
        _masker = masker ?? SecretMasker.Default;
        _simulation = simulation;
    }

    public void StepStarted(PlanStep step, int stepNumber, int stepCount)
    {
        ArgumentNullException.ThrowIfNull(step);
        _lastProgressDecile = -1;
        _console.WriteMarkupLine($"[bold]({stepNumber}/{stepCount})[/] {_masker.Apply(step.Title)}");
    }

    public void ActionStarted(PlanStep step, PlanAction action)
    {
        _lastProgressDecile = -1;
        if (_verbose || _simulation)
        {
            _console.WriteMarkupLine($"  [grey]→ {PlanTextRenderer.DescribeAction(action, _masker)}[/]");
        }
    }

    public void Output(string line)
    {
        if (_verbose && !string.IsNullOrWhiteSpace(line))
        {
            _console.WriteMarkupLine($"    [grey]{_masker.Apply(line)}[/]");
        }
    }

    public void Progress(double percent)
    {
        var decile = (int)Math.Clamp(Math.Floor(percent / 10), 0, 10);
        if (_verbose && decile > _lastProgressDecile)
        {
            _lastProgressDecile = decile;
            _console.WriteMarkupLine($"    [grey]{decile * 10} %[/]");
        }
    }

    public void Warning(string message) => _console.WriteMarkupLine($"  [yellow]Avertissement :[/] {_masker.Apply(message)}");

    public void StepCompleted(PlanStep step, StepResult result)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(result);
        var duration = result.Duration.TotalSeconds >= 1 ? $" ({DurationText.Format(result.Duration)})" : string.Empty;
        var text = $"Étape {OutcomeLabel(result.Outcome)}{duration}";
        if (result.Outcome is StepOutcome.Skipped or StepOutcome.NotRun)
        {
            // Ces étapes n'ont pas été annoncées par StepStarted : leur titre est rappelé ici.
            text += " : " + _masker.Apply(step.Title);
        }

        _console.WriteFull(new Markup($"  [{OutcomeColor(result.Outcome)}]{Markup.Escape(text)}[/]"));
        _console.WriteRawLine();
        if (!string.IsNullOrWhiteSpace(result.Error))
        {
            _console.WriteMarkupLine($"  [red]{_masker.Apply(result.Error)}[/]");
        }
    }

    /// <summary>Libellé français de l'issue d'une étape (« réussie », « en échec », « non exécutée »…).</summary>
    public static string OutcomeLabel(StepOutcome outcome) => outcome switch
    {
        StepOutcome.Succeeded => "réussie",
        StepOutcome.SucceededWithWarnings => "réussie avec avertissements",
        StepOutcome.Failed => "en échec",
        StepOutcome.Skipped => "ignorée",
        StepOutcome.Cancelled => "annulée",
        StepOutcome.NotRun => "non exécutée",
        _ => outcome.ToString(),
    };

    /// <summary>Couleur Spectre de l'issue d'une étape.</summary>
    public static string OutcomeColor(StepOutcome outcome) => outcome switch
    {
        StepOutcome.Succeeded => "green",
        StepOutcome.SucceededWithWarnings or StepOutcome.Cancelled => "yellow",
        StepOutcome.Failed => "red",
        _ => "grey",
    };
}

/// <summary>Durées lisibles.</summary>
internal static class DurationText
{
    /// <summary>« 850 ms », « 12 s », « 3 min 05 s », « 1 h 02 min ».</summary>
    public static string Format(TimeSpan duration) => duration switch
    {
        { TotalSeconds: < 1 } => FormattableString.Invariant($"{Math.Max(0, duration.TotalMilliseconds):0} ms"),
        { TotalMinutes: < 1 } => FormattableString.Invariant($"{Math.Floor(duration.TotalSeconds):0} s"),
        { TotalHours: < 1 } => FormattableString.Invariant($"{duration.Minutes} min {duration.Seconds:00} s"),
        _ => FormattableString.Invariant($"{Math.Floor(duration.TotalHours):0} h {duration.Minutes:00} min"),
    };
}

/// <summary>Résolution des secrets en ligne de commande : protecteurs disponibles et saisie masquée si la console est interactive.</summary>
public static class ConsoleSecretResolver
{
    /// <summary>Résolveur qui mémorise les valeurs résolues (<see cref="RecordingSecretResolver.Values"/>) pour les masquer ensuite partout.</summary>
    public static RecordingSecretResolver CreateRecording(IAnsiConsole console, IEnumerable<ISecretProtector> protectors, bool allowPrompt = true) =>
        new(Create(console, protectors, allowPrompt));

    /// <param name="console">Console des saisies.</param>
    /// <param name="protectors">Protecteurs connus ; ceux qui ne sont pas utilisables ici sont ignorés.</param>
    /// <param name="allowPrompt">Faux : aucune saisie, même si la console est interactive.</param>
    /// <param name="environment">Lecture des variables d'environnement ; celles du processus par défaut.</param>
    public static ISecretResolver Create(
        IAnsiConsole console,
        IEnumerable<ISecretProtector> protectors,
        bool allowPrompt = true,
        Func<string, string?>? environment = null)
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
            },
            environment);
    }
}
