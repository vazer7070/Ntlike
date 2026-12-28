using System.Diagnostics;
using System.Globalization;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Execution;

public sealed partial class PlanExecutor
{
    /// <summary>Identifiant de l'étape « Vérifications », montrée à l'observateur sans faire partie du plan.</summary>
    public const string ChecksStepId = "checks";

    /// <summary>Identifiant de l'étape « Remise en état » d'une reprise, montrée comme celle des vérifications.</summary>
    public const string RecoveryStepId = "recovery";

    private sealed partial class Run
    {
        /// <summary>Vérifie, sans rien modifier, ce que demanderont les étapes à exécuter ; faux si l'exécution s'arrête là.</summary>
        private async Task<bool> RunChecksAsync(int startIndex)
        {
            if (WhatIf)
            {
                return true;
            }

            var steps = _plan.Steps.Where((_, i) => i >= startIndex && !IsAlreadyDone(i)).ToList();
            var actions = steps.SelectMany(s => s.Actions.Concat(s.Finally)).OfType<HostedAction>().Where(a => a.HasChecks).ToList();
            var space = MissingSpace(steps);
            if (actions.Count == 0 && space.Count == 0)
            {
                return true;
            }

            var step = new PlanStep { Id = ChecksStepId, Title = "Vérifications", Phase = PlanPhase.Prepare, Actions = [.. actions] };
            var result = new StepResult { StepId = step.Id, Title = step.Title };
            var context = new StepContext(step, result.Warnings);
            var problems = new List<string>();
            var stopwatch = Stopwatch.StartNew();
            _result.Checks = result;
            _observer.StepStarted(step, 0, StepCount);
            Log(ExecutionLogLevel.Info, step.Title);
            space.ForEach(message => AddWarning(context, message));

            foreach (var action in actions)
            {
                if (_cancellation.IsCancellationRequested)
                {
                    break;
                }

                _observer.ActionStarted(step, action);
                Log(ExecutionLogLevel.Info, "Contrôle : " + ActionText.Title(action));
                try
                {
                    await action.CheckAsync(new HostedActionContext(this, context, AddProblem), _cancellation).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    AddProblem(DescribeException(ex));
                }
            }

            var cancelled = _cancellation.IsCancellationRequested;
            if (problems.Count > 0 && !cancelled && (_options.AllowPlanWithErrors || _options.ContinueOnError))
            {
                problems.ForEach(message => AddWarning(context, message));
                problems.Clear();
            }

            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;
            result.Error = problems.Count > 0 ? string.Join(Environment.NewLine, problems) : cancelled ? "Étape annulée." : null;
            result.Outcome = cancelled ? StepOutcome.Cancelled
                : problems.Count > 0 ? StepOutcome.Failed
                : result.Warnings.Count > 0 ? StepOutcome.SucceededWithWarnings : StepOutcome.Succeeded;
            Log(
                result.Error is null ? ExecutionLogLevel.Info : ExecutionLogLevel.Error,
                $"{step.Title} : {OutcomeText(result.Outcome)} ({ActionText.Duration(result.Duration)})" + (result.Error is null ? "." : $" : {result.Error}"));
            _observer.StepCompleted(step, result);
            if (result.Error is null)
            {
                return true;
            }

            // Rien n'a commencé : aucun retour arrière, même pour une image que l'appelant dit encore montée.
            _scopes.Clear();
            for (var i = 0; i < _plan.Steps.Count; i++)
            {
                MarkNotExecuted(_plan.Steps[i], i < startIndex ? StepOutcome.Skipped : StepOutcome.NotRun);
            }

            _result.Cancelled = cancelled;
            _result.FailedStepId = step.Id;
            _result.ResumeStepId = steps.Count > 0 ? steps[0].Id : null;
            _result.ErrorCode = cancelled ? ExecutionErrorCodes.Cancelled : ExecutionErrorCodes.ChecksFailed;
            _result.Error = cancelled ? "Exécution annulée pendant les vérifications." : string.Join(" ", problems);
            return false;

            void AddProblem(string message)
            {
                // Deux opérations sur le même serveur trouvent le même problème.
                var masked = _masker.Apply(message);
                if (!problems.Contains(masked, StringComparer.Ordinal))
                {
                    problems.Add(masked);
                }
            }
        }

        /// <summary>Volumes trop petits pour ce que les étapes disent occuper.</summary>
        private List<string> MissingSpace(IEnumerable<PlanStep> steps) =>
            steps.SelectMany(s => s.DiskSpace)
                .Select(need => (need.Bytes, Volume: _owner._fileSystem.GetVolumeSpace(need.Path)))
                .Where(n => n.Volume is not null)
                .GroupBy(n => n.Volume!.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Volume: g.First().Volume!, Bytes: g.Sum(n => n.Bytes)))
                .Where(v => v.Volume.FreeBytes < v.Bytes)
                .Select(v => $"Espace libre sur {v.Volume.Name} : {FrenchFormat.Gigabytes(v.Volume.FreeBytes)}, environ {FrenchFormat.Gigabytes(v.Bytes)} nécessaires.")
                .ToList();
    }
}
