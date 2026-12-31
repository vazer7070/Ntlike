using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;

namespace Ntlike.App.Tests.ViewModels.Finish;

public class PlanRunServiceTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Run_FollowsEveryStep_AndKeepsTheResult()
    {
        using var host = new FinishHost();
        var service = host.Get<PlanRunService>();
        host.Runner.Answer("/Mount-Image", 0, "[====      40.0%      ]", "The operation completed successfully.");
        var plan = SamplePlans.Edition(host.Workspace, SamplePlans.Step("apps", "Suppression des applications", new MessageAction("Rien à supprimer") { Level = MessageLevel.Warning }));

        var run = await service.RunAsync(plan, new PlanRunOptions());

        Assert.Same(run, service.Current);
        Assert.False(service.IsRunning);
        Assert.Equal(PlanRunState.SucceededWithWarnings, run.State);
        Assert.Equal(
            [RunStepStatus.Succeeded, RunStepStatus.Succeeded, RunStepStatus.Warning, RunStepStatus.Succeeded, RunStepStatus.Succeeded],
            run.Steps.Select(s => s.Status));
        Assert.Equal(100, run.OverallProgress);
        Assert.Equal(["Rien à supprimer"], run.Warnings);
        Assert.Equal("Rien à supprimer", run.Steps[2].Details);
        Assert.Null(run.Error);
        Assert.Null(run.ResumeStep);
        Assert.Contains(run.Output, l => l is { Kind: RunLineKind.Step, Text: "Étape 2/5 : Montage de l'édition" });
        Assert.Contains(run.Output, l => l.Kind == RunLineKind.Output && l.Text.Contains("completed successfully", StringComparison.Ordinal));
        Assert.Equal(4, host.Runner.Commands.Count);

        // Journal complet dans le dossier Logs de l'espace de travail, et trace dans l'historique et le journal d'activité.
        Assert.EndsWith(".log", run.LogFile, StringComparison.Ordinal);
        Assert.Contains("Montage de l'édition", File.ReadAllText(run.LogFile!), StringComparison.Ordinal);
        var summary = Assert.Single(service.History);
        Assert.Equal((run.LogFile, PlanRunState.SucceededWithWarnings), (summary.LogFile, summary.State));
        Assert.Contains(host.Get<ActivityLog>().Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Rien à supprimer", StringComparison.Ordinal));
        Assert.False(host.Get<BusyService>().IsBusy);
    }

    /// <summary>La page est ouverte avant la fin : sans annonce, le bouton « Rapport » n'y apparaît jamais.</summary>
    [Fact]
    public void Complete_AnnouncesTheResult()
    {
        var run = new PlanRun(SamplePlans.Edition(@"C:\NTLike"), new PlanRunOptions(), DateTimeOffset.UnixEpoch);
        var changes = new List<string?>();
        run.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        run.Complete(new ExecutionResult { Completed = true, Success = true, ReportFile = @"C:\NTLike\rapport.html" });

        Assert.Contains(nameof(PlanRun.Result), changes);
    }

    [Fact]
    public async Task Checks_AreShownBeforeTheFirstStep_AndStopTheRun()
    {
        using var host = new FinishHost();
        var plan = SamplePlans.Edition(host.Workspace, SamplePlans.Step("fog", "Publier", new Checked("Droit manquant."), new Checked("Serveur injoignable.")));

        var run = await host.Get<PlanRunService>().RunAsync(plan, new PlanRunOptions());

        Assert.Equal(PlanRunState.Failed, run.State);
        Assert.Equal((0, "Vérifications", RunStepStatus.Failed), (run.Steps[0].Number, run.Steps[0].Title, run.Steps[0].Status));
        Assert.Equal(["Droit manquant.", "Serveur injoignable."], run.Steps[0].Details!.Split(Environment.NewLine));
        Assert.All(run.Steps.Skip(1), s => Assert.Equal(RunStepStatus.NotRun, s.Status));
        Assert.Same(run.Steps[0], run.CurrentStep);
        Assert.Same(run.Steps[1], run.ResumeStep);
        Assert.Empty(run.PositionText);
        Assert.Empty(host.Runner.Commands);

        // Malgré ses erreurs : les problèmes deviennent des avertissements.
        run = await host.Get<PlanRunService>().RunAsync(plan, new PlanRunOptions { AllowPlanWithErrors = true });
        Assert.Equal(PlanRunState.SucceededWithWarnings, run.State);
        Assert.Equal(["Droit manquant.", "Serveur injoignable."], run.Warnings);
        Assert.Equal(RunStepStatus.Warning, run.Steps[0].Status);
    }

    private sealed record Checked(string Problem) : HostedAction
    {
        public override string Summary => "Publier";

        public override IReadOnlyList<string> Details => [];

        public override string Command => "fog publish";

        public override Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken)
        {
            context.Fail(Problem);
            return Task.CompletedTask;
        }

        public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public async Task Run_AppliesTheEngineEventsOnTheUiThread()
    {
        using var host = new FinishHost(useQueue: true);
        var service = host.Get<PlanRunService>();
        var gate = host.Runner.Hold("/Mount-Image");

        var task = service.RunAsync(SamplePlans.Edition(host.Workspace), new PlanRunOptions());
        await gate.Reached;

        // Le moteur a avancé sur un autre thread ; rien n'est visible tant que l'interface n'a pas traité ses messages.
        var run = service.Current!;
        Assert.All(run.Steps, s => Assert.Equal(RunStepStatus.Pending, s.Status));
        Assert.True(host.Queue.Pending > 0);

        host.Queue.Drain();
        Assert.Equal(RunStepStatus.Succeeded, run.Steps[0].Status);
        Assert.Equal(RunStepStatus.Running, run.Steps[1].Status);
        Assert.Equal("Étape 2 sur 4", run.PositionText);
        Assert.Equal("DISM /Mount-Image", run.CurrentAction);
        Assert.Equal(25, run.OverallProgress);
        Assert.StartsWith("Étape 2 sur 4", host.Get<BusyService>().Message, StringComparison.Ordinal);

        gate.Release();
        await host.Queue.PumpUntilAsync(task);
        Assert.Equal(PlanRunState.Succeeded, run.State);
    }

    [Fact]
    public async Task Output_IsBounded_AndThousandsOfLinesKeepTheirOrder()
    {
        using var host = new FinishHost(useQueue: true);
        var lines = Enumerable.Range(1, PlanRun.MaxOutputLines + 1500).Select(i => $"ligne {i}").ToArray();
        host.Runner.Answer("/Export-Image", 0, lines);

        var task = host.Get<PlanRunService>().RunAsync(SamplePlans.Edition(host.Workspace), new PlanRunOptions());
        await host.Queue.PumpUntilAsync(task);

        var run = await task;
        Assert.Equal(PlanRun.MaxOutputLines, run.Output.Count);
        var numbers = run.Output.Where(l => l.Text.StartsWith("ligne ", StringComparison.Ordinal)).Select(l => int.Parse(l.Text[6..], null)).ToList();
        Assert.Equal(lines.Length, numbers[^1]);
        Assert.Equal(numbers.Order(), numbers);
        Assert.Equal(RunLineKind.Success, run.Output[^1].Kind);
    }

    [Fact]
    public async Task Cancel_StopsTheCommand_AndUnmountsWithoutSaving()
    {
        using var host = new FinishHost();
        var service = host.Get<PlanRunService>();
        var gate = host.Runner.Hold("/Remove-ProvisionedAppxPackage");
        var plan = SamplePlans.Edition(host.Workspace, SamplePlans.Step("apps", "Suppression des applications", SamplePlans.Dism("/Image:C:\\M /Remove-ProvisionedAppxPackage /PackageName:X")));

        var task = service.RunAsync(plan, new PlanRunOptions());
        await gate.Reached;
        Assert.True(service.IsRunning);
        Assert.True(service.Current!.CanCancel);

        Assert.True(service.Cancel());
        Assert.False(service.Cancel());
        var run = await task.WaitAsync(Timeout);

        Assert.True(gate.WasKilled);
        Assert.Equal(PlanRunState.Cancelled, run.State);
        Assert.Equal(RunStepStatus.Cancelled, run.Steps[2].Status);
        Assert.Equal([RunStepStatus.NotRun, RunStepStatus.NotRun], run.Steps.Skip(3).Select(s => s.Status));
        Assert.Contains(@"/Unmount-Image /MountDir:C:\M /Discard", host.Runner.Commands);
        Assert.DoesNotContain(@"/Unmount-Image /MountDir:C:\M /Commit", host.Runner.Commands);
        Assert.Same(run.Steps[1], run.ResumeStep);
        Assert.Same(run.Steps[2], run.CurrentStep);
        Assert.True(run.OverallProgress < 100);
        Assert.Equal(LogLevel.Warning, host.Get<ActivityLog>().Entries[^1].Level);
    }

    [Fact]
    public async Task Cancel_DuringAMount_WaitsForItsEnd()
    {
        using var host = new FinishHost();
        var service = host.Get<PlanRunService>();
        var gate = host.Runner.Hold("/Mount-Image");

        var task = service.RunAsync(SamplePlans.Edition(host.Workspace), new PlanRunOptions());
        await gate.Reached;
        Assert.True(service.Current!.IsUninterruptible);
        Assert.True(service.Current.CanCancel);

        // La demande est retenue, jamais appliquée au milieu du montage.
        Assert.True(service.Cancel());
        Assert.Equal("Annulation après cette opération", service.Current.StateText);
        Assert.True(service.Current.IsCancelling);
        Assert.False(gate.WasKilled);
        gate.Release();
        var run = await task.WaitAsync(Timeout);

        Assert.False(gate.WasKilled);
        Assert.Equal(PlanRunState.Cancelled, run.State);
        Assert.Equal(RunStepStatus.Succeeded, run.Steps[1].Status);
        Assert.Contains(@"/Unmount-Image /MountDir:C:\M /Discard", host.Runner.Commands);
        Assert.DoesNotContain("/Export-Image", host.Runner.Commands);
    }

    [Fact]
    public async Task Failure_IsReported_AndResumesAtTheMount()
    {
        using var host = new FinishHost();
        var service = host.Get<PlanRunService>();
        host.Runner.Answer("/Add-Driver", 2, "Error: 2");
        var plan = SamplePlans.Edition(host.Workspace, SamplePlans.Step("drivers", "Ajout des pilotes", SamplePlans.Dism("/Image:C:\\M /Add-Driver")));

        var run = await service.RunAsync(plan, new PlanRunOptions());

        Assert.Equal(PlanRunState.Failed, run.State);
        Assert.Equal(RunStepStatus.Failed, run.Steps[2].Status);
        Assert.Contains("Ajout des pilotes", run.Error, StringComparison.Ordinal);
        Assert.Same(run.Steps[1], run.ResumeStep);
        Assert.Equal(LogLevel.Error, host.Get<ActivityLog>().Entries[^1].Level);

        // Reprise : les étapes déjà faites sont ignorées.
        host.Runner.Commands.Clear();
        var resumed = await service.RunAsync(plan, new PlanRunOptions { StartAtStepId = run.ResumeStep!.Step.Id, ContinueOnError = true });
        Assert.Equal(RunStepStatus.Skipped, resumed.Steps[0].Status);
        Assert.Equal(PlanRunState.CompletedWithErrors, resumed.State);
        Assert.Contains("/Export-Image", host.Runner.Commands);
        Assert.Equal(2, service.History.Count);
        Assert.Equal(PlanRunState.CompletedWithErrors, service.History[0].State);
    }

    [Fact]
    public async Task Simulation_RunsNothing_AndWritesNoLog()
    {
        using var host = new FinishHost();
        var service = host.Get<PlanRunService>();

        var run = await service.RunAsync(SamplePlans.Edition(host.Workspace), new PlanRunOptions { WhatIf = true });

        Assert.Empty(host.Runner.Commands);
        Assert.Null(run.LogFile);
        Assert.Equal(PlanRunState.Succeeded, run.State);
        Assert.Equal("Simulation réussie", run.StateText);
        Assert.Contains(run.Output, l => l.Text.StartsWith("[Simulation]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RefusedPlan_LeavesEveryStepNotRun()
    {
        using var host = new FinishHost();
        var plan = SamplePlans.Edition(host.Workspace);
        plan.Issues.Add(new(Core.Validation.IssueSeverity.Error, "NTL-TEST-001", "Preset à corriger"));

        var run = await host.Get<PlanRunService>().RunAsync(plan, new PlanRunOptions());

        Assert.Equal(PlanRunState.Failed, run.State);
        Assert.All(run.Steps, s => Assert.Equal(RunStepStatus.NotRun, s.Status));
        Assert.Contains("Preset à corriger", run.Error, StringComparison.Ordinal);
        Assert.Empty(host.Runner.Commands);
    }

    [Fact]
    public async Task PlanWithErrors_RunsWhenAllowed()
    {
        using var host = new FinishHost();
        var plan = SamplePlans.Edition(host.Workspace);
        plan.Issues.Add(new(Core.Validation.IssueSeverity.Error, "NTL-TEST-001", "Preset à corriger"));

        var run = await host.Get<PlanRunService>().RunAsync(plan, new PlanRunOptions { AllowPlanWithErrors = true });

        Assert.True(run.State is PlanRunState.Succeeded or PlanRunState.SucceededWithWarnings, run.Error);
        Assert.Contains("/Export-Image", host.Runner.Commands);
    }

    [Fact]
    public async Task ElapsedTime_IsKeptUpToDate()
    {
        var clock = new ManualClock();
        using var host = new FinishHost(services => services.AddSingleton<TimeProvider>(clock));
        var gate = host.Runner.Hold("/Export-Image");
        var service = host.Get<PlanRunService>();
        var task = service.RunAsync(SamplePlans.Edition(host.Workspace), new PlanRunOptions());
        await gate.Reached;
        Assert.Equal("0 s", service.Current!.DurationText);

        clock.Advance(TimeSpan.FromSeconds(75));
        Assert.Equal("1 min 15 s", service.Current.DurationText);

        gate.Release();
        var run = await task.WaitAsync(Timeout);

        // La durée du moteur remplace le temps affiché, et la minuterie est arrêtée.
        var duration = run.Duration;
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(duration, run.Duration);
        Assert.Equal(0, clock.ActiveTimers);
    }

    [Fact]
    public void OverallProgress_FollowsTheActions_AndNeverGoesBack()
    {
        var step = SamplePlans.Step("a", "Deux actions", SamplePlans.Dism("/A"), SamplePlans.Dism("/B"));
        var last = SamplePlans.Step("b", "Fin", SamplePlans.Dism("/C"));
        var plan = new BuildPlan { Title = "Plan", PresetName = "Plan", Layout = new WorkspaceLayout(@"C:\W"), Steps = [step, last] };
        var run = new PlanRun(plan, new PlanRunOptions(), DateTimeOffset.UnixEpoch);

        run.OnStepStarted(step);
        run.OnActionStarted(step, step.Actions[0]);
        run.OnProgress(50);
        Assert.Equal(12.5, run.OverallProgress);
        run.OnActionStarted(step, step.Actions[1]);
        Assert.Equal(25, run.OverallProgress);
        run.OnProgress(80);
        Assert.Equal(45, run.OverallProgress);
        run.OnProgress(10);
        Assert.Equal(45, run.OverallProgress);
        run.OnStepCompleted(step, Core.Execution.StepOutcome.Succeeded, TimeSpan.Zero, null, []);
        Assert.Equal(50, run.OverallProgress);
    }

    [Fact]
    public async Task UnexpectedError_EndsTheRun()
    {
        using var host = new FinishHost();
        host.Session.Preset.Unattend.Enabled = true;
        host.OpenSource();
        var service = host.Get<PlanRunService>();
        var preview = host.Get<BuildService>().CreatePreviewPlan();

        // Un plan d'aperçu ne s'exécute pas : BuildService lève une exception, que le suivi doit absorber.
        var run = await service.RunAsync(preview, new PlanRunOptions());

        Assert.Equal(PlanRunState.Failed, run.State);
        Assert.Contains("aperçu", run.Error, StringComparison.Ordinal);
        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task OnlyOneRunAtATime()
    {
        using var host = new FinishHost();
        var service = host.Get<PlanRunService>();
        var gate = host.Runner.Hold("/Cleanup-Mountpoints");
        var plan = SamplePlans.Edition(host.Workspace);
        var first = service.RunAsync(plan, new PlanRunOptions());
        await gate.Reached;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(plan, new PlanRunOptions()));
        Assert.True(service.IsRunning);

        gate.Release();
        Assert.Equal(PlanRunState.Succeeded, (await first.WaitAsync(Timeout)).State);
    }

    [Fact]
    public async Task Closing_AsksDuringARun_ThenWaitsForTheRollback()
    {
        using var host = new FinishHost();
        var service = host.Get<PlanRunService>();
        var lifetime = host.Get<AppLifetime>();
        Assert.True(lifetime.CanClose());

        var gate = host.Runner.Hold("/Export-Image");
        var task = service.RunAsync(SamplePlans.Edition(host.Workspace), new PlanRunOptions());
        await gate.Reached;

        host.Dialogs.ConfirmAnswer = false;
        Assert.False(lifetime.CanClose());
        Assert.True(service.Current!.CanCancel);
        Assert.Contains("sans enregistrer", Assert.Single(host.Dialogs.Messages).Message, StringComparison.Ordinal);

        host.Dialogs.ConfirmAnswer = true;
        Assert.True(lifetime.CanClose());
        Assert.Empty(await lifetime.ShutdownAsync(Timeout));
        Assert.True(task.IsCompleted || (await Task.WhenAny(task, Task.Delay(Timeout))) == task);
        Assert.Equal(PlanRunState.Cancelled, (await task).State);
    }

    [Fact]
    public async Task Closing_IsRefusedDuringAMount()
    {
        using var host = new FinishHost();
        var service = host.Get<PlanRunService>();
        var gate = host.Runner.Hold("/Mount-Image");
        var task = service.RunAsync(SamplePlans.Edition(host.Workspace), new PlanRunOptions());
        await gate.Reached;

        Assert.False(host.Get<AppLifetime>().CanClose());
        Assert.Equal("warning", Assert.Single(host.Dialogs.Messages).Kind);
        Assert.False(service.Current!.IsCancelling);

        gate.Release();
        Assert.Equal(PlanRunState.Succeeded, (await task.WaitAsync(Timeout)).State);
    }

    [Theory]
    [InlineData(0.2, "moins d'une seconde")]
    [InlineData(42, "42 s")]
    [InlineData(120, "2 min")]
    [InlineData(750, "12 min 30 s")]
    [InlineData(3905, "1 h 05 min")]
    public void Duration_IsReadable(double seconds, string expected) => Assert.Equal(expected, FinishText.Duration(TimeSpan.FromSeconds(seconds)));

    /// <summary>Horloge avancée par le test ; les minuteries périodiques battent une fois par avance.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private readonly List<ManualTimer> _timers = new();
        private TimeSpan _elapsed;

        public int ActiveTimers => _timers.Count;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _elapsed.Ticks;

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch + _elapsed;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, () => callback(state));
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            _elapsed += by;
            _timers.ToList().ForEach(t => t.Tick());
        }

        private sealed class ManualTimer(ManualClock owner, Action tick) : ITimer
        {
            public void Tick() => tick();

            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() => owner._timers.Remove(this);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
