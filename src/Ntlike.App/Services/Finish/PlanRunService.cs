using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.Core.Conversion;
using Ntlike.Core.Execution;
using Ntlike.Core.Media.Usb;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Finish;

/// <summary>Exécution terminée, dans l'historique de la session.</summary>
public sealed record PlanRunSummary(DateTimeOffset StartedAt, string Title, string StateText, PlanRunState State, string DurationText, string? LogFile)
{
    public string TimeText => StartedAt.ToString("HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>
/// Exécute un plan à la fois et tient à jour son suivi (<see cref="PlanRun"/>) sur le thread de l'interface. L'exécution
/// survit au changement de page ; la fermeture de l'application la fait annuler proprement.
/// </summary>
public sealed partial class PlanRunService : ObservableObject
{
    private const int MaxHistory = 20;

    private readonly BuildService _build;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly IUiDispatcher _dispatcher;
    private readonly IDialogService _dialogs;
    private readonly TimeProvider _clock;
    private readonly object _cancelSync = new();

    private CancellationTokenSource? _cancellation;
    private bool _cancelRequested;
    private bool _runningUninterruptible;
    private Task _completion = Task.CompletedTask;

    public PlanRunService(
        BuildService build,
        BusyService busy,
        ActivityLog log,
        IUiDispatcher dispatcher,
        IDialogService dialogs,
        AppLifetime lifetime,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        _build = build ?? throw new ArgumentNullException(nameof(build));
        _busy = busy ?? throw new ArgumentNullException(nameof(busy));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _clock = clock ?? TimeProvider.System;
        lifetime.AddCloseGuard(ConfirmClose);
        lifetime.AddShutdownTask("Fin de l'exécution en cours", token => _completion.WaitAsync(token));
    }

    /// <summary>Exécution en cours ou dernière exécution ; null si rien n'a été lancé.</summary>
    [ObservableProperty]
    private PlanRun? _current;

    [ObservableProperty]
    private bool _isRunning;

    /// <summary>Exécutions terminées de cette session, la plus récente d'abord.</summary>
    public ObservableCollection<PlanRunSummary> History { get; } = new();

    /// <summary>
    /// Exécute le plan (ou le simule) et retourne son suivi une fois terminé : un échec est décrit par
    /// <see cref="PlanRun.State"/> et <see cref="PlanRun.Error"/>, jamais levé. À appeler sur le thread de l'interface.
    /// </summary>
    /// <exception cref="InvalidOperationException">Une exécution est déjà en cours.</exception>
    public async Task<PlanRun> RunAsync(BuildPlan plan, PlanRunOptions options)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(options);
        if (IsRunning)
        {
            throw new InvalidOperationException("Une exécution est déjà en cours.");
        }

        var startedAt = _clock.GetLocalNow();
        var run = new PlanRun(plan, options, startedAt, options.WhatIf ? null : LogFileFor(plan, startedAt));
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Pas de Dispose : une annulation tardive pourrait encore exécuter ses rappels, et la source n'a pas de minuterie.
        var cancellation = new CancellationTokenSource();
        lock (_cancelSync)
        {
            _cancellation = cancellation;
            _cancelRequested = false;
            _runningUninterruptible = false;
        }

        _completion = finished.Task;
        Current = run;
        IsRunning = true;
        _log.Info($"{(options.WhatIf ? "Simulation" : "Exécution")} démarrée : {run.Title} ({FinishText.Count(plan.Steps.Count, "étape")}).");
        try
        {
            var started = _clock.GetTimestamp();
            using (_clock.CreateTimer(_ => _dispatcher.Post(ShowElapsed), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)))
            using (_busy.Begin(options.WhatIf ? "Simulation…" : "Exécution…"))
            {
                await ExecuteAsync(run, cancellation.Token);
            }

            void ShowElapsed()
            {
                // Un dernier battement peut arriver après la fin : la durée du moteur est la bonne.
                if (run.IsRunning)
                {
                    run.Duration = _clock.GetElapsedTime(started);
                }
            }
        }
        finally
        {
            lock (_cancelSync)
            {
                _cancellation = null;
            }

            await _dispatcher.InvokeAsync(() => IsRunning = false);
            finished.SetResult();
        }

        return run;
    }

    /// <summary>
    /// Demande l'annulation : l'action en cours est interrompue, les images montées sont démontées sans enregistrer. Une
    /// opération de montage déjà lancée se termine d'abord.
    /// </summary>
    /// <returns>Faux si rien n'est en cours ou si l'annulation est déjà demandée.</returns>
    public bool Cancel()
    {
        lock (_cancelSync)
        {
            if (_cancellation is null || _cancelRequested)
            {
                return false;
            }

            _cancelRequested = true;
            if (!_runningUninterruptible)
            {
                SignalCancellation();
            }
        }

        if (Current is { } run)
        {
            run.IsCancelling = true;
            _busy.Report(run.OverallProgress, run.StateText + "…");
        }

        _log.Warning(Current is { } current && ConversionPlanner.IsConversion(current.Plan) ? "Annulation demandée." : "Annulation demandée : les images montées vont être démontées sans enregistrer.");
        return true;
    }

    /// <summary>Attend la fin de l'exécution en cours (retour immédiat sinon).</summary>
    public Task WaitForCompletionAsync(CancellationToken cancellationToken = default) => _completion.WaitAsync(cancellationToken);

    /// <summary>Journal d'une exécution : <c>{espace de travail}\Logs\ntlike-20261222-143005.log</c>.</summary>
    private static string LogFileFor(BuildPlan plan, DateTimeOffset startedAt) =>
        WinPath.Combine(plan.Layout.LogDirectory, "ntlike-" + startedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".log");

    private async Task ExecuteAsync(PlanRun run, CancellationToken token)
    {
        var observer = new Observer(this, run);
        var options = new ExecutionOptions
        {
            WhatIf = run.Options.WhatIf,
            ContinueOnError = run.Options.ContinueOnError,
            AllowPlanWithErrors = run.Options.AllowPlanWithErrors,
            StartAtStepId = run.Options.Resume is null ? run.Options.StartAtStepId : null,
            Resume = run.Options.Resume,
            LogFile = run.LogFile,
        };

        var started = _clock.GetTimestamp();
        ExecutionResult? result = null;
        string? failure = null;
        try
        {
            // Hors du thread de l'interface : le moteur fait du travail synchrone (fichiers, registre) entre deux processus.
            result = await Task.Run(() => _build.ExecuteAsync(run.Plan, options, observer, token), CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = ex.Message;
        }

        await _dispatcher.InvokeAsync(() =>
        {
            observer.DrainAll();
            if (result is not null)
            {
                run.Complete(result);
            }
            else
            {
                run.Abort(failure!, _clock.GetElapsedTime(started));
            }

            Report(run);
        });
    }

    /// <summary>Journal d'activité et historique, une fois l'exécution terminée.</summary>
    private void Report(PlanRun run)
    {
        var duration = FinishText.Duration(run.Duration);
        var message = $"{run.StateText} : {run.Title} ({duration}).";
        switch (run.State)
        {
            case PlanRunState.Succeeded:
                _log.Success(message);
                break;
            case PlanRunState.SucceededWithWarnings:
            case PlanRunState.Cancelled:
                _log.Warning(message);
                break;
            default:
                _log.Error(run.Error is null ? message : $"{message} {run.Error}");
                break;
        }

        History.Insert(0, new PlanRunSummary(run.StartedAt, run.Title, run.StateText, run.State, duration, run.LogFile));
        while (History.Count > MaxHistory)
        {
            History.RemoveAt(History.Count - 1);
        }
    }

    /// <summary>
    /// Garde de fermeture : une exécution en cours est annulée (avec retour arrière) avant de quitter, si l'utilisateur est
    /// d'accord. Pendant un montage ou un démontage, il faut attendre : l'interrompre laisserait l'image inutilisable.
    /// </summary>
    private bool ConfirmClose()
    {
        if (!IsRunning || Current is not { } run)
        {
            return true;
        }

        if (run.IsSimulation)
        {
            Cancel();
            return true;
        }

        if (run.IsUninterruptible)
        {
            _dialogs.ShowWarning(
                "Fermer NTLike",
                "Montage ou démontage en cours : attendez la fin de cette opération.");
            return false;
        }

        if (!run.IsCancelling && !run.IsRollingBack
            && !_dialogs.Confirm(
                "Fermer NTLike",
                "Arrêter l'exécution et fermer NTLike ?\n" + (UsbKeyPlanner.IsUsbPlan(run.Plan) ? "La clé USB restera inachevée." : ConversionPlanner.IsConversion(run.Plan) ? "Le résultat inachevé sera effacé." : "L'image en cours sera démontée sans enregistrer."),
                isDanger: true))
        {
            return false;
        }

        Cancel();
        return true;
    }

    /// <summary>Début d'action, sur le thread du moteur : l'annulation en attente s'applique avant que l'action ne démarre.</summary>
    private void EnterAction(PlanRun run, PlanAction action)
    {
        lock (_cancelSync)
        {
            _runningUninterruptible = !run.IsSimulation && PlanRun.IsUninterruptibleAction(action);
            if (_cancelRequested)
            {
                SignalCancellation();
            }
        }
    }

    /// <summary>Fin d'étape, sur le thread du moteur : plus rien n'est en cours.</summary>
    private void LeaveStep()
    {
        lock (_cancelSync)
        {
            _runningUninterruptible = false;
            if (_cancelRequested)
            {
                SignalCancellation();
            }
        }
    }

    /// <summary>
    /// Annule le jeton (appelé sous <see cref="_cancelSync"/>). <see cref="CancellationTokenSource.CancelAsync"/> marque le
    /// jeton aussitôt et lance ailleurs les rappels qui arrêtent les processus.
    /// </summary>
    private void SignalCancellation()
    {
        if (_cancellation is { IsCancellationRequested: false } cancellation)
        {
            _ = cancellation.CancelAsync().ContinueWith(
                static t => Trace.WriteLine(t.Exception),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    /// <summary>
    /// Reçoit les événements du moteur sur des threads du pool et les applique sur celui de l'interface, dans l'ordre et par
    /// paquets : une commande bavarde ne doit pas saturer la file de messages.
    /// </summary>
    private sealed class Observer(PlanRunService owner, PlanRun run) : IExecutionObserver
    {
        private const int MaxEventsPerPass = 400;
        private readonly ConcurrentQueue<Action> _events = new();
        private int _isScheduled;

        public void StepStarted(PlanStep step, int stepNumber, int stepCount) => Post(() =>
        {
            run.OnStepStarted(step);
            owner._busy.Report(run.OverallProgress, run.PositionText.Length == 0 ? run.CurrentStep?.Title : $"{run.PositionText} : {run.CurrentStep?.Title}");
        });

        public void ActionStarted(PlanStep step, PlanAction action)
        {
            owner.EnterAction(run, action);
            Post(() => run.OnActionStarted(step, action));
        }

        public void Output(string line) => Post(() => run.OnOutput(line));

        public void Progress(double percent) => Post(() =>
        {
            run.OnProgress(percent);
            owner._busy.Report(run.OverallProgress);
        });

        public void Warning(string message) => Post(() =>
        {
            run.OnWarning(message);
            owner._log.Warning(message);
        });

        public void StepCompleted(PlanStep step, StepResult result)
        {
            owner.LeaveStep();

            // Copie immédiate : le résultat appartient au moteur.
            var (outcome, duration, error, warnings) = (result.Outcome, result.Duration, result.Error, result.Warnings.ToList());
            Post(() =>
            {
                run.OnStepCompleted(step, outcome, duration, error, warnings);
                owner._busy.Report(run.OverallProgress);
            });
        }

        /// <summary>Applique tout ce qui reste ; sur le thread de l'interface, une fois le moteur arrêté.</summary>
        public void DrainAll()
        {
            while (_events.TryDequeue(out var apply))
            {
                apply();
            }
        }

        private void Post(Action apply)
        {
            _events.Enqueue(apply);
            Schedule();
        }

        private void Schedule()
        {
            if (Interlocked.Exchange(ref _isScheduled, 1) == 0)
            {
                owner._dispatcher.Post(DrainSome);
            }
        }

        private void DrainSome()
        {
            Interlocked.Exchange(ref _isScheduled, 0);
            for (var i = 0; i < MaxEventsPerPass; i++)
            {
                if (!_events.TryDequeue(out var apply))
                {
                    return;
                }

                apply();
            }

            // Laisse l'interface traiter la saisie et l'affichage avant la suite : depuis son propre thread, le répartiteur
            // exécuterait la suite aussitôt, d'où le passage par un autre thread.
            if (!_events.IsEmpty)
            {
                _ = Task.Run(Schedule);
            }
        }
    }
}
