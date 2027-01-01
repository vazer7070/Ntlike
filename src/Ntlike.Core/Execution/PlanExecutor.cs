using System.Diagnostics;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Execution;

/// <summary>Exécute un <see cref="BuildPlan"/> (portées, retours arrière, actions dynamiques DISM, simulation).</summary>
/// <remarks>
/// <para>Déroulement :</para>
/// <list type="number">
/// <item>Un plan qui contient des erreurs (<see cref="BuildPlan.HasErrors"/>) est refusé, sauf
/// <see cref="ExecutionOptions.AllowPlanWithErrors"/>.</item>
/// <item>Avant la première étape d'une exécution réelle, <see cref="HostedAction.CheckAsync"/> est appelée pour chaque opération
/// restante et l'espace libre est comparé à <see cref="PlanStep.DiskSpace"/>. Un problème arrête l'exécution
/// (<see cref="ExecutionErrorCodes.ChecksFailed"/>), sauf <see cref="ExecutionOptions.AllowPlanWithErrors"/> ou
/// <see cref="ExecutionOptions.ContinueOnError"/> ; un manque de place n'est qu'un avertissement.</item>
/// <item>Les étapes sont exécutées dans l'ordre, une <see cref="StepResult"/> par étape. Les actions d'une étape s'arrêtent
/// à la première erreur ; son bloc <see cref="PlanStep.Finally"/> s'exécute toujours (même après annulation), chaque
/// action indépendamment. Un échec du bloc « finally » fait échouer l'étape.</item>
/// <item>Portées : ouvertes au début de l'étape d'ouverture, fermées à la réussite de l'étape de fermeture (voir
/// <see cref="PlanScopes"/>). Sur échec (politique <see cref="FailurePolicy.Abort"/>) ou annulation, les retours arrière
/// des portées ouvertes s'exécutent de la plus interne à la plus externe (erreurs consignées dans
/// <see cref="ExecutionResult.RollbackErrors"/>, jamais levées), puis l'exécution s'arrête. Une étape d'ouverture
/// interrompue est donc annulée aussi, et le retour arrière d'une portée ne s'exécute jamais deux fois.</item>
/// <item>Si le plan continue (<see cref="FailurePolicy.Continue"/>, <see cref="ExecutionOptions.ContinueOnError"/>) après
/// l'échec de l'étape d'ouverture ou de fermeture d'une portée, celle-ci est abandonnée : retour arrière immédiat, et ses
/// étapes restantes ne sont pas exécutées (elles écriraient dans un dossier où aucune image n'est montée). Une portée
/// encore ouverte à la fin du plan est refermée par son retour arrière (avertissement).</item>
/// <item>Reprise (<see cref="ExecutionOptions.StartAtStepId"/>) : les étapes précédentes sont ignorées. Reprendre à
/// l'intérieur d'une portée dont l'étape d'ouverture serait ignorée est refusé, sauf
/// <see cref="ExecutionOptions.ResumeInOpenScopes"/> (l'image est certifiée toujours montée).</item>
/// <item>Simulation (<see cref="ExecutionOptions.WhatIf"/>) : aucun processus, aucun accès au système de fichiers, à
/// DISM ou au registre ; chaque action est décrite (secrets masqués, motifs des actions dynamiques). Seul le journal
/// demandé (<see cref="ExecutionOptions.LogFile"/>) est écrit.</item>
/// <item>Ruches résiduelles : une ruche <c>HKLM\NTLIKE_*</c> restée chargée après une exécution interrompue est déchargée au
/// début du plan (si son fichier se trouve dans le dossier de montage de l'espace de travail) et avant tout
/// <c>reg load</c> sous le même nom. Deux exécutions simultanées sur le même ordinateur sont empêchées par
/// <see cref="ExecutionOptions.LockFile"/>.</item>
/// </list>
/// </remarks>
public sealed partial class PlanExecutor
{
    private readonly IProcessRunner _runner;
    private readonly IFileSystem _fileSystem;
    private readonly IDismService _dism;
    private readonly IToolLocator _tools;
    private readonly IRegistryEditor? _registry;
    private readonly IServiceProvider? _services;

    /// <param name="runner">Exécution des processus (dism.exe, reg.exe, powershell.exe, takeown.exe…).</param>
    /// <param name="fileSystem">Accès aux fichiers de l'ordinateur de construction.</param>
    /// <param name="dism">Listes DISM pour les actions dynamiques (applications, capacités, fonctionnalités, paquets, pilotes).</param>
    /// <param name="tools">Outils externes (dism.exe, powershell.exe) ; par défaut ceux du PATH.</param>
    /// <param name="registry">Écriture native du registre pour <see cref="ApplyRegistryAction"/> (obligatoire hors simulation si le plan en contient).</param>
    public PlanExecutor(
        IProcessRunner runner,
        IFileSystem fileSystem,
        IDismService dism,
        IToolLocator? tools = null,
        IRegistryEditor? registry = null,
        IServiceProvider? services = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _dism = dism ?? throw new ArgumentNullException(nameof(dism));
        _tools = tools ?? DefaultToolLocator.Instance;
        _registry = registry;
        _services = services;
    }

    /// <summary>Attente entre deux tentatives (remplaçable dans les tests).</summary>
    internal Func<TimeSpan, CancellationToken, Task> DelayAsync { get; set; } = static (delay, token) => Task.Delay(delay, token);

    /// <summary>Images montées sur cet ordinateur ; null si DISM ne peut pas le dire.</summary>
    internal async Task<IReadOnlyList<MountedImageInfo>?> GetMountedImagesAsync()
    {
        try
        {
            return await _dism.GetMountedImagesAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DismException or InvalidOperationException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Horloge du journal (remplaçable dans les tests).</summary>
    internal Func<DateTimeOffset> Clock { get; set; } = static () => DateTimeOffset.Now;

    /// <summary>Exécute (ou simule) le plan.</summary>
    /// <param name="plan">Plan à exécuter.</param>
    /// <param name="options">Options (simulation, reprise, journal…).</param>
    /// <param name="observer">Événements d'exécution (interface, console).</param>
    /// <param name="cancellationToken">Annulation : l'action en cours est interrompue, les blocs « finally » et les retours arrière s'exécutent, puis le résultat est <see cref="ExecutionResult.Cancelled"/>.</param>
    /// <returns>Le résultat ; les échecs sont rapportés dans le résultat, jamais levés.</returns>
    public async Task<ExecutionResult> ExecuteAsync(BuildPlan plan, ExecutionOptions? options = null, IExecutionObserver? observer = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        using var run = new Run(this, plan, options ?? new ExecutionOptions(), observer ?? NullExecutionObserver.Instance, cancellationToken);
        return await run.ExecuteAsync().ConfigureAwait(false);
    }

    /// <summary>Échec d'une action, message français complet (titre de l'action et cause).</summary>
    private sealed class ExecutionActionException : Exception
    {
        public ExecutionActionException(string message, Exception? inner = null)
            : base(message, inner)
        {
        }

        /// <summary>Cause seule, sans le titre de l'action.</summary>
        public string? Reason { get; init; }

        /// <summary>Code de la commande en échec (celui que dism.exe écrit, sinon son code de sortie), ou null.</summary>
        public uint? ErrorCode { get; init; }
    }

    private enum StopReason
    {
        None,
        Failed,
        Cancelled,
    }

    /// <summary>Portée ouverte : son ouverture et l'étape qui l'a ouverte.</summary>
    private sealed record OpenScope(ScopeOpen Scope, PlanStep Step, bool Resumed = false);

    /// <summary>Étape en cours (ou portée en retour arrière) et destination de ses avertissements.</summary>
    private sealed record StepContext(PlanStep Step, List<string> Warnings, List<ReportEntry>? Report = null);

    /// <summary>État d'une exécution.</summary>
    private sealed partial class Run : IDisposable
    {
        private readonly PlanExecutor _owner;
        private readonly BuildPlan _plan;
        private readonly ExecutionOptions _options;
        private readonly SafeObserver _observer;
        private readonly CancellationToken _cancellation;
        private readonly SecretMasker _masker;
        private readonly ExecutionLog _log;
        private readonly ExecutionResult _result = new();
        private readonly List<OpenScope> _scopes = new();

        /// <summary>Portées annulées, de la plus externe à la plus interne.</summary>
        private readonly List<OpenScope> _rolledBack = new();
        private readonly HashSet<string> _scriptNames = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Étape dont le script a refusé avant d'avoir rien modifié (<see cref="PowerShellAction.RefusalExitCode"/>).</summary>
        private string? _refusedStepId;
        private readonly HashSet<string> _restricted = new(StringComparer.OrdinalIgnoreCase);
        private string? _pendingRightsNote;
        private bool _rightsNoted;
        private string? _yesAnswer;
        private bool _logErrorReported;
        private IDisposable? _lock;

        /// <summary>Processeurs laissés aux programmes ; null : tous.</summary>
        private int? _processors;

        /// <summary>DISM de cette construction : son journal, son dossier temporaire et ses processeurs.</summary>
        private readonly IDismService _dism;

        public Run(PlanExecutor owner, BuildPlan plan, ExecutionOptions options, IExecutionObserver observer, CancellationToken cancellation)
        {
            _owner = owner;
            _plan = plan;
            _options = options;
            _processors = options.Processors;
            _dism = owner._dism.WithProcessors(options.Processors);
            _cancellation = cancellation;
            _masker = new SecretMasker(options.SensitiveValues).WithLocalPaths(plan);
            if (!options.WhatIf && options.LogFile is { } logFile)
            {
                // Le journal est le premier fichier écrit : c'est lui qui crée l'espace de travail.
                RestrictFolderOf(logFile);
            }

            _log = ExecutionLog.Open(options.LogFile, _masker, owner.Clock);
            _observer = new SafeObserver(observer, _masker, _log);
        }

        private bool WhatIf => _options.WhatIf;

        private int StepCount => _plan.Steps.Count;

        public void Dispose()
        {
            _lock?.Dispose();
            _log.Dispose();
        }

        public async Task<ExecutionResult> ExecuteAsync()
        {
            var stopwatch = Stopwatch.StartNew();
            _result.WhatIf = WhatIf;
            if (_log.OpenError is { } logError)
            {
                _logErrorReported = true;
                _observer.Warning(logError);
            }

            Log(ExecutionLogLevel.Info, $"Début de l'exécution : {_plan.Title} ({ActionText.Count(StepCount, "étape", "étapes")})"
                                        + (WhatIf ? " — simulation, aucune action ne sera exécutée." : "."));
            try
            {
                if (CheckIssues() && TakeLock() && ResolveStart() is var start and >= 0 && await RunChecksAsync(start).ConfigureAwait(false))
                {
                    await RunStepsAsync(start).ConfigureAwait(false);
                }
            }
            finally
            {
                stopwatch.Stop();
                _result.Duration = stopwatch.Elapsed;
                LogSummary();
            }

            await EndJournalAsync().ConfigureAwait(false);
            return _result;
        }

        /// <summary>Refuse un plan contenant des erreurs (sauf option explicite).</summary>
        private bool CheckIssues()
        {
            var errors = _plan.Issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
            var warnings = _plan.Issues.Count(i => i.Severity == IssueSeverity.Warning);
            if (warnings > 0)
            {
                Log(ExecutionLogLevel.Info, $"Le plan comporte {ActionText.Count(warnings, "avertissement", "avertissements")} de planification.");
            }

            if (errors.Count == 0)
            {
                return true;
            }

            var details = string.Join(" ; ", errors.Take(5).Select(e => $"{e.Code} : {e.Message}")) + (errors.Count > 5 ? " ; …" : string.Empty);
            if (_options.AllowPlanWithErrors)
            {
                _observer.Warning($"Le plan contient {ActionText.Count(errors.Count, "erreur", "erreurs")} ({details}) : exécution forcée.");
                Log(ExecutionLogLevel.Warning, $"Exécution forcée malgré les erreurs du plan : {details}");
                return true;
            }

            Refuse(
                ExecutionErrorCodes.PlanHasErrors,
                $"Le plan contient {ActionText.Count(errors.Count, "erreur", "erreurs")} de validation : exécution refusée ({details}). Corriger le preset ou forcer l'exécution.");
            return false;
        }

        /// <summary>Refuse l'exécution si une autre est en cours sur cet ordinateur.</summary>
        private bool TakeLock()
        {
            if (WhatIf || string.IsNullOrWhiteSpace(_options.LockFile))
            {
                return true;
            }

            try
            {
                _lock = _owner._fileSystem.TryLock(_options.LockFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log(ExecutionLogLevel.Warning, $"Verrou {_options.LockFile} indisponible : {ex.Message}");
                return true;
            }

            if (_lock is null)
            {
                Refuse(ExecutionErrorCodes.AlreadyRunning, "Une autre construction est en cours sur cet ordinateur.");
            }

            return _lock is not null;
        }

        /// <summary>Index de la première étape à exécuter, ou -1 si la reprise est refusée.</summary>
        private int ResolveStart()
        {
            if (!WhatIf && _options.Resume is { } resume)
            {
                Note($"Reprise de la construction {resume.Journal.Id} à l'étape {resume.NextStep + 1}/{StepCount} : {_plan.Steps[Math.Min(resume.NextStep, StepCount - 1)].Title}.");
                return 0;
            }

            var requested = _options.StartAtStepId?.Trim();
            if (string.IsNullOrEmpty(requested))
            {
                return 0;
            }

            var index = PlanScopes.IndexOf(_plan.Steps, requested);
            if (index < 0)
            {
                Refuse(ExecutionErrorCodes.ResumeStepNotFound, $"Étape de reprise introuvable dans le plan : « {requested} ».");
                return -1;
            }

            if (PlanScopes.MountCheckOf(_plan.Steps, index) is >= 0 and var check)
            {
                index = check;
            }

            var step = _plan.Steps[index];
            var enclosing = PlanScopes.OpenScopesBefore(_plan.Steps, index);
            if (enclosing.Count > 0)
            {
                var outer = enclosing[0];
                if (!_options.ResumeInOpenScopes)
                {
                    Refuse(
                        ExecutionErrorCodes.ResumeInsideScope,
                        $"Reprise refusée : l'étape « {step.Id} » se trouve dans la portée « {outer.OpensScope!.ScopeId} » ouverte par l'étape « {outer.Id} », "
                        + $"qui serait ignorée. Reprendre à l'étape « {outer.Id} » (le retour arrière a annulé les modifications de la portée), "
                        + "ou certifier que l'image est toujours montée (option de reprise dans une portée ouverte).");
                    return -1;
                }

                foreach (var opening in enclosing)
                {
                    _scopes.Add(new OpenScope(opening.OpensScope!, opening, Resumed: true));
                    Note($"Portée « {opening.OpensScope!.ScopeId} » considérée comme ouverte (reprise, étape d'ouverture {opening.Id}).");
                }
            }

            Note($"Reprise à l'étape {index + 1}/{StepCount} : {step.Title} [{step.Id}].");
            return index;
        }

        private async Task RunStepsAsync(int startIndex)
        {
            var steps = _plan.Steps;
            var stop = StopReason.None;
            var nextIndex = steps.Count;
            PlanStep? stoppedStep = null;
            RestrictWorkspace();
            if (!WhatIf && startIndex < steps.Count)
            {
                // Reprise dans une image montée comprise : chaque étape charge et décharge ses propres ruches, aucune n'en attend une d'une étape précédente.
                try
                {
                    await ReleaseInterruptedHivesAsync(new StepContext(steps[startIndex], new List<string>()), dismOnly: false, _cancellation).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
                {
                    // L'annulation est traitée avant la première étape.
                }
            }

            await RecoverAsync().ConfigureAwait(false);
            BeginJournal(startIndex);
            for (var i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                if (i < startIndex)
                {
                    MarkNotExecuted(step, StepOutcome.Skipped);
                    continue;
                }

                if (IsAlreadyDone(i))
                {
                    if (i >= _followed)
                    {
                        FollowScopes(step, i);
                    }

                    MarkNotExecuted(step, StepOutcome.Skipped);
                    continue;
                }

                if (_cancellation.IsCancellationRequested)
                {
                    stop = StopReason.Cancelled;
                    nextIndex = i;
                    break;
                }

                if (step.OpensScope?.RequiredFile is { } required && !WhatIf && !Files.FileExists(required))
                {
                    var last = PlanScopes.LastStepOf(steps, i);
                    MarkDiscarded(i, $"{step.TargetLabel ?? step.Title} ignoré, fichier absent : {required}");
                    while (i < last)
                    {
                        MarkDiscarded(++i);
                    }

                    continue;
                }

                if (step.CleanSince is { } since && FailedSteps() is var failures && steps.Skip(steps.FindIndex(s => s.Id == since)).FirstOrDefault(s => failures.Contains(s.Id)) is { } cause)
                {
                    MarkDiscarded(i, $"{step.Title} : non faite, échec de {ShortText.Quote(cause.Title, 60)}");
                    continue;
                }

                var result = await ExecuteStepAsync(step, i).ConfigureAwait(false);
                if (result.Outcome == StepOutcome.Cancelled)
                {
                    stop = StopReason.Cancelled;
                    (stoppedStep, _stoppedIndex) = (step, i);
                    nextIndex = i + 1;
                    break;
                }

                if (result.Outcome == StepOutcome.Failed)
                {
                    _result.FailedStepId ??= step.Id;
                    if (step.OnFailure == FailurePolicy.Abort && !_options.ContinueOnError)
                    {
                        stop = StopReason.Failed;
                        (stoppedStep, _stoppedIndex) = (step, i);
                        nextIndex = i + 1;
                        break;
                    }

                    var why = step.OnFailure == FailurePolicy.Continue ? "étape facultative" : "poursuite demandée malgré les erreurs";
                    _observer.Warning($"L'étape « {step.Title} » [{step.Id}] a échoué : poursuite du plan ({why}).");
                    Log(ExecutionLogLevel.Warning, $"Poursuite du plan après l'échec de l'étape {step.Id} ({why}).");
                    i = await AbandonScopesAsync(step, i).ConfigureAwait(false);
                }
            }

            if (stop == StopReason.None)
            {
                if (_scopes.Count > 0)
                {
                    var ids = string.Join(", ", _scopes.Select(s => s.Scope.ScopeId));
                    var warning = $"Portées encore ouvertes à la fin du plan ({ids}) : leur retour arrière est exécuté.";
                    _observer.Warning(warning);
                    Log(ExecutionLogLevel.Warning, warning);
                    await RollbackAsync().ConfigureAwait(false);
                }

                _result.Completed = true;
                var failed = FailedSteps();
                _result.Success = failed.Count == 0;
                if (failed.Count > 0)
                {
                    _result.ErrorCode = ExecutionErrorCodes.CompletedWithErrors;
                    _result.Error = $"Plan terminé avec {ActionText.Count(failed.Count, "étape", "étapes")} en échec : {string.Join(", ", failed)}.";
                    _result.ResumeStepId = PlanScopes.SafeResumeStepId(_plan, failed[0]);
                }

                return;
            }

            var resumeStep = _scopes.Count > 0
                ? _scopes[0].Step.Id
                : stoppedStep?.Id ?? (nextIndex < steps.Count ? steps[nextIndex].Id : null);
            var rolledBack = _scopes.Count > 0;
            await RollbackAsync().ConfigureAwait(false);
            for (var i = nextIndex; i < steps.Count; i++)
            {
                MarkNotExecuted(steps[i], StepOutcome.NotRun);
            }

            _result.ResumeStepId = resumeStep;
            var rollbackText = rolledBack ? " Retour arrière des portées ouvertes effectué." : string.Empty;
            if (stop == StopReason.Cancelled)
            {
                _result.Cancelled = true;
                _result.FailedStepId ??= stoppedStep?.Id;
                _result.ErrorCode = ExecutionErrorCodes.Cancelled;
                _result.Error = "Exécution annulée" + (stoppedStep is null ? "." : $" pendant l'étape « {stoppedStep.Title} » [{stoppedStep.Id}].") + rollbackText;
            }
            else
            {
                var failedResult = _result.Steps.Last(s => s.StepId == stoppedStep!.Id);
                _result.ErrorCode = _refusedStepId == stoppedStep!.Id ? ExecutionErrorCodes.ChecksFailed : ExecutionErrorCodes.StepFailed;
                _result.Error = $"L'étape « {stoppedStep!.Title} » [{stoppedStep.Id}] a échoué : {failedResult.Error}" + rollbackText;
            }
        }

        private async Task ExecuteActionsAsync(StepContext context)
        {
            foreach (var action in context.Step.Actions)
            {
                _cancellation.ThrowIfCancellationRequested();
                await ExecuteActionAsync(context, action, _cancellation).ConfigureAwait(false);
            }
        }

        private async Task<StepResult> ExecuteStepAsync(PlanStep step, int index)
        {
            var number = index + 1;
            var result = new StepResult { StepId = step.Id, Title = step.Title };
            _result.Steps.Add(result);
            var stopwatch = Stopwatch.StartNew();
            _observer.StepStarted(step, number, StepCount);
            Log(ExecutionLogLevel.Info, $"Étape {number}/{StepCount} : {step.Title} [{step.Id}]"
                                        + (string.IsNullOrEmpty(step.TargetLabel) ? string.Empty : $" — {step.TargetLabel}"));
            if (step.OpensScope is { } opened)
            {
                _scopes.Add(new OpenScope(opened, step));
                Log(ExecutionLogLevel.Info, $"Ouverture de la portée « {opened.ScopeId} ».");
            }

            JournalStarted(step, index);
            var context = new StepContext(step, result.Warnings, result.Report);
            string? error = null;
            var cancelled = false;
            try
            {
                try
                {
                    await ExecuteActionsAsync(context).ConfigureAwait(false);
                }
                catch (ExecutionActionException ex) when (step.RestartOnCrash && ex.ErrorCode is { } code && Dism.DismErrors.IsCrash(code))
                {
                    _processors = Math.Max(1, Math.Min(_options.Processors ?? int.MaxValue, Environment.ProcessorCount) / 2);
                    Log(ExecutionLogLevel.Info, ex.Message);
                    AddWarning(context, $"Étape recommencée avec {ActionText.Count(_processors.Value, "processeur", "processeurs")} : {ex.Reason}");
                    await ExecuteActionsAsync(context).ConfigureAwait(false);
                }
                finally
                {
                    _processors = _options.Processors;
                }
            }
            catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
            {
                cancelled = true;
                Log(ExecutionLogLevel.Warning, "Annulation demandée : action interrompue.");
            }
            catch (Exception ex)
            {
                error = DescribeException(ex);
                Log(ExecutionLogLevel.Error, error);
            }

            var finallyErrors = new List<string>();
            foreach (var action in step.Finally)
            {
                try
                {
                    await ExecuteActionAsync(context, action, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    var message = DescribeException(ex);
                    finallyErrors.Add(message);
                    Log(ExecutionLogLevel.Error, "Bloc « finally » : " + message);
                }
            }

            if (finallyErrors.Count > 0)
            {
                var text = "bloc « finally » : " + string.Join(" ; ", finallyErrors);
                error = error is null ? char.ToUpperInvariant(text[0]) + text[1..] : error + " ; " + text;
            }

            result.Outcome = cancelled
                ? StepOutcome.Cancelled
                : error is not null
                    ? StepOutcome.Failed
                    : result.Warnings.Count > 0 ? StepOutcome.SucceededWithWarnings : StepOutcome.Succeeded;
            result.Error = cancelled
                ? (error is null ? "Étape annulée." : "Étape annulée ; " + error)
                : error;
            if (result.Error is not null)
            {
                result.Error = _masker.Apply(result.Error);
            }

            if (result.Outcome is StepOutcome.Succeeded or StepOutcome.SucceededWithWarnings && step.ClosesScope is { } closed)
            {
                var scopeIndex = ScopeIndex(closed.ScopeId);
                if (scopeIndex >= 0)
                {
                    _scopes.RemoveAt(scopeIndex);
                    Log(ExecutionLogLevel.Info, $"Fermeture de la portée « {closed.ScopeId} ».");
                }
            }

            AddPlannedReport(step, result);
            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;
            JournalFinished(index, result);
            Log(
                result.Outcome is StepOutcome.Failed or StepOutcome.Cancelled ? ExecutionLogLevel.Error : ExecutionLogLevel.Info,
                $"Étape {number}/{StepCount} {OutcomeText(result.Outcome)} ({ActionText.Duration(result.Duration)})"
                + (result.Error is null ? "." : $" : {result.Error}"));
            _observer.StepCompleted(step, result);
            return result;
        }

        /// <summary>
        /// Le plan continue après l'échec de <paramref name="step"/> : une portée que cette étape devait ouvrir ou fermer est
        /// abandonnée (retour arrière immédiat), et ses étapes restantes, fermeture comprise, ne sont pas exécutées.
        /// </summary>
        /// <returns>Index de la dernière étape traitée (<paramref name="index"/> si aucune étape n'est écartée).</returns>
        private async Task<int> AbandonScopesAsync(PlanStep step, int index)
        {
            var last = index;
            if (step.OpensScope is { } opened)
            {
                last = PlanScopes.LastStepOf(_plan.Steps, index);
                await RollbackScopeAsync(opened.ScopeId).ConfigureAwait(false);
                if (last > index)
                {
                    var skipped = _plan.Steps.Skip(index + 1).Take(last - index).ToList();
                    var warning = $"Portée « {opened.ScopeId} » non ouverte : {ActionText.Count(skipped.Count, "étape non exécutée", "étapes non exécutées")} ({string.Join(", ", skipped.Select(s => s.Id))}).";
                    _observer.Warning(warning);
                    Log(ExecutionLogLevel.Warning, warning);
                    for (var other = index + 1; other <= last; other++)
                    {
                        MarkDiscarded(other);
                    }
                }
            }

            if (step.ClosesScope is { } closed)
            {
                await RollbackScopeAsync(closed.ScopeId).ConfigureAwait(false);
            }

            return last;
        }

        /// <summary>Position de la dernière portée ouverte portant cet identifiant, ou -1.</summary>
        private int ScopeIndex(string scopeId) => _scopes.FindLastIndex(s => string.Equals(s.Scope.ScopeId, scopeId, StringComparison.Ordinal));

        /// <summary>Retour arrière d'une portée et de celles qu'elle contient ; sans effet si elle n'est pas ouverte.</summary>
        private async Task RollbackScopeAsync(string scopeId)
        {
            var index = ScopeIndex(scopeId);
            if (index >= 0)
            {
                await RollbackAsync(index).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Retour arrière des portées ouvertes, de la plus interne à celle d'index <paramref name="downTo"/> (par défaut la plus
        /// externe) ; les erreurs sont consignées. Chaque portée est retirée avant son retour arrière : il ne s'exécute qu'une fois.
        /// </summary>
        private async Task RollbackAsync(int downTo = 0)
        {
            if (_scopes.Count > downTo)
            {
                // Un DISM arrêté par l'annulation ou le délai laisse ses ruches chargées : l'image ne se démonterait pas.
                await ReleaseInterruptedHivesAsync(new StepContext(_scopes[^1].Step, new List<string>()), dismOnly: true, CancellationToken.None).ConfigureAwait(false);
            }

            while (_scopes.Count > downTo)
            {
                var scope = _scopes[^1];
                _scopes.RemoveAt(_scopes.Count - 1);
                _rolledBack.Insert(0, scope);
                Note($"Retour arrière de la portée « {scope.Scope.ScopeId} » (ouverte par l'étape {scope.Step.Id}).");
                var context = new StepContext(scope.Step, new List<string>());
                foreach (var action in scope.Scope.Rollback)
                {
                    try
                    {
                        await ExecuteActionAsync(context, action, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        var message = _masker.Apply($"Retour arrière de la portée « {scope.Scope.ScopeId} » : {DescribeException(ex)}");
                        _result.RollbackErrors.Add(message);
                        Log(ExecutionLogLevel.Error, message);
                        _observer.Warning(message);
                    }
                }
            }
        }

        /// <summary>Étape écartée alors que le plan continue : la reprise ne la refera pas.</summary>
        private void MarkDiscarded(int index, string? warning = null)
        {
            MarkNotExecuted(_plan.Steps[index], StepOutcome.NotRun, warning);
            JournalFinished(index, _result.Steps[^1]);
        }

        /// <summary>Identifiants des étapes en échec, exécutions précédentes de la même construction comprises.</summary>
        private List<string> FailedSteps() =>
            [.. _plan.Steps.Where((s, i) => _result.Steps.Any(r => r.StepId == s.Id && r.Outcome == StepOutcome.Failed)
                || (Journal?.Steps[i].State == JournalStepState.Failed)).Select(s => s.Id)];

        private void MarkNotExecuted(PlanStep step, StepOutcome outcome, string? warning = null)
        {
            var result = new StepResult { StepId = step.Id, Title = step.Title, Outcome = outcome };
            _result.Steps.Add(result);
            if (outcome == StepOutcome.NotRun)
            {
                AddPlannedReport(step, result);
            }

            if (warning is not null)
            {
                warning = _masker.Apply(warning);
                result.Warnings.Add(warning);
                _observer.Warning(warning);
                Log(ExecutionLogLevel.Warning, warning);
            }

            Log(ExecutionLogLevel.Info, $"Étape {step.Id} {OutcomeText(outcome)}.");
            _observer.StepCompleted(step, result);
        }

        private void Refuse(string code, string message)
        {
            _result.ErrorCode = code;
            _result.Error = _masker.Apply(message);
            Log(ExecutionLogLevel.Error, $"{code} : {message}");
            foreach (var step in _plan.Steps)
            {
                _result.Steps.Add(new StepResult { StepId = step.Id, Title = step.Title, Outcome = StepOutcome.NotRun });
            }
        }

        private void LogSummary()
        {
            var warnings = _result.Warnings.Count();
            var status = _result.Success
                ? warnings > 0 ? "succès avec avertissements" : "succès"
                : _result.Cancelled ? "annulée" : "échec";
            Log(
                _result.Success ? ExecutionLogLevel.Info : ExecutionLogLevel.Error,
                $"Fin de l'exécution{(WhatIf ? " (simulation)" : string.Empty)} : {status} en {ActionText.Duration(_result.Duration)}"
                + (warnings > 0 ? $", {ActionText.Count(warnings, "avertissement", "avertissements")}" : string.Empty)
                + (_result.RebootRequired ? ", redémarrage requis" : string.Empty)
                + (_result.Error is null ? "." : $". {_result.Error}"));
            if (!_result.Success && _result.ResumeStepId is { } resume)
            {
                Log(ExecutionLogLevel.Info, $"Point de reprise conseillé : {resume}");
            }
        }

        private static string OutcomeText(StepOutcome outcome) => outcome switch
        {
            StepOutcome.Succeeded => "réussie",
            StepOutcome.SucceededWithWarnings => "réussie avec avertissements",
            StepOutcome.Failed => "en échec",
            StepOutcome.Skipped => "ignorée (reprise)",
            StepOutcome.Cancelled => "annulée",
            StepOutcome.NotRun => "non exécutée",
            _ => outcome.ToString(),
        };

        /// <summary>Message d'erreur lisible (explication DISM comprise).</summary>
        private static string DescribeException(Exception exception) => exception switch
        {
            ExecutionActionException action => action.Message,
            DismException dism when !string.IsNullOrWhiteSpace(dism.Explanation) => $"{dism.Message} ({dism.Explanation})",
            AggregateException { InnerExceptions.Count: 1 } aggregate => DescribeException(aggregate.InnerExceptions[0]),
            _ => exception.Message,
        };

        /// <summary>Journal et observateur (sortie) : message de l'exécuteur.</summary>
        private void Note(string message)
        {
            Log(ExecutionLogLevel.Info, message);
            _observer.Output(message);
        }

        /// <summary>Journal ; une erreur d'écriture (disque plein…) désactive le journal et est signalée une fois.</summary>
        private void Log(ExecutionLogLevel level, string message)
        {
            _log.Write(level, message);
            if (!_logErrorReported && _log.OpenError is { } error)
            {
                _logErrorReported = true;
                _observer.Warning(error);
            }
        }

        /// <summary>Ligne du rapport de construction, secrets masqués.</summary>
        private void Contribute(StepContext context, ReportEntry entry) => context.Report?.Add(Complete(context.Step, entry));

        /// <summary>Lignes que le plan attribue à l'étape, selon son issue.</summary>
        private void AddPlannedReport(PlanStep step, StepResult result) =>
            result.Report.AddRange((step.Report.Count > 0 ? step.Report : result.Report.Count > 0 ? [] : StepReport.Of(step)).Select(e => Complete(step, result.Outcome switch
            {
                StepOutcome.Succeeded or StepOutcome.SucceededWithWarnings => e,
                StepOutcome.NotRun => e with { Status = ReportStatus.NotRun },
                _ => e with { Status = ReportStatus.Failed, Detail = result.Error },
            })));

        private ReportEntry Complete(PlanStep step, ReportEntry entry) => entry with
        {
            Name = _masker.Apply(entry.Name),
            Detail = entry.Detail is null ? null : _masker.Apply(entry.Detail),
            Image = entry.Image ?? step.TargetLabel,
            StepId = step.Id,
        };

        private void AddWarning(StepContext context, string message)
        {
            var masked = _masker.Apply(message);
            context.Warnings.Add(masked);
            Log(ExecutionLogLevel.Warning, masked);
            _observer.Warning(masked);
        }
    }

    /// <summary>Observateur protégé : secrets masqués, exceptions consignées et ignorées.</summary>
    private sealed class SafeObserver
    {
        private const int MaxReportedFailures = 5;
        private readonly IExecutionObserver _inner;
        private readonly SecretMasker _masker;
        private readonly ExecutionLog _log;
        private int _failures;

        public SafeObserver(IExecutionObserver inner, SecretMasker masker, ExecutionLog log)
        {
            _inner = inner;
            _masker = masker;
            _log = log;
        }

        public void StepStarted(PlanStep step, int number, int count) => Invoke(() => _inner.StepStarted(step, number, count));

        public void ActionStarted(PlanStep step, PlanAction action) => Invoke(() => _inner.ActionStarted(step, action));

        public void Output(string line) => Invoke(() => _inner.Output(_masker.Apply(line)));

        public void Progress(double percent) => Invoke(() => _inner.Progress(percent));

        public void Warning(string message) => Invoke(() => _inner.Warning(_masker.Apply(message)));

        public void StepCompleted(PlanStep step, StepResult result) => Invoke(() => _inner.StepCompleted(step, result));

        private void Invoke(Action call)
        {
            try
            {
                call();
            }
            catch (Exception ex)
            {
                if (++_failures <= MaxReportedFailures)
                {
                    _log.Write(ExecutionLogLevel.Warning, $"L'observateur d'exécution a levé une exception (ignorée) : {ex.GetType().Name} : {ex.Message}");
                }
            }
        }
    }
}
