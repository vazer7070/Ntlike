using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Finish;
using Ntlike.Core.Compose;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;

namespace Ntlike.App.Services.Downloads;

/// <summary>
/// Construit une composition à la fois, avec un seul avancement et une seule annulation. La construction survit au changement de page ; fermer
/// l'application l'arrête proprement, et la prochaine demande la reprend.
/// </summary>
/// <remarks>Méthodes et propriétés s'utilisent sur le fil de l'interface.</remarks>
public sealed partial class CompositionRunner : ObservableObject
{
    private readonly ICompositions _compositions;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly IUiDispatcher _dispatcher;
    private readonly IDialogService _dialogs;
    private readonly ISleepBlocker _sleep;
    private readonly Lock _sync = new();
    private CancellationTokenSource? _cancellation;
    private bool _isUninterruptible;
    private Task _completion = Task.CompletedTask;

    /// <summary>Composition en cours.</summary>
    [ObservableProperty]
    private string? _name;

    [ObservableProperty]
    private bool _isRunning;

    /// <summary>L'arrêt est demandé ; un montage se termine d'abord.</summary>
    [ObservableProperty]
    private bool _isCancelling;

    /// <summary>Étape en cours.</summary>
    [ObservableProperty]
    private string? _text;

    /// <summary>Débit, ou rang de l'étape.</summary>
    [ObservableProperty]
    private string? _detail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText))]
    private double _percent;

    public CompositionRunner(ICompositions compositions, BusyService busy, ActivityLog log, IUiDispatcher dispatcher, IDialogService dialogs, ISleepBlocker sleep, AppLifetime lifetime)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        (_compositions, _busy, _log, _dispatcher, _dialogs, _sleep) = (compositions, busy, log, dispatcher, dialogs, sleep);
        lifetime.AddCloseGuard(ConfirmClose);
        lifetime.AddShutdownTask("Fin de la construction en cours", token => _completion.WaitAsync(token));
    }

    /// <summary>Arrondi vers le bas : 100 % n'est affiché qu'à la fin.</summary>
    public string PercentText => $"{(int)Percent} %";

    /// <summary>Construit, puis dit au journal ce qu'il en est. Un échec est dans le résultat, jamais levé.</summary>
    public async Task<CompositionOutcome> BuildAsync(Composition composition, bool ifNewer, bool withoutTrial)
    {
        ArgumentNullException.ThrowIfNull(composition);
        if (IsRunning || _busy.IsBusy)
        {
            return new CompositionOutcome(CompositionOutcomeState.Busy) { Error = "Une autre opération est en cours." };
        }

        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Pas de Dispose : une annulation tardive pourrait encore exécuter ses rappels, et la source n'a pas de minuterie.
        var cancellation = new CancellationTokenSource();
        lock (_sync)
        {
            (_cancellation, _isUninterruptible) = (cancellation, false);
        }

        (_completion, Name, Text, Detail, Percent, IsCancelling, IsRunning) = (finished.Task, composition.Name, "Lecture des publications", null, 0, false, true);
        _log.Info($"Construction demandée : {composition.Name}.");
        CompositionOutcome outcome;
        try
        {
            using (_sleep.Begin())
            using (_busy.Begin(composition.Name))
            {
                outcome = await _compositions.BuildAsync(
                    composition,
                    new ComposeOptions { IfNewer = ifNewer, WithoutTrial = withoutTrial, Progress = new Progress(this), Observer = new Observer(this) },
                    cancellation.Token).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            // Mot de passe non saisi : rien n'a commencé.
            outcome = new CompositionOutcome(CompositionOutcomeState.Cancelled) { Error = "Demande annulée." };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            outcome = new CompositionOutcome(CompositionOutcomeState.Failed) { Error = ex.Message };
        }
        finally
        {
            lock (_sync)
            {
                _cancellation = null;
            }

            await _dispatcher.InvokeAsync(() => IsRunning = false).ConfigureAwait(true);
            finished.SetResult();
        }

        Report(composition.Name, outcome);
        return outcome;
    }

    /// <summary>Demande l'arrêt ; un montage ou un démontage déjà lancé se termine d'abord.</summary>
    public void Cancel()
    {
        lock (_sync)
        {
            if (_cancellation is null || IsCancelling)
            {
                return;
            }

            IsCancelling = true;
            if (!_isUninterruptible)
            {
                Signal();
            }
        }

        Text = "Annulation…";
    }

    private void Report(string name, CompositionOutcome outcome)
    {
        switch (outcome.State)
        {
            case CompositionOutcomeState.Built:
                _log.Success($"Image construite : {name}{(outcome.Kept.Version is { } version ? ", " + version : string.Empty)}.");
                break;
            case CompositionOutcomeState.NothingToDo:
                _log.Info($"Image déjà à jour : {name}.");
                break;
            case CompositionOutcomeState.Cancelled:
                _log.Warning($"Construction arrêtée : {name}.");
                break;
            default:
                _log.Error($"{name} : {outcome.Error}{(outcome.Detail is null ? string.Empty : " " + string.Join(' ', outcome.Detail.Split('\n')))}");
                break;
        }
    }

    private bool ConfirmClose()
    {
        if (!IsRunning)
        {
            return true;
        }

        bool isUninterruptible;
        lock (_sync)
        {
            isUninterruptible = _isUninterruptible;
        }

        if (isUninterruptible)
        {
            _dialogs.ShowWarning("Fermer NTLike", "Montage ou démontage en cours : attendez la fin de cette opération.");
            return false;
        }

        if (!IsCancelling && !_dialogs.Confirm("Fermer NTLike", $"Arrêter « {Name} » et fermer NTLike ?\nLa construction reprendra où elle en est.", isDanger: true))
        {
            return false;
        }

        Cancel();
        return true;
    }

    private void Enter(PlanAction action)
    {
        lock (_sync)
        {
            _isUninterruptible = PlanRun.IsUninterruptibleAction(action);
            if (IsCancelling)
            {
                Signal();
            }
        }
    }

    private void Leave()
    {
        lock (_sync)
        {
            _isUninterruptible = false;
            if (IsCancelling)
            {
                Signal();
            }
        }
    }

    private void Signal()
    {
        if (_cancellation is { IsCancellationRequested: false } cancellation)
        {
            _ = cancellation.CancelAsync();
        }
    }

    private void Show(CompositionProgress progress) => _dispatcher.Post(() =>
    {
        if (!IsRunning)
        {
            return;
        }

        (Text, Detail, Percent) = (IsCancelling ? "Annulation…" : progress.Title, progress.Detail, progress.Percent);
        _busy.Report(Math.Floor(progress.Percent), $"{Name} : {Text}");
    });

    private sealed class Progress(CompositionRunner owner) : IProgress<CompositionProgress>
    {
        public void Report(CompositionProgress value) => owner.Show(value);
    }

    private sealed class Observer(CompositionRunner owner) : IExecutionObserver
    {
        public void StepStarted(PlanStep step, int stepNumber, int stepCount)
        {
        }

        public void ActionStarted(PlanStep step, PlanAction action) => owner.Enter(action);

        public void Output(string line)
        {
        }

        public void Progress(double percent)
        {
        }

        public void Warning(string message) => owner._log.Warning(message);

        public void StepCompleted(PlanStep step, StepResult result) => owner.Leave();
    }
}
