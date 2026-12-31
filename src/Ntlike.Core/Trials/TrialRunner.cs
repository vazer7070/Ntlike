using Ntlike.Core.Catalog;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Trials;

/// <summary>Avancement d'un essai.</summary>
/// <param name="Scenario">Scénario en cours.</param>
/// <param name="Number">Son rang, à partir de 1.</param>
/// <param name="Count">Nombre de scénarios.</param>
/// <param name="Text">Ce qui se passe.</param>
/// <param name="Seconds">Temps écoulé depuis le démarrage de la machine.</param>
public sealed record TrialProgress(TrialScenario Scenario, int Number, int Count, string Text, int Seconds)
{
    /// <summary>Écran de la machine, en JPEG ou en PNG ; null s'il n'a pas changé.</summary>
    public byte[]? Screen { get; init; }

    /// <summary>Nouveau moment de l'essai ; sinon, l'écran seul a changé.</summary>
    public bool IsMoment { get; init; } = true;
}

/// <summary>
/// Fait un essai : machines d'un essai coupé effacées, puis pour chaque scénario une machine créée, installée sans personne, contrôlée et effacée.
/// Une machine qui échoue n'empêche pas les scénarios suivants ; le rapport existe toujours.
/// </summary>
public sealed class TrialRunner(ITrialHost host, ITrialDiskReader disks, IFileSystem files, TrialStore store)
{
    /// <summary>Fin constatée deux fois de suite : un redémarrage peut encore venir entre deux lectures.</summary>
    private const int Confirmations = 2;

    /// <summary>Démarrages refaits quand la machine s'éteint d'elle-même.</summary>
    private const int MaximumStarts = 6;

    /// <summary>Captures gardées par machine.</summary>
    private const int MaximumScreens = 40;

    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(15), ScreenEvery = TimeSpan.FromSeconds(45), ScreenKeptEvery = TimeSpan.FromSeconds(150),
        Frozen = TimeSpan.FromMinutes(30), Quiet = TimeSpan.FromMinutes(10), Unanswered = TimeSpan.FromMinutes(5);

    /// <summary>Remplaçables dans les tests.</summary>
    internal TimeProvider Time { get; init; } = TimeProvider.System;

    internal Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    /// <summary>Efface les machines et les dossiers d'essais coupés ; une machine gardée, ou dont l'essai tourne, reste.</summary>
    /// <returns>Ce qui a été effacé.</returns>
    public async Task<IReadOnlyList<TrialLeftover>> CleanAsync(WorkspaceLayout layout, Action<string>? report = null, CancellationToken cancellationToken = default)
    {
        var removed = new List<TrialLeftover>();
        foreach (var leftover in (await host.FindAsync(layout, cancellationToken).ConfigureAwait(false)).Where(l => l is { Kept: false, Busy: false }))
        {
            try
            {
                await RemoveAsync(leftover, layout, cancellationToken).ConfigureAwait(false);
                removed.Add(leftover);
                report?.Invoke($"Reste d'un essai coupé effacé : {leftover.Name}");
            }
            catch (Exception ex) when (ex is TrialHostException or IOException or UnauthorizedAccessException)
            {
                report?.Invoke($"Non effacé : {leftover.Name}. {ex.Message}");
            }
        }

        return removed;
    }

    /// <summary>Efface une machine, et les captures d'un essai qui n'a pas eu de rapport.</summary>
    /// <exception cref="TrialHostException">La machine n'a pas pu être effacée.</exception>
    public async Task RemoveAsync(TrialLeftover machine, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        await host.RemoveAsync(machine, layout, cancellationToken).ConfigureAwait(false);
        if (TrialMachine.TrialOf(machine.Name) is { } id)
        {
            store.Forget(id, layout);
        }
    }

    /// <summary>Fait l'essai et écrit son rapport.</summary>
    /// <exception cref="TrialHostException">Le programme de machine virtuelle n'est pas prêt : rien n'a commencé.</exception>
    public Task<TrialReport> RunAsync(TrialPlan plan, ISecretResolver secrets, IPlanInputs? inputs = null, Action<TrialProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(secrets);
        return RunAsync(plan, () => plan.Resolve(secrets), inputs, progress, cancellationToken);
    }

    /// <summary>Fait l'essai avec des secrets déjà lus (<see cref="TrialPlan.Resolve"/>).</summary>
    /// <exception cref="TrialHostException">Le programme de machine virtuelle n'est pas prêt : rien n'a commencé.</exception>
    public Task<TrialReport> RunAsync(TrialPlan plan, TrialSecrets secrets, IPlanInputs? inputs = null, Action<TrialProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(secrets);
        return RunAsync(plan, () => secrets, inputs, progress, cancellationToken);
    }

    private async Task<TrialReport> RunAsync(TrialPlan plan, Func<TrialSecrets> secrets, IPlanInputs? inputs, Action<TrialProgress>? progress, CancellationToken cancellationToken)
    {
        if (plan.HasErrors)
        {
            throw new ArgumentException("L'essai a des erreurs.", nameof(plan));
        }

        var layout = plan.Request.Layout;
        var status = await host.ReadStatusAsync(layout, cancellationToken).ConfigureAwait(false);
        if (status.Problem is { } problem)
        {
            throw new TrialHostException(problem, status.Detail);
        }

        if (plan.Hardware.Switch.Length > 0 && !status.Switches.Any(s => s.Name.Equals(plan.Hardware.Switch, StringComparison.OrdinalIgnoreCase)))
        {
            throw new TrialHostException($"Commutateur absent d'Hyper-V : {ShortText.Cut(plan.Hardware.Switch, 60)}", status.Switches.Count == 0 ? null : "Commutateurs : " + string.Join(", ", status.Switches.Select(s => s.Name)));
        }

        var first = plan.Scenarios[0].Scenario;
        await CleanAsync(layout, text => progress?.Invoke(new TrialProgress(first, 1, plan.Scenarios.Count, text, 0)), cancellationToken).ConfigureAwait(false);
        var known = secrets();
        var started = Time.GetTimestamp();
        var report = new TrialReport
        {
            Id = plan.Id,
            Started = Time.GetLocalNow(),
            Engine = plan.Request.Engine,
            Image = plan.Image,
            Hardware = plan.Hardware,
            Additions = plan.Additions,
        };
        var folder = store.FolderOf(report, layout);
        var results = new List<TrialResult>();
        string? stopped = null;
        for (var i = 0; i < plan.Scenarios.Count && stopped is null; i++)
        {
            var run = new Run(this, plan, plan.Scenarios[i], i + 1, known, inputs, folder, progress);
            results.Add(await run.RunAsync(cancellationToken).ConfigureAwait(false));
            stopped = cancellationToken.IsCancellationRequested ? "Essai arrêté avant la fin" : null;
            report = report with { Results = [.. results], Seconds = (int)Time.GetElapsedTime(started).TotalSeconds, Stopped = stopped };
            store.Save(report, layout);
        }

        if (plan.Refused.Count > 0)
        {
            // Demandés, pas joués : le rapport le dit, pas seulement le plan.
            report = report with { Results = [.. results, .. plan.Refused.Select(r => new TrialResult { Scenario = r.Scenario, Checks = [new TrialCheck(TrialChecks.Setup, TrialText.Name(r.Scenario), TrialCheckState.Skipped) { Actual = r.Reason }] })] };
            store.Save(report, layout);
        }

        return report;
    }

    /// <summary>Fichiers posés dans la machine pour la contrôler.</summary>
    internal static TrialGuestJob CheckJob(Preset preset, IReadOnlyDictionary<string, string> searched, IPlanInputs? inputs, bool quick)
    {
        var guest = Template("Guest.ps1").Replace("@@LOGS@@", LogDirectory(preset).Replace("'", "''", StringComparison.Ordinal), StringComparison.Ordinal);
        if (quick)
        {
            return new TrialGuestJob { Main = "Guest.ps1", Arguments = "-Quick", Files = new Dictionary<string, string> { ["Guest.ps1"] = guest }, Timeout = TimeSpan.FromMinutes(5) };
        }

        // Le rapport d'un essai ne va pas dans le dossier partagé des vrais ordinateurs ; la comparaison est faite à part.
        var copy = PresetSerializer.Load(PresetSerializer.Save(preset)).Preset;
        (copy.PostSetup.Report.Folder, copy.PostSetup.Report.Compare) = (null, false);
        return new TrialGuestJob
        {
            Main = "Guest.ps1",
            Files = new Dictionary<string, string>
            {
                ["Guest.ps1"] = guest,
                ["Find-Secrets.ps1"] = Template("Find-Secrets.ps1"),
                ["Installed.ps1"] = InstalledScript.ForImage(preset, inputs).TrimStart('\uFEFF'),
                ["Report.ps1"] = ComputerReportScript.Generate(copy).TrimStart('\uFEFF'),
            },
            Secrets = searched,
            Timeout = TimeSpan.FromMinutes(45),
        };
    }

    internal static string LogDirectory(Preset preset) => PostSetupAnalyzer.NormalizeLogDirectory(preset.PostSetup.LogDirectory) ?? PostSetupPaths.DefaultLogDirectory;

    private static string Template(string name) => EmbeddedTemplates.ReadText("Trials/" + name).TrimStart('\uFEFF').ReplaceLineEndings("\r\n");

    private enum End
    {
        /// <summary>Installation finie, la machine répond.</summary>
        Over,

        /// <summary>La machine ne fait plus rien, sans que personne puisse y entrer.</summary>
        Idle,

        Failed,
    }

    /// <summary>Un scénario dans sa machine.</summary>
    private sealed class Run(TrialRunner runner, TrialPlan plan, TrialScenarioPlan item, int number, TrialSecrets secrets, IPlanInputs? inputs, string folder, Action<TrialProgress>? progress)
    {
        private readonly List<TrialMoment> _moments = [];
        private readonly List<TrialCheck> _checks = [];
        private readonly long _started = runner.Time.GetTimestamp();
        private readonly WorkspaceLayout _layout = plan.Request.Layout;
        private TrialMachine _machine = item.Machine;
        private string _system = string.Empty, _reading = string.Empty, _refusal = string.Empty;
        private string? _screenFile, _shown;
        private ComputerReport? _computer;
        private byte[]? _screen;
        private long _screenAt, _screenKeptAt, _changedAt;
        private int _screens;
        private bool _isBegun, _isCreated, _isCut, _isRefused;

        private ITrialHost Host => runner.Machines;

        /// <summary>L'image devait recevoir au moins un de ces comptes ; sinon, le seul essayé vient de la demande.</summary>
        private bool HasOwnAccounts => plan.Answer == TrialAnswer.Minimal || secrets.Accounts.Any(a => !a.User.Equals(plan.Request.User?.Trim(), StringComparison.OrdinalIgnoreCase));

        private TimeSpan Elapsed => runner.Time.GetElapsedTime(_started);

        public async Task<TrialResult> RunAsync(CancellationToken cancellationToken)
        {
            var begin = runner.Time.GetLocalNow();
            var kept = false;
            try
            {
                await StepsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Moment("Arrêté");
            }
            catch (Exception ex) when (ex is TrialHostException or IOException or UnauthorizedAccessException)
            {
                _checks.Add(new TrialCheck(TrialChecks.Setup, "Machine virtuelle", TrialCheckState.Failed) { Actual = ShortText.Cut(ex.Message, 200), Detail = (ex as TrialHostException)?.Detail ?? string.Empty });
                Moment(ShortText.Cut(ex.Message, 200));
            }
            finally
            {
                kept = await EndAsync(plan.Keep && !cancellationToken.IsCancellationRequested).ConfigureAwait(false);
            }

            return new TrialResult
            {
                Scenario = item.Scenario,
                Machine = _isCreated ? _machine.Name : string.Empty,
                Kept = kept,
                Started = begin,
                Seconds = (int)Elapsed.TotalSeconds,
                System = _system,
                Reading = _reading,
                Checks = TrialChecks.Ignore(_checks, plan.Request.Preset.Trial.IgnoredChecks),
                Moments = [.. _moments],
                Computer = _computer,
            };
        }

        private async Task StepsAsync(CancellationToken cancellationToken)
        {
            Say("Création de la machine");
            if (secrets.Answer is { } answer)
            {
                // Dans un dossier à part : tout ce dossier devient le disque des réponses.
                var place = WinPath.Combine(_machine.Folder, "reponses");
                _machine = _machine with { AnswerFile = WinPath.Combine(place, _machine.Media == TrialMediaKind.Iso ? "autounattend.xml" : "unattend.xml") };
                runner.Files.RestrictDirectory(_machine.Folder, contents: false);
                runner.Files.CreateDirectory(place);
                runner.Files.WriteAllText(_machine.AnswerFile, answer, TextFileEncoding.Utf8);
            }

            IReadOnlyList<string> notes;
            _isBegun = true;
            try
            {
                notes = await Host.CreateAsync(_machine, _layout, text => Say(text), cancellationToken).ConfigureAwait(false);
                _isCreated = true;
            }
            finally
            {
                DeleteAnswer();
            }

            foreach (var note in notes)
            {
                Moment(note);
            }

            var before = _machine.DataDisk is null ? null : await Host.FingerprintAsync(_machine, _layout, cancellationToken).ConfigureAwait(false);
            await StartAsync(fromMedia: true, cancellationToken).ConfigureAwait(false);
            var end = await WaitAsync(cancellationToken).ConfigureAwait(false);
            if (end == End.Over && item.Scenario == TrialScenario.Reinstall)
            {
                end = await ReinstallAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (item.Scenario is TrialScenario.Reinstall or TrialScenario.Maintenance && end != End.Over)
            {
                NotDone(end);
            }

            TrialMaintenance? maintenance = null;
            string? version = null;
            if (end == End.Over && item.Scenario == TrialScenario.Maintenance)
            {
                (maintenance, version, end) = await MaintainAsync(cancellationToken).ConfigureAwait(false);
            }

            switch (end)
            {
                case End.Over:
                    await ReadInsideAsync(cancellationToken).ConfigureAwait(false);
                    break;
                case End.Idle:
                    end = await ReadDiskAsync(cancellationToken).ConfigureAwait(false);
                    break;
            }

            if (item.Scenario == TrialScenario.PowerCut)
            {
                AddPowerCut(end);
            }

            if (maintenance is not null)
            {
                _checks.AddRange(TrialChecks.Maintenance(maintenance, version));
            }

            if (before is not null)
            {
                Moment("Contrôle du second disque");
                await Host.StopAsync(_machine, cut: false, _layout, cancellationToken).ConfigureAwait(false);
                _checks.Add(TrialChecks.DataDisk(before, await Host.FingerprintAsync(_machine, _layout, cancellationToken).ConfigureAwait(false)));
            }
        }

        /// <summary>Le scénario demandé n'a pas eu lieu : le rapport dit pourquoi.</summary>
        private void NotDone(End end) => _checks.Add(new TrialCheck(TrialChecks.Setup, TrialText.Name(item.Scenario), end == End.Failed ? TrialCheckState.Failed : TrialCheckState.Skipped)
        {
            Actual = "non faite : " + (end == End.Failed ? "l'installation ne s'est pas finie" : _refusal),
        });

        private void AddPowerCut(End end)
        {
            if (!_isCut && end != End.Over)
            {
                NotDone(end);
                return;
            }

            var isOver = end != End.Failed && !_checks.Exists(c => c is { Section: TrialChecks.Setup, Name: "Installation finie", State: TrialCheckState.Failed });
            _checks.Add(new TrialCheck(TrialChecks.Setup, "Coupure de courant", !_isCut ? TrialCheckState.Review : isOver ? TrialCheckState.Right : TrialCheckState.Failed)
            {
                Actual = !_isCut ? "non faite : l'installation était déjà finie" : isOver ? "installation finie malgré elle" : "l'installation ne s'en est pas remise",
            });
        }

        /// <summary>Suit la machine jusqu'à la fin de son installation.</summary>
        private async Task<End> WaitAsync(CancellationToken cancellationToken)
        {
            var (starts, confirmed, errors) = (0, 0, 0);
            var quietSince = -1L;
            string last = string.Empty;
            var progressAt = runner.Time.GetTimestamp();
            _changedAt = runner.Time.GetTimestamp();
            while (true)
            {
                await runner.Delay(Poll, cancellationToken).ConfigureAwait(false);
                if (Elapsed > plan.Timeout)
                {
                    await CaptureAsync(keep: true, cancellationToken).ConfigureAwait(false);
                    return Fail($"pas finie après {TrialText.Duration((int)plan.Timeout.TotalSeconds)}");
                }

                TrialMachineState state;
                try
                {
                    state = await Host.ReadAsync(_machine, secrets.Accounts, _layout, cancellationToken).ConfigureAwait(false);
                    errors = 0;
                }
                catch (TrialHostException) when (++errors < 8)
                {
                    continue;
                }

                if (!state.Exists)
                {
                    (_isBegun, _isCreated) = (false, false);
                    return Fail("la machine a été effacée");
                }

                if (!state.Running)
                {
                    // Certains installeurs éteignent la machine quand ils ont fini.
                    if (++starts > MaximumStarts)
                    {
                        return Fail("la machine s'éteint sans cesse");
                    }

                    Moment("Machine éteinte d'elle-même");
                    await StartAsync(fromMedia: false, cancellationToken).ConfigureAwait(false);
                    quietSince = -1;
                    continue;
                }

                if (state.System.Length > 0)
                {
                    _system = state.System;
                }

                await CaptureAsync(keep: false, cancellationToken).ConfigureAwait(false);
                if (state.Guest is { } guest)
                {
                    var step = Step(guest);
                    if (step != last)
                    {
                        (last, progressAt) = (step, runner.Time.GetTimestamp());
                        await CaptureAsync(keep: true, cancellationToken).ConfigureAwait(false);
                        Moment(step, _screenFile);
                    }

                    if (item.Scenario == TrialScenario.PowerCut && !_isCut && !guest.IsOver && (guest.PostSetupRunning || !guest.PostSetup))
                    {
                        await CutAsync(guest, cancellationToken).ConfigureAwait(false);
                        (last, confirmed) = (string.Empty, 0);
                        continue;
                    }

                    confirmed = guest.IsOver ? confirmed + 1 : 0;
                    if (confirmed >= Confirmations)
                    {
                        return End.Over;
                    }

                    // La machine répond, mais son installation n'avance plus : elle est contrôlée telle quelle.
                    if (runner.Time.GetElapsedTime(Math.Max(progressAt, _changedAt)) > Frozen)
                    {
                        _checks.Add(new TrialCheck(TrialChecks.Setup, "Installation finie", TrialCheckState.Failed) { Actual = $"n'avance plus : {step.ToLowerInvariant()}" });
                        return End.Over;
                    }

                    continue;
                }

                confirmed = 0;
                if (state is { Heartbeat: true, Cpu: <= 5 } && state.Uptime >= Unanswered.TotalSeconds)
                {
                    // Une machine qui ne répond pas peut encore le faire ; pas celle dont l'image n'a plus de quoi répondre.
                    quietSince = quietSince < 0 ? runner.Time.GetTimestamp() : quietSince;
                    if (runner.Time.GetElapsedTime(quietSince) >= (state.Answer is TrialGuestAnswer.NoAccount or TrialGuestAnswer.Refused || plan.OpensNoSession ? Quiet : Frozen))
                    {
                        await CaptureAsync(keep: true, cancellationToken).ConfigureAwait(false);
                        // Un Windows où Hyper-V n'ouvre pas de session n'a pas pu refuser un compte, quoi que dise l'erreur.
                        _isRefused = state.Answer == TrialGuestAnswer.Refused && !plan.OpensNoSession;
                        Moment(_isRefused ? "Comptes refusés, la machine ne fait plus rien" : "La machine ne fait plus rien", _screenFile);
                        _refusal = state.Answer == TrialGuestAnswer.Unreachable || plan.OpensNoSession ? "la machine n'ouvre pas de session à Hyper-V" : !_isRefused ? "aucun compte pour entrer dans la machine" : HasOwnAccounts ? "la machine a refusé les comptes du preset" : "la machine a refusé le compte donné";
                        return End.Idle;
                    }
                }
                else
                {
                    quietSince = -1;
                }

                if (!state.Heartbeat && state.Cpu <= 5 && _screen is not null && runner.Time.GetElapsedTime(_changedAt) > Frozen)
                {
                    await CaptureAsync(keep: true, cancellationToken).ConfigureAwait(false);
                    return Fail("écran inchangé depuis 30 min, la machine attend quelqu'un");
                }
            }
        }

        private static string Step(TrialGuestState guest) => guest switch
        {
            { Setup: true } => "Windows se prépare",
            { RestartPending: true } => "Redémarrage attendu",
            { PostSetup: true, PostSetupDone: false } => "Post-installation",
            { FirstLogon: true, FirstLogonDone: false, User.Length: > 0 } => "Première session",
            { FirstLogon: true, FirstLogonDone: false, AutoLogon: true } => "Ouverture de session attendue",
            _ => "Installation finie",
        };

        private async Task CutAsync(TrialGuestState guest, CancellationToken cancellationToken)
        {
            // Au milieu du travail, pas à son premier instant.
            await runner.Delay(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            await Host.StopAsync(_machine, cut: true, _layout, cancellationToken).ConfigureAwait(false);
            _isCut = true;
            Moment(guest.PostSetupRunning ? "Courant coupé pendant la post-installation" : "Courant coupé pendant le premier démarrage");
            await StartAsync(fromMedia: false, cancellationToken).ConfigureAwait(false);
        }

        private async Task<End> ReinstallAsync(CancellationToken cancellationToken)
        {
            var first = TrialFacts.Parse(await RunJobAsync(quick: true, cancellationToken).ConfigureAwait(false));
            Moment("Seconde installation");
            await Host.StopAsync(_machine, cut: true, _layout, cancellationToken).ConfigureAwait(false);
            await StartAsync(fromMedia: true, cancellationToken).ConfigureAwait(false);
            var end = await WaitAsync(cancellationToken).ConfigureAwait(false);
            if (end != End.Over)
            {
                _checks.Add(new TrialCheck(TrialChecks.Setup, "Réinstallation", end == End.Failed ? TrialCheckState.Failed : TrialCheckState.Skipped) { Actual = end == End.Failed ? "la seconde installation ne s'est pas finie" : "fin non vue : " + _refusal });
                return end;
            }

            var second = TrialFacts.Parse(await RunJobAsync(quick: true, cancellationToken).ConfigureAwait(false));
            _checks.Add(string.Equals(first.Installed, second.Installed, StringComparison.Ordinal)
                ? new TrialCheck(TrialChecks.Setup, "Réinstallation", TrialCheckState.Failed) { Actual = "l'ancien Windows a redémarré" }
                : new TrialCheck(TrialChecks.Setup, "Réinstallation", TrialCheckState.Right));
            return end;
        }

        private async Task<(TrialMaintenance? Result, string? Version, End End)> MaintainAsync(CancellationToken cancellationToken)
        {
            var options = plan.Request.Preset.Trial;
            var update = plan.Request.FileOf(options.Update) ?? string.Empty;
            var capability = options.Capability?.Trim() ?? string.Empty;
            Moment("Maintenance");
            var arguments = new List<string>();
            if (update.Length > 0)
            {
                arguments.Add("-Update " + CommandLine.QuoteAlways(WinPath.GetFileName(update)));
            }

            if (capability.Length > 0)
            {
                arguments.Add("-Capability " + CommandLine.QuoteAlways(capability));
            }

            var result = TrialMaintenance.Parse(await Host.RunAsync(
                _machine,
                secrets.Accounts,
                new TrialGuestJob
                {
                    Main = "Maintenance.ps1",
                    Arguments = string.Join(' ', arguments),
                    Files = new Dictionary<string, string> { ["Maintenance.ps1"] = Template("Maintenance.ps1") },
                    Copies = update.Length > 0 ? [update] : [],
                    Timeout = TimeSpan.FromHours(2),
                },
                _layout,
                cancellationToken).ConfigureAwait(false));
            Moment("Redémarrage après la maintenance");
            await Host.StopAsync(_machine, cut: false, _layout, cancellationToken).ConfigureAwait(false);
            await StartAsync(fromMedia: false, cancellationToken).ConfigureAwait(false);
            var end = await WaitAsync(cancellationToken).ConfigureAwait(false);
            var version = end == End.Over ? TrialFacts.Parse(await RunJobAsync(quick: true, cancellationToken).ConfigureAwait(false)).Version : null;
            return (result, version is { Length: > 0 } && version.StartsWith("10.0.", StringComparison.Ordinal) ? version[5..] : version, end);
        }

        private async Task ReadInsideAsync(CancellationToken cancellationToken)
        {
            Moment("Contrôle dans la machine");
            var facts = TrialFacts.Parse(await RunJobAsync(quick: false, cancellationToken).ConfigureAwait(false));
            _system = $"{facts.System} {facts.Version}".Trim();
            _reading = "dans la machine";
            _computer = ComputerReport.Parse(facts.Report);
            _checks.AddRange(TrialChecks.Windows(plan, item.Scenario, facts, inputs, TrialChecks.SourceOf(plan, runner.Files)));
        }

        /// <summary>Personne ne peut entrer dans la machine : elle est éteinte, et son disque est lu. Rend ce que l'installation est devenue.</summary>
        private async Task<End> ReadDiskAsync(CancellationToken cancellationToken)
        {
            for (var start = 1; ; start++)
            {
                Moment("Contrôle sur le disque, machine éteinte");
                await Host.StopAsync(_machine, cut: false, _layout, cancellationToken).ConfigureAwait(false);
                var reading = await runner.Disks.ReadAsync(plan, _machine.SystemDisk, _refusal, inputs, secrets.Searched, cancellationToken).ConfigureAwait(false);
                _reading = "sur le disque, machine éteinte";
                if (reading.IsUnfinished && start < 3)
                {
                    Moment("Premier démarrage pas fini");
                    await StartAsync(fromMedia: false, cancellationToken).ConfigureAwait(false);
                    var end = await WaitAsync(cancellationToken).ConfigureAwait(false);
                    if (end == End.Over)
                    {
                        await ReadInsideAsync(cancellationToken).ConfigureAwait(false);
                        return End.Over;
                    }

                    if (end == End.Idle)
                    {
                        continue;
                    }
                }

                _system = reading.System.Length > 0 ? reading.System : _system;
                if (plan.Image.System == PresetSystem.Linux)
                {
                    // Une machine qui ne fait plus rien peut n'avoir jamais dépassé son micrologiciel.
                    var started = Host.HasLogin(_machine) ? true : reading.HasStarted;
                    _checks.Add(new TrialCheck(TrialChecks.Setup, "Démarrage", started switch { true => TrialCheckState.Right, false => TrialCheckState.Failed, _ => TrialCheckState.Review })
                    {
                        Actual = started switch { true => string.Empty, false => "le système n'a rien écrit sur le disque : il n'a pas démarré", _ => "ne se vérifie pas sur ce disque" },
                    });
                }
                else if (!reading.IsUnfinished)
                {
                    // Ce que seule la machine en marche peut dire n'a pas été vu.
                    _checks.Add(_isRefused
                        ? new TrialCheck(TrialChecks.Accounts, "Ouverture de session", HasOwnAccounts ? TrialCheckState.Failed : TrialCheckState.Review) { Actual = _refusal }
                        : new TrialCheck(TrialChecks.Setup, "Contrôle dans la machine", TrialCheckState.Review) { Actual = _refusal });
                }

                // L'attente a déjà dit pourquoi l'installation n'est pas finie.
                _checks.AddRange(reading.Checks.Where(c => c.State != TrialCheckState.Failed || !_checks.Exists(known => known.Key == c.Key)));
                return reading.IsUnfinished ? End.Failed : End.Idle;
            }
        }

        private Task<string> RunJobAsync(bool quick, CancellationToken cancellationToken) =>
            Host.RunAsync(_machine, secrets.Accounts, CheckJob(plan.Request.Preset, secrets.Searched, inputs, quick), _layout, cancellationToken);

        private async Task StartAsync(bool fromMedia, CancellationToken cancellationToken)
        {
            var note = await Host.StartAsync(_machine, fromMedia, _layout, cancellationToken).ConfigureAwait(false);
            _changedAt = runner.Time.GetTimestamp();
            Moment("Machine démarrée" + (note is null ? string.Empty : $" ({note})"));
        }

        private End Fail(string reason)
        {
            _checks.Add(new TrialCheck(TrialChecks.Setup, "Installation finie", TrialCheckState.Failed) { Actual = reason });
            Moment("Installation arrêtée : " + reason, _screenFile);
            return End.Failed;
        }

        /// <summary>Lit l'écran de temps en temps ; il n'est gardé que s'il a changé.</summary>
        private async Task CaptureAsync(bool keep, CancellationToken cancellationToken)
        {
            if (!keep && _screenAt != 0 && runner.Time.GetElapsedTime(_screenAt) < ScreenEvery)
            {
                return;
            }

            _screenAt = runner.Time.GetTimestamp();
            _screenFile = keep ? _screenFile : null;
            if (await Host.CaptureAsync(_machine, _layout, cancellationToken).ConfigureAwait(false) is not { Length: > 0 } screen)
            {
                return;
            }

            var isNew = _screen is null || !screen.AsSpan().SequenceEqual(_screen);
            if (isNew)
            {
                (_screen, _changedAt, _shown) = (screen, _screenAt, null);
                progress?.Invoke(new TrialProgress(item.Scenario, number, plan.Scenarios.Count, string.Empty, (int)Elapsed.TotalSeconds) { Screen = screen, IsMoment = false });
            }

            if (keep && _shown is not null)
            {
                _screenFile = _shown;
            }
            else if ((_screens < MaximumScreens && isNew && (_screenKeptAt == 0 || runner.Time.GetElapsedTime(_screenKeptAt) >= ScreenKeptEvery)) || (keep && _screens < MaximumScreens * 2))
            {
                // Le dernier écran d'une machine arrêtée est toujours gardé, même vu depuis longtemps.
                _screenKeptAt = _screenAt;
                _screenFile = _shown = runner.Store.SaveScreen(folder, number, ++_screens, screen);
                if (!keep)
                {
                    _moments.Add(new TrialMoment((int)Elapsed.TotalSeconds, string.Empty) { Screen = _screenFile });
                }
            }
        }

        private void Say(string text) => progress?.Invoke(new TrialProgress(item.Scenario, number, plan.Scenarios.Count, text, (int)Elapsed.TotalSeconds));

        private void Moment(string text, string? screen = null)
        {
            _moments.Add(new TrialMoment((int)Elapsed.TotalSeconds, text) { Screen = screen });
            Say(text);
        }

        private void DeleteAnswer()
        {
            if (_machine.AnswerFile is { } file && runner.Files.FileExists(file))
            {
                runner.Files.Delete(file, recurse: false);
            }
        }

        /// <summary>Garde ou efface la machine, même après une annulation. Rend vrai si elle est gardée.</summary>
        private async Task<bool> EndAsync(bool keep)
        {
            // Une création ratée laisse des disques et parfois une machine, jamais quelque chose à garder.
            keep &= _isCreated;
            if (!_isBegun)
            {
                TrialFolders.Forget(runner.Files, _machine.Folder);
                return false;
            }

            try
            {
                if (keep)
                {
                    await Host.KeepAsync(_machine, _layout, CancellationToken.None).ConfigureAwait(false);
                    return true;
                }

                await Host.RemoveAsync(_machine, _layout, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TrialHostException or IOException or UnauthorizedAccessException)
            {
                // Le prochain essai la retrouvera à sa marque.
                _checks.Add(new TrialCheck(TrialChecks.Setup, keep ? "Machine gardée" : "Machine effacée", TrialCheckState.Review) { Actual = ShortText.Cut(ex.Message, 200), Detail = (ex as TrialHostException)?.Detail ?? string.Empty });
            }

            return false;
        }
    }

    private ITrialHost Machines => host;

    private ITrialDiskReader Disks => disks;

    private IFileSystem Files => files;

    private TrialStore Store => store;
}
