using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;

namespace Ntlike.App.Services.Finish;

/// <summary>État d'une étape pendant et après une exécution.</summary>
public enum RunStepStatus
{
    Pending,
    Running,
    Succeeded,

    /// <summary>Réussie avec des avertissements.</summary>
    Warning,

    Failed,

    /// <summary>Ignorée : avant le point de reprise.</summary>
    Skipped,

    Cancelled,

    /// <summary>Non exécutée : le plan s'est arrêté avant.</summary>
    NotRun,
}

/// <summary>État d'une exécution.</summary>
public enum PlanRunState
{
    Running,
    Succeeded,

    /// <summary>Toutes les étapes ont réussi, avec des avertissements.</summary>
    SucceededWithWarnings,

    /// <summary>Le plan est allé à son terme, mais des étapes ont échoué.</summary>
    CompletedWithErrors,

    /// <summary>Arrêt sur un échec, ou exécution refusée.</summary>
    Failed,

    Cancelled,
}

/// <summary>Nature d'une ligne de la sortie d'exécution (couleur à l'écran).</summary>
public enum RunLineKind
{
    /// <summary>Début d'étape.</summary>
    Step,

    /// <summary>Action ou commande lancée.</summary>
    Command,

    /// <summary>Texte produit par une commande.</summary>
    Output,

    Success,
    Warning,
    Error,
}

/// <summary>Ligne de la sortie d'exécution (secrets déjà masqués).</summary>
public sealed record RunLine(RunLineKind Kind, string Text);

/// <summary>Fichier ou dossier que l'exécution doit produire.</summary>
public sealed record RunArtifact(string Label, string Path);

/// <summary>Options d'une exécution lancée depuis l'interface.</summary>
public sealed record PlanRunOptions
{
    /// <summary>Simulation : rien n'est modifié.</summary>
    public bool WhatIf { get; init; }

    /// <summary>Continue après une étape en échec.</summary>
    public bool ContinueOnError { get; init; }

    /// <summary>Exécute le plan malgré ses erreurs.</summary>
    public bool AllowPlanWithErrors { get; init; }

    /// <summary>Étape de reprise ; null = depuis le début.</summary>
    public string? StartAtStepId { get; init; }

    /// <summary>Construction arrêtée à continuer ; elle remplace <see cref="StartAtStepId"/>.</summary>
    public BuildResume? Resume { get; init; }

    /// <summary>Fichiers que l'exécution doit produire, proposés à la fin.</summary>
    public IReadOnlyList<RunArtifact> Artifacts { get; init; } = [];

    /// <summary>Support d'installation modifié par l'exécution, ou null : il peut être mis sur une clé USB.</summary>
    public string? MediaFolder { get; init; }
}

/// <summary>Étape d'un plan et son avancement.</summary>
public sealed partial class RunStep : ObservableObject
{
    public RunStep(PlanStep step, int number, SecretMasker masker)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(masker);
        Step = step;
        Number = number;
        Title = masker.Apply(step.Title);
        TargetLabel = step.TargetLabel is { Length: > 0 } target ? masker.Apply(target) : null;
    }

    public PlanStep Step { get; }

    /// <summary>Numéro dans le plan, à partir de 1 ; 0 pour les vérifications.</summary>
    public int Number { get; }

    /// <summary>Numéro devant le titre, suivi d'une espace ; vide pour les vérifications.</summary>
    public string NumberText => Number == 0 ? string.Empty : $"{Number} ";

    public string Title { get; }

    /// <summary>Image visée (« Édition 6 : Windows 11 Pro »), ou null.</summary>
    public string? TargetLabel { get; }

    public string PhaseText => PlanTextRenderer.PhaseLabel(Step.Phase);

    public bool IsLongRunning => Step.IsLongRunning;

    /// <summary>Étape facultative : son échec n'arrête pas le plan.</summary>
    public bool IsOptional => Step.OnFailure == FailurePolicy.Continue;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    private RunStepStatus _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationText))]
    private TimeSpan? _duration;

    /// <summary>Erreur ou avertissements de l'étape, un par ligne ; null si tout va bien.</summary>
    [ObservableProperty]
    private string? _details;

    public bool IsRunning => Status == RunStepStatus.Running;

    /// <summary>Durée de l'étape ; vide si elle n'est pas terminée ou si elle a été immédiate.</summary>
    public string DurationText => Duration is { TotalSeconds: >= 1 } duration ? FinishText.Duration(duration) : string.Empty;

    public string StatusText => Status switch
    {
        RunStepStatus.Running => "En cours",
        RunStepStatus.Succeeded => "Réussie",
        RunStepStatus.Warning => "Avertissements",
        RunStepStatus.Failed => "Échec",
        RunStepStatus.Skipped => "Ignorée",
        RunStepStatus.Cancelled => "Annulée",
        RunStepStatus.NotRun => "Non exécutée",
        _ => "En attente",
    };
}

/// <summary>
/// Une exécution de plan suivie à l'écran : étapes, action en cours, sortie, avertissements puis résultat. Toutes les
/// méthodes de mise à jour s'appellent sur le thread de l'interface (voir <see cref="PlanRunService"/>).
/// </summary>
public sealed partial class PlanRun : ObservableObject
{
    /// <summary>Nombre de lignes de sortie gardées à l'écran ; le journal, lui, est complet.</summary>
    public const int MaxOutputLines = 2000;

    private readonly SecretMasker _masker;
    private readonly Dictionary<PlanStep, RunStep> _byStep = new(ReferenceEqualityComparer.Instance);
    private int _startedActions;

    public PlanRun(BuildPlan plan, PlanRunOptions options, DateTimeOffset startedAt, string? logFile = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(options);
        Plan = plan;
        Options = options;
        StartedAt = startedAt;
        LogFile = logFile;
        _masker = BuildService.GetMasker(plan);
        Title = _masker.Apply(plan.Title);
        Steps = new(plan.Steps.Select((step, i) => new RunStep(step, i + 1, _masker)));
        foreach (var row in Steps)
        {
            _byStep[row.Step] = row;
        }
    }

    public BuildPlan Plan { get; }

    public PlanRunOptions Options { get; }

    public string Title { get; }

    public DateTimeOffset StartedAt { get; }

    /// <summary>Journal complet de l'exécution, ou null (simulation).</summary>
    public string? LogFile { get; }

    public bool IsSimulation => Options.WhatIf;

    /// <summary>Étapes du plan, précédées des vérifications (numéro 0) si le moteur en a fait.</summary>
    public ObservableCollection<RunStep> Steps { get; }

    /// <summary>Dernières lignes de la sortie (<see cref="MaxOutputLines"/> au plus).</summary>
    public ObservableCollection<RunLine> Output { get; } = new();

    public ObservableCollection<string> Warnings { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private PlanRunState _state;

    /// <summary>Étape en cours, ou étape arrêtée une fois l'exécution terminée.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionText))]
    private RunStep? _currentStep;

    /// <summary>Action en cours, en une ligne.</summary>
    [ObservableProperty]
    private string? _currentAction;

    /// <summary>Progression de l'action en cours (0 à 100), null si elle est inconnue.</summary>
    [ObservableProperty]
    private double? _actionProgress;

    /// <summary>Progression de l'ensemble (0 à 100) : étapes terminées, puis avancement de l'étape en cours. Ne recule jamais.</summary>
    [ObservableProperty]
    private double _overallProgress;

    /// <summary>L'action en cours (montage, démontage…) ne doit pas être interrompue.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private bool _isUninterruptible;

    /// <summary>L'annulation est demandée : elle prend effet dès que possible.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private bool _isCancelling;

    /// <summary>Retour arrière en cours : les images montées sont démontées sans enregistrer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private bool _isRollingBack;

    /// <summary>Raison de l'échec ou de l'arrêt, null en cas de succès.</summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>Temps écoulé, tenu à jour chaque seconde ; durée totale une fois l'exécution terminée.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationText))]
    private TimeSpan _duration;

    /// <summary>Étape à laquelle reprendre après un échec ou une annulation, null si la reprise n'est pas possible.</summary>
    [ObservableProperty]
    private RunStep? _resumeStep;

    /// <summary>Résultat du moteur, null tant que l'exécution n'est pas terminée ou si elle n'a pas pu commencer.</summary>
    public ExecutionResult? Result { get; private set => SetProperty(ref field, value); }

    public bool IsRunning => State == PlanRunState.Running;

    public string DurationText => Duration.TotalSeconds < 1 && IsRunning ? "0 s" : FinishText.Duration(Duration);

    /// <summary>L'annulation peut être demandée ; pendant un montage, elle prend effet à la fin de l'opération.</summary>
    public bool CanCancel => IsRunning && !IsCancelling && !IsRollingBack;

    public string PositionText => CurrentStep is { Number: > 0 } step ? $"Étape {step.Number} sur {Plan.Steps.Count}" : string.Empty;

    public string StateText => State switch
    {
        PlanRunState.Running when IsRollingBack => "Retour arrière en cours",
        PlanRunState.Running when IsCancelling => IsUninterruptible ? "Annulation après cette opération" : "Annulation en cours",
        PlanRunState.Running => IsSimulation ? "Simulation en cours" : "Exécution en cours",
        PlanRunState.Succeeded => IsSimulation ? "Simulation réussie" : "Exécution réussie",
        PlanRunState.SucceededWithWarnings => IsSimulation ? "Simulation réussie" : "Exécution réussie",
        PlanRunState.CompletedWithErrors => "Exécution terminée avec des erreurs",
        PlanRunState.Cancelled => IsSimulation ? "Simulation annulée" : "Exécution annulée",
        _ => IsSimulation ? "Échec de la simulation" : "Échec de l'exécution",
    };

    public void OnStepStarted(PlanStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (!_byStep.TryGetValue(step, out var row))
        {
            if (step.Id != PlanExecutor.ChecksStepId)
            {
                return;
            }

            _byStep[step] = row = new RunStep(step, 0, _masker);
            Steps.Insert(0, row);
        }

        row.Status = RunStepStatus.Running;
        CurrentStep = row;
        CurrentAction = null;
        ActionProgress = null;
        IsUninterruptible = false;
        IsRollingBack = false;
        _startedActions = 0;
        Append(RunLineKind.Step, row.Number == 0 ? row.Title : $"Étape {row.Number}/{Plan.Steps.Count} : {row.Title}");
    }

    public void OnActionStarted(PlanStep step, PlanAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        CurrentAction = PlanTextRenderer.DescribeAction(action, _masker);
        ActionProgress = null;
        IsUninterruptible = !IsSimulation && IsUninterruptibleAction(action);

        // Une action d'une étape déjà terminée appartient au retour arrière de la portée que cette étape a ouverte.
        IsRollingBack = _byStep.TryGetValue(step, out var row) && row.Status is not (RunStepStatus.Running or RunStepStatus.Pending);
        _startedActions++;
        UpdateOverallProgress();
        if (!IsSimulation)
        {
            Append(RunLineKind.Command, CurrentAction);
        }
    }

    public void OnOutput(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        Append(line.StartsWith("> ", StringComparison.Ordinal) ? RunLineKind.Command : RunLineKind.Output, line);
    }

    public void OnProgress(double percent)
    {
        ActionProgress = Math.Clamp(percent, 0, 100);
        UpdateOverallProgress();
    }

    public void OnWarning(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Warnings.Add(message);
        Append(RunLineKind.Warning, message);
    }

    /// <param name="step">Étape terminée, ignorée ou non exécutée.</param>
    /// <param name="outcome">Issue.</param>
    /// <param name="duration">Durée, ignorée pour une étape qui n'a pas été exécutée.</param>
    /// <param name="error">Message d'erreur, déjà masqué.</param>
    /// <param name="warnings">Avertissements de l'étape, déjà masqués.</param>
    public void OnStepCompleted(PlanStep step, StepOutcome outcome, TimeSpan duration, string? error, IReadOnlyList<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(warnings);
        if (!_byStep.TryGetValue(step, out var row))
        {
            return;
        }

        row.Status = StatusOf(outcome);
        var details = (error is null ? [] : new[] { error }).Concat(warnings).ToList();
        row.Details = details.Count == 0 ? null : string.Join(Environment.NewLine, details);
        if (outcome is not (StepOutcome.Skipped or StepOutcome.NotRun))
        {
            row.Duration = duration;
        }

        if (outcome is StepOutcome.Failed or StepOutcome.Cancelled)
        {
            Append(RunLineKind.Error, error ?? $"{row.Title} : {row.StatusText}");
        }

        IsUninterruptible = false;
        UpdateOverallProgress();
    }

    /// <summary>Termine l'exécution avec le résultat du moteur.</summary>
    public void Complete(ExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Result = result;
        foreach (var message in result.RollbackErrors.Where(m => !Warnings.Contains(m)))
        {
            OnWarning(message);
        }

        var state = result switch
        {
            { Success: true } => Warnings.Count > 0 ? PlanRunState.SucceededWithWarnings : PlanRunState.Succeeded,
            { Cancelled: true } => PlanRunState.Cancelled,
            { Completed: true } => PlanRunState.CompletedWithErrors,
            _ => PlanRunState.Failed,
        };
        End(state, result.Duration, result.Error);
        if (!IsSimulation && result.ResumeStepId is { } id)
        {
            ResumeStep = Steps.FirstOrDefault(s => string.Equals(s.Step.Id, id, StringComparison.Ordinal));
        }
    }

    /// <summary>Termine une exécution que le moteur n'a pas pu mener (erreur inattendue).</summary>
    public void Abort(string error, TimeSpan duration) => End(PlanRunState.Failed, duration, error);

    /// <summary>L'action ne doit jamais être interrompue une fois lancée : l'image resterait à moitié montée.</summary>
    internal static bool IsUninterruptibleAction(PlanAction action) =>
        action is RunProcessAction { Arguments: { Length: > 0 } arguments } && DismService.IsUninterruptible(arguments);

    private void UpdateOverallProgress()
    {
        var done = (double)Steps.Count(s => s.Status is not (RunStepStatus.Pending or RunStepStatus.Running or RunStepStatus.NotRun));
        if (CurrentStep is { IsRunning: true } current)
        {
            var actions = Math.Max(1, current.Step.Actions.Count + current.Step.Finally.Count);
            done += Math.Clamp((Math.Max(0, _startedActions - 1) + ((ActionProgress ?? 0) / 100)) / actions, 0, 1);
        }

        OverallProgress = Math.Max(OverallProgress, Math.Min(100, 100 * done / Steps.Count));
    }

    private void End(PlanRunState state, TimeSpan duration, string? error)
    {
        Duration = duration;
        Error = error;
        CurrentAction = null;
        ActionProgress = null;
        IsUninterruptible = false;
        IsCancelling = false;
        IsRollingBack = false;

        // Exécution refusée avant la première étape : le moteur n'a rien notifié.
        foreach (var row in Steps.Where(s => s.Status is RunStepStatus.Pending or RunStepStatus.Running))
        {
            row.Status = RunStepStatus.NotRun;
        }

        CurrentStep = Steps.FirstOrDefault(s => s.Status is RunStepStatus.Failed or RunStepStatus.Cancelled);
        OverallProgress = state is PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings or PlanRunState.CompletedWithErrors ? 100 : OverallProgress;
        State = state;
        Append(
            state switch
            {
                PlanRunState.Succeeded => RunLineKind.Success,
                PlanRunState.SucceededWithWarnings => RunLineKind.Warning,
                _ => RunLineKind.Error,
            },
            $"{StateText} ({FinishText.Duration(duration)}).");
    }

    private void Append(RunLineKind kind, string text)
    {
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            Output.Add(new RunLine(kind, line));
        }

        while (Output.Count > MaxOutputLines)
        {
            Output.RemoveAt(0);
        }
    }

    private static RunStepStatus StatusOf(StepOutcome outcome) => outcome switch
    {
        StepOutcome.Succeeded => RunStepStatus.Succeeded,
        StepOutcome.SucceededWithWarnings => RunStepStatus.Warning,
        StepOutcome.Skipped => RunStepStatus.Skipped,
        StepOutcome.Cancelled => RunStepStatus.Cancelled,
        StepOutcome.NotRun => RunStepStatus.NotRun,
        _ => RunStepStatus.Failed,
    };
}
