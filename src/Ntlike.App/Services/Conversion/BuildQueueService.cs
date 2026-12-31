using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Source;
using Ntlike.Core.Conversion;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Conversion;

/// <summary>
/// Exécute les constructions de la liste (<see cref="BuildQueue"/>) l'une après l'autre, chacune dans son espace de travail. L'exécution
/// survit au changement de page ; son suivi est celui de <see cref="PlanRunService"/>.
/// </summary>
public sealed partial class BuildQueueService : ObservableObject
{
    private readonly BuildQueue _queue;
    private readonly BuildService _build;
    private readonly PlanRunService _runs;
    private readonly IPresetFileStore _presets;
    private readonly IDialogService _dialogs;
    private readonly BusyService _busy;
    private readonly ISleepBlocker _sleep;
    private readonly ActivityLog _log;
    private readonly LinuxImageRead _readLinux;
    private readonly ConversionSourceRead _read;
    private readonly TimeProvider _clock;
    private CancellationTokenSource? _cancellation;
    private Task _completion = Task.CompletedTask;

    public BuildQueueService(
        BuildQueue queue,
        BuildService build,
        PlanRunService runs,
        IPresetFileStore presets,
        IDialogService dialogs,
        BusyService busy,
        ISleepBlocker sleep,
        ActivityLog log,
        AppLifetime lifetime,
        LinuxImageRead? readLinux = null,
        ConversionSourceRead? read = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        _queue = queue;
        _build = build;
        _runs = runs;
        _presets = presets;
        _dialogs = dialogs;
        _busy = busy;
        _sleep = sleep;
        _log = log;
        _readLinux = readLinux ?? ((_, _, _) => null);
        _read = read ?? ConversionSourceReader.Read;
        _clock = clock ?? TimeProvider.System;

        // Pendant une étape, la garde de PlanRunService a déjà demandé et annulé.
        lifetime.AddCloseGuard(() =>
        {
            if (IsRunning && !_runs.IsRunning)
            {
                Stop();
            }

            return true;
        });
        lifetime.AddShutdownTask("Fin de la liste des constructions", token => _completion.WaitAsync(token));
    }

    /// <summary>La liste est en cours d'exécution dans cette fenêtre.</summary>
    [ObservableProperty]
    private bool _isRunning;

    /// <summary>Une construction a changé d'état.</summary>
    public event EventHandler? Changed;

    /// <summary>Exécute les constructions en attente, dans leur ordre ; à appeler sur le thread de l'interface.</summary>
    /// <param name="stopOnError">S'arrête au premier échec ; les suivantes restent en attente.</param>
    /// <returns>Faux si la liste est déjà en cours dans un autre programme.</returns>
    public async Task<bool> RunAsync(bool stopOnError)
    {
        if (IsRunning || _runs.IsRunning)
        {
            return true;
        }

        using var reserved = _queue.TryRun();
        if (reserved is null)
        {
            return false;
        }

        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellation = new CancellationTokenSource();
        (_completion, _cancellation, IsRunning) = (finished.Task, cancellation, true);
        try
        {
            using (_sleep.Begin())
            {
                var secrets = await AskSecretsAsync(cancellation);
                while (secrets is not null && _queue.Next() is { } item)
                {
                    var state = await BuildAsync(item, secrets, cancellation);
                    if (state is BuildQueueState.Cancelled or BuildQueueState.Waiting || (stopOnError && state != BuildQueueState.Succeeded))
                    {
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Avant la première construction : toutes restent en attente.
        }
        finally
        {
            (_cancellation, IsRunning) = (null, false);
            finished.SetResult();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return true;
    }

    /// <summary>Arrête la construction en cours ; les suivantes restent en attente.</summary>
    public void Stop()
    {
        _cancellation?.Cancel();
        _runs.Cancel();
    }

    /// <summary>Demande au départ les secrets « à saisir » de toutes les constructions : la suite se passe de l'utilisateur.</summary>
    /// <returns>Réponses par preset, ou null si la personne renonce.</returns>
    private async Task<Answers?> AskSecretsAsync(CancellationTokenSource cancellation)
    {
        var cancellationToken = cancellation.Token;
        var answers = new Answers();
        foreach (var item in _queue.Load().Where(i => i.State == BuildQueueState.Waiting))
        {
            IReadOnlyList<(string Purpose, string? Label)> prompted;
            using (_busy.Begin("Lecture des constructions…", cancellation))
            {
                try
                {
                    var (preset, request) = await PrepareAsync(item, cancellationToken);
                    prompted = await _build.FindPromptedSecretsAsync(preset, request, cancellationToken);
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    // Sa construction dira pourquoi, à son tour.
                    continue;
                }
            }

            // Deux constructions du même fichier ont les mêmes secrets.
            var known = answers.For(item.Preset);
            foreach (var secret in prompted.Where(p => !known.ContainsKey(p)))
            {
                if (_dialogs.PromptSecret($"Secret requis : {item.Name}", string.IsNullOrWhiteSpace(secret.Label) ? secret.Purpose : secret.Label) is not { Length: > 0 } answer)
                {
                    return null;
                }

                known[secret] = answer;
            }
        }

        return answers;
    }

    private async Task<BuildQueueState> BuildAsync(BuildQueueItem item, Answers answers, CancellationTokenSource cancellation)
    {
        var cancellationToken = cancellation.Token;
        var started = _clock.GetLocalNow();
        Record(item.Id, i => (i.State, i.Started, i.Seconds, i.Error, i.Log, i.Report) = (BuildQueueState.Running, started, 0, null, null, null));
        var state = BuildQueueState.Failed;
        string? error = null;
        PlanRun? run = null;
        try
        {
            BuildPlan plan;
            using (_busy.Begin($"Préparation de « {item.Name} »…", cancellation))
            {
                await LeaveInterruptedAsync(item, cancellationToken);
                var (preset, request) = await PrepareAsync(item, cancellationToken);
                plan = await _build.CreatePlanAsync(preset, request, answers.For(item.Preset), cancellationToken);
            }

            if (plan.HasErrors && !item.AllowErrors)
            {
                error = plan.Issues.First(i => i.Severity == Core.Validation.IssueSeverity.Error).Message;
            }
            else
            {
                run = await _runs.RunAsync(plan, new PlanRunOptions { ContinueOnError = item.ContinueOnError, AllowPlanWithErrors = plan.HasErrors });
                error = run.Error;
                state = run.State switch
                {
                    PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings => BuildQueueState.Succeeded,
                    PlanRunState.CompletedWithErrors => BuildQueueState.CompletedWithErrors,
                    PlanRunState.Cancelled => BuildQueueState.Cancelled,
                    _ when run.Result?.ErrorCode == Core.Execution.ExecutionErrorCodes.AlreadyRunning => BuildQueueState.Waiting,
                    _ => BuildQueueState.Failed,
                };
            }
        }
        catch (OperationCanceledException)
        {
            state = BuildQueueState.Cancelled;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex.Message;
            _log.Error($"{item.Name} : {ex.Message}");
        }

        if (state == BuildQueueState.Waiting)
        {
            _dialogs.ShowWarning("Liste des constructions", error ?? "Une autre construction est en cours.");
        }

        Record(item.Id, i =>
        {
            i.State = state;
            i.Seconds = (_clock.GetLocalNow() - started).TotalSeconds;
            i.Error = state is BuildQueueState.Failed or BuildQueueState.CompletedWithErrors ? error : null;
            i.Log = run?.LogFile;
            i.Report = run?.Result?.ReportFile;
        });
        return state;
    }

    /// <summary>Preset, éditions et image d'aujourd'hui : la liste a pu être faite hier.</summary>
    private async Task<(Preset Preset, BuildRequest Request)> PrepareAsync(BuildQueueItem item, CancellationToken cancellationToken) => await Task.Run(
        () =>
        {
            var preset = _presets.Load(item.Preset).Preset;
            if (preset.System == PresetSystem.Linux)
            {
                var linux = _readLinux(item.Source, null, cancellationToken) ?? throw new IOException($"Image Linux introuvable : {item.Source}");
                return item.ChooseVariants(preset, linux) is { Count: > 0 } absent
                    ? throw new IOException($"Variante absente de {WinPath.GetFileName(item.Source)} : {string.Join(", ", absent)}.")
                    : (preset, item.ToRequest(linux: linux));
            }

            var images = _read(item.Source).Images.Select(i => i.AsShown()).ToList();
            var indexes = item.FindIndexes(images, out var missing);
            return missing.Count == 0
                ? (preset, item.ToRequest(indexes, images))
                : throw new IOException($"Édition absente de {WinPath.GetFileName(item.Source)} : {string.Join(", ", missing.Select(m => m.Name))}.");
        },
        cancellationToken);

    /// <summary>L'espace de travail n'appartient qu'à cette construction : ce qu'une coupure y a laissé est démonté sans question.</summary>
    private async Task LeaveInterruptedAsync(BuildQueueItem item, CancellationToken cancellationToken)
    {
        if (await Task.Run(() => _build.Journals.Interrupted(item.Workspace), cancellationToken) is { } journal)
        {
            var result = await Task.Run(() => _build.AbandonAsync(journal, cancellationToken), cancellationToken);
            if (!result.Success)
            {
                throw new IOException(result.Error ?? "La construction interrompue n'a pas pu être abandonnée.");
            }
        }
    }

    private void Record(string id, Action<BuildQueueItem> change)
    {
        try
        {
            _queue.Update(id, change);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _log.Warning($"Liste des constructions non enregistrée : {ex.Message}");
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Secrets saisis pour cette exécution seulement, par fichier de preset.</summary>
    private sealed class Answers
    {
        private readonly Dictionary<string, Dictionary<(string Purpose, string? Label), string>> _presets = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<(string Purpose, string? Label), string> For(string preset)
        {
            if (!_presets.TryGetValue(preset, out var answers))
            {
                _presets[preset] = answers = [];
            }

            return answers;
        }
    }
}
