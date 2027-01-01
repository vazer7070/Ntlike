using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Execution;

/// <summary>Nature d'un changement entre la construction interrompue et le plan d'aujourd'hui.</summary>
public enum ResumeChangeKind
{
    Added,
    Removed,
    Changed,

    /// <summary>Fichier de l'ordinateur modifié depuis.</summary>
    File,
}

/// <summary>Changement depuis l'interruption : étape du plan, ou fichier.</summary>
public sealed record ResumeChange(ResumeChangeKind Kind, string Name);

/// <summary>
/// Reprise d'une construction : ce qui a changé depuis, ce qui est vraiment fait, et ce qu'il faut remettre en état avant de continuer.
/// </summary>
/// <remarks>
/// Le journal repris (<see cref="Journal"/>) porte la décision : l'exécution saute ses étapes finies et fait les autres. Une image montée
/// intacte est gardée si l'étape coupée peut être refaite sur place ; sinon elle est démontée sans enregistrer, et ses étapes sont refaites
/// depuis le montage ou le dernier point de reprise. La reprise donne ainsi les fichiers d'une construction d'une traite.
/// </remarks>
public sealed class BuildResume
{
    private BuildResume(BuildJournal journal) => Journal = journal;

    /// <summary>Journal du plan d'aujourd'hui, avec les étapes déjà faites.</summary>
    public BuildJournal Journal { get; }

    /// <summary>Titre de l'étape où la construction s'est arrêtée, et son rang à partir de 1 ; null si elle s'est arrêtée entre deux étapes finies.</summary>
    public (int Number, string Title)? Stopped { get; private init; }

    /// <summary>Première étape à faire (index).</summary>
    public int NextStep => Math.Max(0, Journal.NextStep);

    /// <summary>Toutes les étapes étaient finies : il ne reste qu'à écrire le rapport.</summary>
    public bool IsComplete => Journal.NextStep < 0;

    /// <summary>Étapes gardées.</summary>
    public int KeptSteps => Journal.Steps.Count(s => s.IsFinished);

    /// <summary>Étapes finies à refaire.</summary>
    public int RedoneSteps { get; private init; }

    public IReadOnlyList<ResumeChange> Changes { get; private init; } = [];

    /// <summary>Pourquoi des étapes finies sont refaites ; null s'il n'y en a pas.</summary>
    public string? Reason { get; private init; }

    /// <summary>La source, déjà modifiée par la construction, ne peut pas retrouver son état d'origine.</summary>
    public bool KeepsModifiedSource { get; private init; }

    /// <summary>Actions à exécuter avant la première étape : remontage, démontage sans enregistrer, nettoyage.</summary>
    public IReadOnlyList<PlanAction> Recovery { get; private init; } = [];

    /// <summary>Portées que <see cref="Recovery"/> démonte.</summary>
    internal IReadOnlyList<JournalScope> Closed { get; private init; } = [];

    /// <summary>Compare une construction interrompue au plan d'aujourd'hui et à l'état de l'ordinateur ; ne modifie rien.</summary>
    /// <param name="old">Construction à reprendre.</param>
    /// <param name="plan">Plan refait avec la date de la construction (<see cref="BuildJournal.PlanDate"/>).</param>
    /// <param name="files">Fichiers de l'ordinateur.</param>
    /// <param name="dism">Images montées.</param>
    /// <param name="tools">Emplacement de dism.exe.</param>
    /// <param name="masker">Celui de l'exécution.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static async Task<BuildResume> AnalyzeAsync(
        BuildJournal old,
        BuildPlan plan,
        IFileSystem files,
        IDismService dism,
        IToolLocator tools,
        SecretMasker? masker = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(old);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(dism);
        ArgumentNullException.ThrowIfNull(tools);
        var analysis = new Analysis(old, plan, BuildJournal.For(plan, masker), files, dism, tools);
        return await analysis.RunAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Plan qui rend l'ordinateur propre après une construction interrompue : ruches, images montées, session Linux, fichiers temporaires.</summary>
    /// <param name="journal">Construction à abandonner.</param>
    /// <param name="tools">Emplacement de dism.exe.</param>
    /// <param name="mounted">Images montées, si elles sont connues : celle d'un autre n'est pas touchée.</param>
    public static BuildPlan AbandonPlan(BuildJournal journal, IToolLocator tools, IReadOnlyList<MountedImageInfo>? mounted = null)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(tools);
        var layout = new WorkspaceLayout(journal.Workspace);
        var scopes = journal.OpenScopes.Where(s => s.MountDirectory is not null && !s.IsTaken(mounted ?? [])).ToList();
        var actions = new List<PlanAction>();
        if (journal.System == PresetSystem.Linux)
        {
            // L'ouverture d'une session range ce que les autres ont laissé.
            actions.AddRange([new OpenLinuxSessionAction { Space = 0 }, new CloseLinuxSessionAction()]);
        }
        else
        {
            foreach (var scope in scopes.AsEnumerable().Reverse())
            {
                actions.AddRange(Discard(tools, layout, scope.MountDirectory!, scope.FindIn(mounted ?? []) is not { IsOk: true }));
            }

            actions.Add(DismCommand.Create(tools, layout, DismArgs.CleanupMountpoints(), "Nettoyage des points de montage DISM") with { AllowFailure = true });
            actions.AddRange(scopes.Where(s => WinPath.IsUnder(s.MountDirectory!, layout.MountDirectory)).Select(s => Empty(s.MountDirectory!)));
        }

        actions.AddRange([new DeletePathAction(layout.TempDirectory) { Description = "Fichiers temporaires" }, new DeletePathAction(layout.ScratchDirectory) { Description = "Fichiers temporaires de DISM" }]);
        return new BuildPlan
        {
            Title = $"Abandon de {journal.Preset}",
            PresetName = journal.Preset,
            System = journal.System,
            Layout = layout,
            Steps = [new PlanStep { Id = "abandon", Title = "Remise en état de l'ordinateur", Phase = PlanPhase.Cleanup, Actions = actions }],
        };
    }

    /// <summary>
    /// Étapes à refaire quand la portée ouverte par <paramref name="opening"/> est annulée : son ouverture et ce qui suit, sauf ce qu'un point
    /// de reprise a enregistré.
    /// </summary>
    internal static void Undo(BuildJournal journal, BuildPlan plan, int opening)
    {
        var committed = -1;
        if (plan.Steps[opening].OpensScope is { } scope)
        {
            var last = PlanScopes.LastStepOf(plan.Steps, opening);
            for (var i = opening + 1; i <= last; i++)
            {
                if (plan.Steps[i].Commits?.ScopeId == scope.ScopeId && journal.Steps[i].State is JournalStepState.Succeeded or JournalStepState.Warnings)
                {
                    committed = i;
                }
            }
        }

        journal.Steps[opening].Reset();
        for (var i = Math.Max(opening, committed) + 1; i < journal.Steps.Count; i++)
        {
            journal.Steps[i].Reset();
        }
    }

    /// <summary>Démonte sans enregistrer, après un remontage si plus aucun programme ne sert l'image.</summary>
    private static IEnumerable<PlanAction> Discard(IToolLocator tools, WorkspaceLayout layout, string mount, bool remounts)
    {
        if (remounts)
        {
            yield return DismCommand.Create(tools, layout, DismArgs.RemountImage(mount), $"Remontage de {mount}") with { AllowFailure = true };
        }

        yield return DismCommand.Create(tools, layout, DismArgs.UnmountImage(mount, commit: false), $"Démontage de {mount} sans enregistrer") with { AllowFailure = true, Retries = 2, RetryDelaySeconds = 10 };
    }

    /// <summary>Ce qu'un montage perdu a laissé dans son dossier.</summary>
    private static DeletePathAction Empty(string mount) => new(mount) { TakeOwnership = true, Description = "Reste du dossier de montage" };

    private sealed class Analysis(BuildJournal old, BuildPlan plan, BuildJournal journal, IFileSystem files, IDismService dism, IToolLocator tools)
    {
        private readonly List<ResumeChange> _changes = [];
        private readonly List<PlanAction> _recovery = [];
        private readonly List<JournalScope> _closed = [];

        /// <summary>Portées que la construction croyait ouvertes ; aucune après un retour arrière.</summary>
        private List<JournalScope> _open = old.OpenScopes;
        private List<MountedImageInfo> _mounted = [];
        private string? _reason;

        /// <summary>Étape à refaire : coupée, ou en échec au moment de l'arrêt ; -1 si la construction s'est arrêtée entre deux étapes.</summary>
        private int _cut = -1;

        /// <summary>DISM enregistrait l'image, maintenant perdue : son fichier a, ou non, reçu les modifications.</summary>
        private bool _wasSaving;

        /// <summary>La source n'est plus celle que la construction avait modifiée.</summary>
        private bool _isSourceReplaced;

        public async Task<BuildResume> RunAsync(CancellationToken cancellationToken)
        {
            if (old.State != BuildState.Running)
            {
                _open = [];
            }

            _cut = FindCut();
            var stopped = _cut;
            var finished = Enumerable.Range(0, old.Steps.Count).Count(WasFinished);
            var changed = CompareSteps(stopped);
            journal.Logs.AddRange(old.Logs);
            journal.Resumed.AddRange(old.Resumed);
            (journal.Seconds, journal.KeptSeconds) = (old.Seconds, old.KeptSeconds);
            journal.Sources = [.. journal.Sources.Select(s => old.Sources.FirstOrDefault(o => WinPath.EqualsPath(o.Path, s.Path)) ?? s)];
            var isUnknown = false;
            if (old.OpenScopes.Count > 0 && plan.System == PresetSystem.Windows)
            {
                try
                {
                    _mounted = [.. await dism.GetMountedImagesAsync(cancellationToken).ConfigureAwait(false)];
                }
                catch (Exception ex) when (ex is DismException or InvalidOperationException or IOException or PlatformNotSupportedException)
                {
                    // État inconnu : les images sont considérées comme perdues.
                    isUnknown = true;
                }
            }

            if (old.State != BuildState.Running)
            {
                // Ce que le retour arrière n'a pas pu démonter ; ses étapes sont déjà à refaire.
                Close([.. old.OpenScopes.Where(s => isUnknown || Mounted(s) is not null)]);
            }

            if (await SourceProblemAsync(cancellationToken).ConfigureAwait(false) is { } problem)
            {
                Restart(problem);
            }
            else if (changed is { } index && journal.Steps.Skip(index).Any(s => s.IsFinished))
            {
                Rewind(index);
            }
            else
            {
                Continue(stopped, changed);
            }

            // Une étape commencée et gardée est refaite.
            journal.Steps.Where(s => s.State == JournalStepState.Running).ToList().ForEach(s => s.Reset());
            await CheckImageAsync(cancellationToken).ConfigureAwait(false);
            var kept = journal.Steps.Count(s => s.IsFinished);
            for (var i = 0; i < plan.Steps.Count; i++)
            {
                if (!journal.Steps[i].IsFinished && PlanScopes.MountCheckOf(plan.Steps, i) is >= 0 and var check)
                {
                    // Depuis, le dossier de montage a pu être occupé.
                    journal.Steps[check].Reset();
                }
            }

            return new BuildResume(journal)
            {
                Stopped = stopped >= 0 ? (stopped + 1, old.Steps[stopped].Title) : null,
                Changes = _changes,
                Recovery = _recovery,
                Closed = _closed,
                RedoneSteps = Math.Max(0, finished - kept),
                Reason = kept < finished ? _reason : null,
                KeepsModifiedSource = kept == 0 && finished > 0 && journal.ModifiesSource && !_isSourceReplaced,
            };
        }

        /// <summary>L'étape à refaire ; une portée sans objet dont l'arrêt a empêché d'écarter toutes les étapes est à examiner de nouveau.</summary>
        private int FindCut()
        {
            if (old.CutStep is >= 0 and var cut)
            {
                return cut;
            }

            return old.NextStep is > 0 and var next && next < plan.Steps.Count
                && PlanScopes.OpenScopesBefore(plan.Steps, next).Select(s => plan.Steps.IndexOf(s)).Where(i => old.Steps[i].State == JournalStepState.NotRun && _open.TrueForAll(o => o.StepId != old.Steps[i].Id)).ToList() is [var opening, ..]
                ? opening : -1;
        }

        /// <summary>État d'une étape de l'ancien journal : celle qui est à refaire compte comme commencée, celles qui la suivent comme à faire.</summary>
        private JournalStepState StateOf(int index) => _cut < 0 || index < _cut ? old.Steps[index].State : index == _cut ? JournalStepState.Running : JournalStepState.Pending;

        private bool WasFinished(int index) => StateOf(index) is not (JournalStepState.Pending or JournalStepState.Running);

        /// <summary>L'étape a été coupée ; après un échec, au contraire, rien ne permet de la croire finie.</summary>
        private bool WasRunning(int index) => old.Steps[index].State == JournalStepState.Running;

        /// <summary>
        /// Reprend l'état des étapes de même rang et de même définition, jusqu'à la première différence, dont l'index est rendu ; null si
        /// rien de fait n'a changé.
        /// </summary>
        private int? CompareSteps(int stopped)
        {
            var known = BuildJournal.Named(old.Steps).ToDictionary(p => p.Key, p => p.Step, StringComparer.Ordinal);
            var now = BuildJournal.Named(journal.Steps).ToList();
            foreach (var (key, step) in now)
            {
                if (!known.Remove(key, out var before))
                {
                    _changes.Add(new ResumeChange(ResumeChangeKind.Added, Label(step)));
                }
                else if (before.Fingerprint != step.Fingerprint)
                {
                    _changes.Add(new ResumeChange(ResumeChangeKind.Changed, Label(step)));
                }
            }

            _changes.AddRange(known.Values.Select(s => new ResumeChange(ResumeChangeKind.Removed, Label(s))));
            var last = Enumerable.Range(0, old.Steps.Count).LastOrDefault(i => i == stopped || WasFinished(i), -1);
            for (var i = 0; i <= last; i++)
            {
                var before = old.Steps[i];
                if (i >= journal.Steps.Count || StepFingerprint.Name(before.Id) != StepFingerprint.Name(journal.Steps[i].Id) || before.Fingerprint != journal.Steps[i].Fingerprint)
                {
                    CopyFinished(i);
                    return i;
                }

                // Dans une source modifiée sur place, la construction a pu changer un fichier qu'elle avait lu : la source entière est comparée.
                if (WasFinished(i) && before.Inputs.Where(f => files.GetStamp(f.Path) != f.Stamp && !(journal.ModifiesSource && WinPath.IsUnder(f.Path, journal.Sources[0].Path))).ToList() is { Count: > 0 } moved)
                {
                    _changes.AddRange(moved.Select(f => new ResumeChange(ResumeChangeKind.File, f.Path)));
                    CopyFinished(i);
                    return i;
                }

                Copy(i);
            }

            return null;

            // Les étapes qui suivent la différence restent « finies » jusqu'à la décision : c'est elles qu'il faut défaire.
            void CopyFinished(int from)
            {
                for (var i = from; i < Math.Min(old.Steps.Count, journal.Steps.Count); i++)
                {
                    Copy(i);
                }
            }

            void Copy(int i)
            {
                var (source, target) = (old.Steps[i], journal.Steps[i]);
                if (StateOf(i) == JournalStepState.Pending)
                {
                    return;
                }

                (target.State, target.Started, target.Seconds, target.Error) = (StateOf(i), source.Started, source.Seconds, source.Error);
                (target.Warnings, target.Report, target.Inputs) = ([.. source.Warnings], [.. source.Report], [.. source.Inputs]);
            }
        }

        private static string Label(JournalStep step) => step.Target is null || step.Title.Contains(step.Target, StringComparison.Ordinal) ? step.Title : $"{step.Title} ({step.Target})";

        private async Task<string?> SourceProblemAsync(CancellationToken cancellationToken)
        {
            if (SourceUse.IsReplaced(old, plan, files) && !await IsDamagedAsync(cancellationToken).ConfigureAwait(false))
            {
                _isSourceReplaced = true;
                _changes.Add(new ResumeChange(ResumeChangeKind.File, old.Sources[0].Path));
                return "La source a changé.";
            }

            return old.Folders.FirstOrDefault(f => !files.DirectoryExists(f)) is { } folder ? $"Dossier disparu : {folder}." : null;
        }

        /// <summary>Une image de la source modifiée sur place est illisible : abîmée par la coupure, et non remplacée (<see cref="CheckImageAsync"/>).</summary>
        private async Task<bool> IsDamagedAsync(CancellationToken cancellationToken)
        {
            if (!journal.ModifiesSource || old.State != BuildState.Running)
            {
                return false;
            }

            foreach (var image in plan.Steps.Select(s => s.OpensScope?.ImageFile).OfType<string>().Distinct().Where(i => WinPath.IsUnder(i, old.Sources[0].Path) && files.FileExists(i)))
            {
                if (!await IsReadableAsync(image, cancellationToken).ConfigureAwait(false))
                {
                    return true;
                }
            }

            return false;
        }

        private async Task<bool> IsReadableAsync(string image, CancellationToken cancellationToken)
        {
            try
            {
                return (await dism.GetImageInfoAsync(image, cancellationToken).ConfigureAwait(false)).Count > 0;
            }
            catch (Exception ex) when (ex is DismException or InvalidOperationException or IOException)
            {
                // Fichier abîmé.
                return false;
            }
        }

        private void Restart(string reason)
        {
            _reason = reason;
            Close(0);
            journal.Steps.ForEach(s => s.Reset());
        }

        /// <summary>Une étape finie, ou coupée, n'est plus la même : retour au dernier état que le plan sait refaire à l'identique.</summary>
        private void Rewind(int index)
        {
            const string reason = "Des étapes déjà faites ont changé.";
            var openings = PlanScopes.OpenScopesBefore(plan.Steps, index);
            var still = openings.Count(s => _open.Any(o => o.StepId == s.Id && o.Id == s.OpensScope!.ScopeId));
            if (still > 0)
            {
                var opening = plan.Steps.IndexOf(openings[still - 1]);
                if (!IsCommittedAfter(opening, index))
                {
                    _reason = reason;
                    Close(still - 1);
                    Undo(journal, plan, opening);
                    return;
                }
            }
            else if (plan.System == PresetSystem.Linux)
            {
                // Une session part toujours de la source ; ce qui est hors d'elle ne dépend que du plan.
                _reason = reason;
                Undo(journal, plan, openings.Count > 0 ? plan.Steps.IndexOf(openings[0]) : index);
                return;
            }
            else if (openings.Count == 0 && plan.Steps.Skip(index).Where((_, i) => journal.Steps[index + i].State != JournalStepState.Pending).All(CanRedo))
            {
                _reason = reason;
                Close(0);
                for (var i = index; i < journal.Steps.Count; i++)
                {
                    journal.Steps[i].Reset();
                }

                return;
            }

            Restart(reason);
        }

        private bool IsCommittedAfter(int opening, int index) =>
            Enumerable.Range(opening, plan.Steps.Count - opening).Any(i => i >= index && plan.Steps[i].Commits?.ScopeId == plan.Steps[opening].OpensScope!.ScopeId && journal.Steps[i].IsFinished);

        /// <summary>Rien de fait n'a changé : garde ce qui est encore debout.</summary>
        private void Continue(int stopped, int? changed)
        {
            if (_open.Count == 0)
            {
                if (stopped >= 0 && changed is null && plan.Steps[stopped].Proof is { } proof && !files.FileExists(proof.Gone) && files.FileExists(proof.Present))
                {
                    journal.Steps[stopped].State = JournalStepState.Succeeded;
                }

                return;
            }

            var openings = _open.Select(s => PlanScopes.IndexOf(plan.Steps, s.StepId)).ToList();
            var step = stopped >= 0 && stopped < plan.Steps.Count ? plan.Steps[stopped] : null;
            if (plan.System == PresetSystem.Linux && step?.ClosesScope is not null && changed is null && WasRunning(stopped))
            {
                // La session s'est fermée avec le programme qui la tenait.
                journal.Steps[stopped].State = JournalStepState.Succeeded;
                return;
            }

            var lost = _open.FindIndex(s => !IsMounted(s));
            var inner = _open.Count - 1;
            if (lost < 0)
            {
                lost = _open.Count;
            }

            if (lost == inner && step?.ClosesScope is { } closed && closed.ScopeId == _open[inner].Id && step.Actions.Count == 1 && changed is null && WasRunning(stopped) && IsReleased(_open[inner]))
            {
                // DISM retire le montage en dernier : l'image est enregistrée, seule l'inscription au journal manque.
                journal.Steps[stopped].State = JournalStepState.Succeeded;
                Remount(inner);
                return;
            }

            _wasSaving = lost == inner && step?.Commits?.ScopeId == _open[inner].Id;
            if (step is not null && (changed is not null || !CanRepeat(step)))
            {
                _reason = $"L'étape coupée ne peut pas être refaite sur place : {step.Title}.";
                lost = Math.Min(lost, step.ClosesScope is not null && step.Actions.Count > 1 ? Math.Max(0, inner - 1) : inner);
            }

            if (lost > inner)
            {
                Remount(_open.Count);
                return;
            }

            _reason ??= plan.System == PresetSystem.Linux ? null : "L'image montée est perdue.";
            if (openings.Any(i => i < 0))
            {
                Restart("Des étapes déjà faites ont changé.");
                return;
            }

            Remount(lost);
            Close(lost);
            Undo(journal, plan, openings[lost]);
        }

        private MountedImageInfo? Mounted(JournalScope scope) => scope.FindIn(_mounted);

        /// <summary>L'image est là, ou se remonte telle qu'elle était : c'est ce que dit DISM après un redémarrage.</summary>
        private bool IsMounted(JournalScope scope) => Mounted(scope) is { } image && (image.IsOk || image.NeedsRemount);

        private bool IsReleased(JournalScope scope) =>
            scope.MountDirectory is { } mount && Mounted(scope) is null && (!files.DirectoryExists(mount) || !files.EnumerateFiles(mount, "*", recurse: false).Any());

        /// <summary>Rend accessibles les images gardées qui attendent d'être remontées.</summary>
        private void Remount(int count)
        {
            foreach (var scope in _open.Take(count).Where(s => Mounted(s) is { NeedsRemount: true }))
            {
                _recovery.Add(DismCommand.Create(tools, plan.Layout, DismArgs.RemountImage(scope.MountDirectory!), $"Remontage de {scope.MountDirectory}"));
            }
        }

        /// <summary>Annule les portées ouvertes, de la plus interne à celle d'index <paramref name="downTo"/>.</summary>
        private void Close(int downTo) => Close(_open.GetRange(downTo, _open.Count - downTo));

        private void Close(List<JournalScope> scopes)
        {
            foreach (var scope in scopes.AsEnumerable().Reverse())
            {
                if (scope.MountDirectory is { } mount && !scope.IsTaken(_mounted))
                {
                    _closed.Insert(0, scope);
                    _recovery.AddRange(Discard(tools, plan.Layout, mount, Mounted(scope) is { NeedsRemount: true }));
                    _recovery.Add(DismCommand.Create(tools, plan.Layout, DismArgs.CleanupMountpoints(), "Nettoyage des points de montage DISM") with { AllowFailure = true });
                    if (WinPath.IsUnder(mount, plan.Layout.MountDirectory))
                    {
                        _recovery.AddRange([Empty(mount), new CreateDirectoryAction(mount) { Description = "Dossier de montage" }]);
                    }
                }
            }
        }

        /// <summary>Une image à remonter depuis son fichier doit être lisible : la coupure a pu survenir pendant son enregistrement.</summary>
        private async Task CheckImageAsync(CancellationToken cancellationToken)
        {
            if (old.State != BuildState.Running || plan.System != PresetSystem.Windows || journal.NextStep is not (>= 0 and var next))
            {
                return;
            }

            // Première image que la reprise montera sans l'avoir refaite.
            var opening = plan.Steps.Skip(next).TakeWhile(s => s.OpensScope is not null || s.Phase is PlanPhase.Mount).FirstOrDefault(s => s.OpensScope is { ImageFile: not null } && s.Actions.Count == 1);
            if (opening?.OpensScope is not { ImageFile: { } image } scope || !journal.Steps.Take(next).Any(s => s.IsFinished))
            {
                return;
            }

            if (!_wasSaving && files.FileExists(image) && await IsReadableAsync(image, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            for (var i = plan.Steps.Count - 1; i > plan.Steps.IndexOf(opening); i--)
            {
                if (plan.Steps[i].Commits is { CopyFile: { } copy } commit && commit.ScopeId == scope.ScopeId && journal.Steps[i].IsFinished && files.FileExists(copy))
                {
                    _recovery.Add(new CopyAction(copy, image) { Recurse = false, Description = "Image du point de reprise" });
                    _reason ??= $"Image abîmée : {image}.";
                    journal.Steps.Skip(i + 1).ToList().ForEach(s => s.Reset());
                    return;
                }
            }

            Restart(_wasSaving ? "L'image a été perdue pendant son enregistrement." : $"Image abîmée : {image}.");
        }

        /// <summary>L'étape, coupée n'importe où, donne le même résultat si on la recommence dans l'image déjà modifiée.</summary>
        private static bool CanRepeat(PlanStep step) => step.OpensScope is null && step.Actions.Concat(step.Finally).All(a => a switch
        {
            WriteTextFileAction or CreateDirectoryAction or DeletePathAction or MessageAction or ApplyRegistryAction or UnhidePackagesAction => true,
            CopyAction copy => copy.Overwrite,
            RunProcessAction process => IsProgram(process, "reg") || IsSaveOrRelease(process, step),
            HostedAction hosted => hosted.CanRepeat,
            _ => false,
        });

        /// <summary>Enregistrement, ou démontage de l'image enregistrée : tant qu'elle est montée, il suffit de recommencer.</summary>
        private static bool IsSaveOrRelease(RunProcessAction process, PlanStep step) =>
            process.Arguments.Contains("/Commit-Image", StringComparison.OrdinalIgnoreCase)
            || (step.ClosesScope is not null && step.Actions.Count == 1 && process.Arguments.Contains("/Unmount-Image", StringComparison.OrdinalIgnoreCase));

        private static bool IsProgram(RunProcessAction process, string name) => WinPath.GetFileNameWithoutExtension(process.FileName).Equals(name, StringComparison.OrdinalIgnoreCase);

        /// <summary>Hors d'une image, l'étape remplace entièrement ce qu'elle a écrit.</summary>
        private static bool CanRedo(PlanStep step) =>
            step.Phase is PlanPhase.Iso or PlanPhase.Artifacts or PlanPhase.Publish || step.Actions.All(a => a is WriteTextFileAction or CreateDirectoryAction or MessageAction);
    }
}
