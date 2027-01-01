using System.Security.Cryptography;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Execution;

public sealed partial class PlanExecutor
{
    /// <content>Journal de la construction (<see cref="ExecutionOptions.Journal"/>).</content>
    private sealed partial class Run
    {
        private BuildJournals? _journals;
        private DateTimeOffset _journalStart;
        private double _journalSeconds;

        /// <summary>Étapes du début déjà parcourues par <see cref="FollowScopes"/>.</summary>
        private int _followed;

        /// <summary>Étape dont l'échec ou l'annulation a arrêté le plan ; -1 sinon.</summary>
        private int _stoppedIndex = -1;

        private BuildJournal? Journal => WhatIf ? null : _options.Resume?.Journal ?? _options.Journal;

        /// <summary>Étape déjà faite par une exécution précédente de la même construction.</summary>
        private bool IsAlreadyDone(int index) => Journal is { } journal && index < journal.Steps.Count && journal.Steps[index].IsFinished;

        /// <summary>Remet en état ce que l'interruption a laissé ; tant que ce n'est pas fini, le journal garde l'état d'avant.</summary>
        private async Task RecoverAsync()
        {
            if (WhatIf || _options.Resume is not { Recovery: { Count: > 0 } recovery })
            {
                return;
            }

            var step = new PlanStep { Id = RecoveryStepId, Title = "Remise en état", Phase = PlanPhase.Prepare, Actions = [.. recovery] };
            var result = new StepResult { StepId = step.Id, Title = step.Title };
            var context = new StepContext(step, result.Warnings);
            _observer.StepStarted(step, 0, StepCount);
            Log(ExecutionLogLevel.Info, step.Title);
            foreach (var action in recovery)
            {
                try
                {
                    // Sans annulation : arrêtée au milieu, elle laisserait des montages que le journal ne connaît plus.
                    await ExecuteActionAsync(context, action, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Le montage qui suit dira ce qui manque vraiment.
                    AddWarning(context, DescribeException(ex));
                }
            }

            result.Outcome = result.Warnings.Count > 0 ? StepOutcome.SucceededWithWarnings : StepOutcome.Succeeded;
            _observer.StepCompleted(step, result);
        }

        /// <summary>Avant la première étape : la construction est en cours, avec ce processus.</summary>
        private void BeginJournal(int startIndex)
        {
            if (Journal is not { } journal)
            {
                return;
            }

            if (journal.Steps.Count != StepCount)
            {
                throw new InvalidOperationException("Le journal n'est pas celui de ce plan.");
            }

            (_journals, _journalStart, _journalSeconds) = (new BuildJournals(Files), _owner.Clock(), journal.Seconds);
            (journal.State, journal.Error, journal.ErrorCode) = (BuildState.Running, null, null);
            (journal.ProcessId, journal.ProcessStarted) = BuildJournals.ThisProcess;
            if (_options.Resume is not null || journal.Steps.Exists(s => s.IsFinished))
            {
                journal.Resumed.Add(_journalStart);
                journal.KeptSeconds += Math.Round(journal.Steps.Where(s => s.IsFinished).Sum(s => s.Seconds), 1);
            }

            if (_options.LogFile is { } log && !journal.Logs.Contains(log))
            {
                journal.Logs.Add(log);
            }

            for (var i = 0; i < StepCount; i++)
            {
                if (!journal.Steps[i].IsFinished)
                {
                    // Une étape à faire ne garde pas l'erreur de l'essai précédent.
                    journal.Steps[i].Reset();
                    journal.Steps[i].State = i < startIndex ? JournalStepState.NotRun : JournalStepState.Pending;
                }
            }

            if (_options.Resume is not null)
            {
                // Les portées retrouvées entrent au journal avant tout : une nouvelle coupure ne doit pas les faire oublier.
                for (_followed = 0; _followed < StepCount && IsAlreadyDone(_followed); _followed++)
                {
                    FollowScopes(_plan.Steps[_followed], _followed);
                }
            }

            // Commencée plus loin malgré une source remplacée : le journal garde celle qui a servi.
            if (journal.ModifiesSource || SourceUse.FirstKept(journal, _plan) < 0)
            {
                journal.Sources = [.. journal.Sources.Select(Current)];
            }
            else
            {
                journal.Sources = [.. journal.Sources.Select(s => s.Files > 0 ? s : Current(s))];
            }

            SaveJournal();
        }

        private void JournalStarted(PlanStep step, int index)
        {
            if (_journals is null)
            {
                return;
            }

            var entry = Journal!.Steps[index];
            entry.Reset();
            (entry.State, entry.Started) = (JournalStepState.Running, _owner.Clock());
            entry.Inputs = [.. StepFingerprint.Inputs(step, _plan.Layout).Select(p => Current(new JournalFile(p, 0, default))).Where(f => f.Files > 0)];
            SaveJournal();
        }

        private void JournalFinished(int index, StepResult result)
        {
            if (_journals is null)
            {
                return;
            }

            var entry = Journal!.Steps[index];
            entry.State = result.Outcome switch
            {
                StepOutcome.Succeeded => JournalStepState.Succeeded,
                StepOutcome.SucceededWithWarnings => JournalStepState.Warnings,
                StepOutcome.Failed => JournalStepState.Failed,
                StepOutcome.Cancelled => JournalStepState.Running,
                _ => JournalStepState.NotRun,
            };
            (entry.Seconds, entry.Error) = (Math.Round(result.Duration.TotalSeconds, 1), result.Error);
            (entry.Warnings, entry.Report) = ([.. result.Warnings], [.. result.Report]);
            if (result.Outcome is StepOutcome.Succeeded or StepOutcome.SucceededWithWarnings && _plan.System == PresetSystem.Windows)
            {
                // Une étape n'est finie que si son travail est sur le disque : une coupure ne doit pas en garder l'inscription seule.
                Files.FlushVolume(_plan.Layout.Root);
                if (_plan.Contents is { ModifiesSource: true } contents)
                {
                    Files.FlushVolume(contents.SourcePath);
                }
            }

            ReadOwnSource();

            Journal.Folders = [.. new[] { _plan.Layout.MediaDirectory, _plan.Layout.TempDirectory }.Where(Files.DirectoryExists)];

            SaveJournal();
        }

        /// <summary>La source modifiée sur place, telle que la construction vient de la laisser : une reprise verra si un autre l'a remplacée.</summary>
        private void ReadOwnSource()
        {
            if (Journal is { ModifiesSource: true } journal)
            {
                journal.Sources = [.. journal.Sources.Select(Current)];
            }
        }

        /// <summary>Portées d'une étape déjà faite : ouvertes par l'exécution précédente, et retrouvées par la reprise.</summary>
        private void FollowScopes(PlanStep step, int index)
        {
            if (step.OpensScope is { } opened && Journal!.Steps[index].State is JournalStepState.Succeeded or JournalStepState.Warnings)
            {
                _scopes.Add(new OpenScope(opened, step, Resumed: true));
            }

            if (step.ClosesScope is { } closed && ScopeIndex(closed.ScopeId) is var scope and >= 0)
            {
                _scopes.RemoveRange(scope, _scopes.Count - scope);
            }
        }

        /// <summary>Fin de l'exécution : état, empreintes des fichiers produits, rapport, puis étapes que le retour arrière a défaites.</summary>
        private async Task EndJournalAsync()
        {
            if (_journals is null)
            {
                return;
            }

            var journal = Journal!;
            ReadOwnSource();
            journal.State = _result.Cancelled ? BuildState.Cancelled
                : !_result.Completed ? BuildState.Failed
                : _result.Success ? BuildState.Succeeded : BuildState.CompletedWithErrors;
            (journal.Error, journal.ErrorCode) = (_result.Error, _result.ErrorCode);
            if (_plan.Contents is { WritesReport: true } contents)
            {
                try
                {
                    if (_result.Completed)
                    {
                        await ReadOutputsAsync(journal, contents).ConfigureAwait(false);
                    }

                    Tick(journal);
                    _result.ReportFile = journal.Report = BuildReportWriter.Write(Files, _plan, journal);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    var message = _masker.Apply("Rapport non écrit : " + ex.Message);
                    _observer.Warning(message);
                    Log(ExecutionLogLevel.Warning, message);
                }
            }

            if (journal.CanResume)
            {
                Undo(journal);
                journal.OpenScopes = await StillMountedAsync().ConfigureAwait(false);
            }

            SaveJournal();
        }

        /// <summary>
        /// Après le retour arrière, ce qui a été fait dans une portée ouverte n'existe plus : tout est à refaire à partir de son ouverture, sauf
        /// ce qu'un point de reprise a enregistré. L'étape qui a arrêté la construction est à refaire elle aussi, et garde son erreur.
        /// </summary>
        private void Undo(BuildJournal journal)
        {
            var stop = _stoppedIndex >= 0 ? journal.Steps[_stoppedIndex] : null;
            var (error, seconds, warnings, report) = (stop?.Error, stop?.Seconds ?? 0, stop?.Warnings.ToList(), stop?.Report.ToList());
            if (journal.OpenScopes.Count > 0 && journal.Steps.FindIndex(s => s.Id == journal.OpenScopes[0].StepId) is var opening and >= 0)
            {
                BuildResume.Undo(journal, _plan, opening);
            }

            journal.Steps.Where(s => s.State == JournalStepState.Running).ToList().ForEach(s => s.Reset());
            if (stop is not null)
            {
                (stop.State, stop.Error, stop.Seconds, stop.Warnings, stop.Report) = (JournalStepState.Pending, error, seconds, warnings!, report!);
            }
        }

        /// <summary>Images de cette construction que ni la remise en état ni le retour arrière n'ont pu démonter : la reprise ou l'abandon s'en chargera.</summary>
        private async Task<List<JournalScope>> StillMountedAsync()
        {
            JournalScope[] closed = [.. _options.Resume?.Closed ?? [], .. Journal!.Left, .. _rolledBack.Select(ToJournal)];
            if (!closed.Any(s => s.MountDirectory is not null) || _plan.System != PresetSystem.Windows)
            {
                return [];
            }

            var mounted = await _owner.GetMountedImagesAsync().ConfigureAwait(false);
            return [.. closed.Where(s => s.MountDirectory is not null && (mounted is null || s.FindIn(mounted) is not null)).DistinctBy(s => s.MountDirectory, StringComparer.OrdinalIgnoreCase)];
        }

        private static JournalScope ToJournal(OpenScope scope) => new(scope.Scope.ScopeId, scope.Step.Id, scope.Scope.MountDirectory, scope.Scope.ImageFile);

        private async Task ReadOutputsAsync(BuildJournal journal, BuildContents contents)
        {
            Note("Empreintes des fichiers produits.");
            var outputs = contents.Outputs.SelectMany(o => WinPath.GetExtension(o.Path).Equals(".swm", StringComparison.OrdinalIgnoreCase) ? Parts(o) : [o])
                .Select(o => (o.Label, o.Path, Stamp: Files.GetStamp(o.Path)))
                .Where(o => o.Stamp is not null);
            journal.Outputs = [.. await Task.WhenAll(outputs.Select(async o => new JournalOutput(o.Label, o.Path, o.Stamp!.Bytes, await HashAsync(o.Path).ConfigureAwait(false)))).ConfigureAwait(false)];
            if (!contents.ModifiesSource)
            {
                journal.Sources = [.. await Task.WhenAll(journal.Sources.Select(async s => s with { Sha256 = s.Sha256 ?? (Files.GetStamp(s.Path) == s.Stamp ? await HashAsync(s.Path).ConfigureAwait(false) : null) })).ConfigureAwait(false)];
            }

            IEnumerable<(string Label, string Path)> Parts((string Label, string Path) output) =>
                Files.EnumerateFiles(WinPath.GetDirectoryName(output.Path)!, WinPath.GetFileNameWithoutExtension(output.Path) + "*.swm", recurse: false).Select(f => (output.Label, f));
        }

        private async Task<string?> HashAsync(string path)
        {
            await Task.Yield();
            await using var file = Files.OpenRead(path);
            return file is null || _cancellation.IsCancellationRequested ? null : Convert.ToHexStringLower(await SHA256.HashDataAsync(file, CancellationToken.None).ConfigureAwait(false));
        }

        private JournalFile Current(JournalFile file) =>
            Files.GetStamp(file.Path) is { } stamp ? new JournalFile(file.Path, stamp.Bytes, stamp.Modified, stamp.Files) { Sha256 = stamp == file.Stamp ? file.Sha256 : null } : file;

        private void Tick(BuildJournal journal)
        {
            journal.Updated = _owner.Clock();
            journal.Seconds = Math.Round(_journalSeconds + (journal.Updated - _journalStart).TotalSeconds, 1);
        }

        private void SaveJournal()
        {
            var journal = Journal!;
            Tick(journal);
            if (journal.State == BuildState.Running)
            {
                journal.OpenScopes = [.. _scopes.Select(ToJournal)];
            }

            try
            {
                RestrictFolderOf(journal.Folder);
                _journals!.Save(journal);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !_logErrorReported)
            {
                _logErrorReported = true;
                var message = $"Journal de la construction non écrit : elle ne pourra pas être reprise ({ex.Message}).";
                _observer.Warning(message);
                Log(ExecutionLogLevel.Warning, message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Déjà dit.
            }
        }
    }
}
