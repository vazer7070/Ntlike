using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.Execution.TestPlans;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Déroulement du plan : ordre, portées, retours arrière, finally, politiques d'échec, reprise, annulation.</summary>
public sealed class PlanExecutorTests
{
    private readonly FakeProcessRunner _runner = new();
    private readonly InMemoryFileSystem _files = new();
    private readonly FakeDismService _dism = new();
    private readonly RecordingObserver _observer = new();

    private PlanExecutor CreateExecutor(IRegistryEditor? registry = null) =>
        new(_runner, _files, _dism, registry: registry) { DelayAsync = (_, _) => Task.CompletedTask };

    private Task<ExecutionResult> Execute(BuildPlan plan, ExecutionOptions? options = null, CancellationToken token = default) =>
        CreateExecutor().ExecuteAsync(plan, options, _observer, token);

    [Fact]
    public async Task Successful_plan_runs_every_step_in_order()
    {
        var plan = Plan(Step("a", Run("first")), Step("b", Run("second"), Run("third")));

        var result = await Execute(plan);

        Assert.True(result.Success);
        Assert.True(result.Completed);
        Assert.Null(result.Error);
        Assert.Equal(["tool.exe first", "tool.exe second", "tool.exe third"], _runner.CommandLines);
        Assert.Equal(["a", "b"], result.Steps.Select(s => s.StepId));
        Assert.All(result.Steps, s => Assert.Equal(StepOutcome.Succeeded, s.Outcome));
        Assert.Equal(
            ["start a 1/2", "action a RunProcessAction", "done a Succeeded", "start b 2/2", "action b RunProcessAction", "action b RunProcessAction", "done b Succeeded"],
            _observer.Events);
    }

    [Fact]
    public async Task Failure_inside_nested_scopes_rolls_back_in_reverse_order_and_stops()
    {
        _runner.On("broken", FakeProcessRunner.Exit(5, error: "accès refusé"));
        var plan = Plan(
            Open("mount", "outer", [Run("mount outer")], Run("rollback outer")),
            Open("hives", "inner", [Run("load hives")], Run("rollback inner 1"), Run("rollback inner 2")),
            Step("work", Run("broken")),
            Close("unload", "inner", Run("unload hives")),
            Close("unmount", "outer", Run("unmount outer")));

        var result = await Execute(plan);

        Assert.False(result.Success);
        Assert.False(result.Completed);
        Assert.Equal(ExecutionErrorCodes.StepFailed, result.ErrorCode);
        Assert.Equal("work", result.FailedStepId);
        Assert.Equal("mount", result.ResumeStepId);
        Assert.Equal(
            ["tool.exe mount outer", "tool.exe load hives", "tool.exe broken", "tool.exe rollback inner 1", "tool.exe rollback inner 2", "tool.exe rollback outer"],
            _runner.CommandLines);
        Assert.Equal(
            [StepOutcome.Succeeded, StepOutcome.Succeeded, StepOutcome.Failed, StepOutcome.NotRun, StepOutcome.NotRun],
            result.Steps.Select(s => s.Outcome));
        var failed = result.Steps[2];
        Assert.Contains("code de sortie 5", failed.Error);
        Assert.Contains("accès refusé", failed.Error);
        Assert.Contains("Retour arrière des portées ouvertes effectué", result.Error);
        Assert.Empty(result.RollbackErrors);
    }

    [Fact]
    public async Task Rollback_errors_are_recorded_without_interrupting_the_rollback()
    {
        _runner.On("broken", FakeProcessRunner.Exit(1));
        _runner.On("rollback bad", FakeProcessRunner.Exit(2));
        var plan = Plan(
            Open("mount", "image", [Run("mount")], Run("rollback bad"), Run("rollback good")),
            Step("work", Run("broken")));

        var result = await Execute(plan);

        Assert.Equal(["tool.exe mount", "tool.exe broken", "tool.exe rollback bad", "tool.exe rollback good"], _runner.CommandLines);
        var error = Assert.Single(result.RollbackErrors);
        Assert.Contains("image", error);
        Assert.Contains("code de sortie 2", error);
        Assert.Contains(_observer.Warnings, w => w.Contains("Retour arrière de la portée « image »", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failed_opening_step_is_rolled_back_too()
    {
        _runner.On("mount", FakeProcessRunner.Exit(50));
        var plan = Plan(Open("mount", "image", [Run("mount")], Run("discard")), Close("unmount", "image", Run("commit")));

        var result = await Execute(plan);

        Assert.Equal(["tool.exe mount", "tool.exe discard"], _runner.CommandLines);
        Assert.Equal("mount", result.ResumeStepId);
    }

    [Fact]
    public async Task Finally_actions_always_run_and_their_failure_fails_the_step()
    {
        _runner.On("first broken", FakeProcessRunner.Exit(3));
        _runner.On("cleanup broken", FakeProcessRunner.Exit(4));
        var failing = Step("failing", Run("first broken"), Run("never"));
        failing.Finally.Add(Run("cleanup 1"));
        var succeedsButCleanupFails = Step("cleanup", Run("ok"));
        succeedsButCleanupFails.Finally.Add(Run("cleanup broken"));
        succeedsButCleanupFails.Finally.Add(Run("cleanup 2"));
        var plan = Plan(
            new PlanStep { Id = "optional", Title = "Facultative", Actions = [Run("first broken")], Finally = [Run("cleanup 0")], OnFailure = FailurePolicy.Continue },
            succeedsButCleanupFails,
            failing);

        var result = await Execute(plan);

        Assert.Equal(
            ["tool.exe first broken", "tool.exe cleanup 0", "tool.exe ok", "tool.exe cleanup broken", "tool.exe cleanup 2"],
            _runner.CommandLines);
        Assert.Equal(StepOutcome.Failed, result.Steps[1].Outcome);
        Assert.StartsWith("Bloc « finally » :", result.Steps[1].Error);
        Assert.Equal(StepOutcome.NotRun, result.Steps[2].Outcome);
    }

    [Fact]
    public async Task Finally_runs_after_a_failure_before_the_rollback()
    {
        _runner.On("broken", FakeProcessRunner.Exit(1));
        var work = Step("work", Run("broken"), Run("skipped"));
        work.Finally.Add(Run("unload hives"));
        var plan = Plan(Open("mount", "image", [Run("mount")], Run("discard")), work);

        await Execute(plan);

        Assert.Equal(["tool.exe mount", "tool.exe broken", "tool.exe unload hives", "tool.exe discard"], _runner.CommandLines);
    }

    [Fact]
    public async Task Continue_policy_keeps_going_and_reports_completion_with_errors()
    {
        _runner.On("optional", FakeProcessRunner.Exit(9));
        var plan = Plan(
            Open("mount", "image", [Run("mount")], Run("discard")),
            new PlanStep { Id = "opt", Title = "Facultative", Actions = [Run("optional")], OnFailure = FailurePolicy.Continue },
            Close("unmount", "image", Run("commit")));

        var result = await Execute(plan);

        Assert.True(result.Completed);
        Assert.False(result.Success);
        Assert.Equal(ExecutionErrorCodes.CompletedWithErrors, result.ErrorCode);
        Assert.Equal("opt", result.FailedStepId);
        Assert.Equal("mount", result.ResumeStepId);
        Assert.Equal(["tool.exe mount", "tool.exe optional", "tool.exe commit"], _runner.CommandLines);
        Assert.Contains(_observer.Warnings, w => w.Contains("étape facultative", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("before", true)]
    [InlineData("inside", false)]
    [InlineData("none", true)]
    public async Task A_step_that_keeps_a_result_is_left_out_after_a_tolerated_failure(string failure, bool isKept)
    {
        _runner.On("do " + failure, FakeProcessRunner.Exit(9));
        PlanStep Optional(string id) => new() { Id = id, Title = id, Actions = [Run("do " + id)], OnFailure = FailurePolicy.Continue };

        var result = await Execute(Plan(Optional("before"), Step("first", Run("first")), Optional("inside"), new PlanStep { Id = "keep", Title = "Garder", Actions = [Run("keep")], CleanSince = "first" }, Step("last", Run("last"))));

        Assert.True(result.Completed);
        Assert.Equal(failure == "none", result.Success);
        Assert.Equal(isKept, _runner.CommandLines.Contains("tool.exe keep"));
        Assert.Equal(isKept ? StepOutcome.Succeeded : StepOutcome.NotRun, result.Steps[3].Outcome);
        Assert.Contains("tool.exe last", _runner.CommandLines);
        Assert.Equal(isKept ? [] : ["Garder : non faite, échec de « inside »"], _observer.Warnings.Where(w => w.Contains("non faite", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ContinueOnError_option_overrides_the_abort_policy()
    {
        _runner.On("broken", FakeProcessRunner.Exit(1));
        var plan = Plan(Step("a", Run("broken")), Step("b", Run("after")));

        var result = await Execute(plan, new ExecutionOptions { ContinueOnError = true });

        Assert.True(result.Completed);
        Assert.False(result.Success);
        Assert.Equal(["tool.exe broken", "tool.exe after"], _runner.CommandLines);
    }

    [Fact]
    public async Task Scope_left_open_at_the_end_is_rolled_back_with_a_warning()
    {
        var plan = Plan(Open("mount", "image", [Run("mount")], Run("discard")), Step("work", Run("work")));

        var result = await Execute(plan);

        Assert.True(result.Success);
        Assert.Equal(["tool.exe mount", "tool.exe work", "tool.exe discard"], _runner.CommandLines);
        Assert.Contains(_observer.Warnings, w => w.Contains("Portées encore ouvertes", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Plan_with_errors_is_refused_unless_explicitly_allowed()
    {
        var plan = Plan(Step("a", Run("x")));
        plan.Issues.Add(new ValidationIssue(IssueSeverity.Error, "NTL-TEST-001", "Preset invalide"));

        var refused = await Execute(plan);

        Assert.False(refused.Success);
        Assert.False(refused.Completed);
        Assert.Equal(ExecutionErrorCodes.PlanHasErrors, refused.ErrorCode);
        Assert.Contains("NTL-TEST-001", refused.Error);
        Assert.Equal(StepOutcome.NotRun, Assert.Single(refused.Steps).Outcome);
        Assert.Empty(_runner.Requests);

        var forced = await Execute(plan, new ExecutionOptions { AllowPlanWithErrors = true });

        Assert.True(forced.Success);
        Assert.Single(_runner.Requests);
        Assert.Contains(_observer.Warnings, w => w.Contains("exécution forcée", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StartAtStepId_skips_earlier_steps()
    {
        var plan = Plan(Step("a", Run("a")), Step("b", Run("b")), Step("c", Run("c")));

        var result = await Execute(plan, new ExecutionOptions { StartAtStepId = "B" });

        Assert.True(result.Success);
        Assert.Equal(["tool.exe b", "tool.exe c"], _runner.CommandLines);
        Assert.Equal([StepOutcome.Skipped, StepOutcome.Succeeded, StepOutcome.Succeeded], result.Steps.Select(s => s.Outcome));
        Assert.Contains("done a Skipped", _observer.Events);
        Assert.DoesNotContain("start a 1/3", _observer.Events);
    }

    [Fact]
    public async Task Unknown_resume_step_is_refused()
    {
        var result = await Execute(Plan(Step("a", Run("a"))), new ExecutionOptions { StartAtStepId = "nope" });

        Assert.Equal(ExecutionErrorCodes.ResumeStepNotFound, result.ErrorCode);
        Assert.Empty(_runner.Requests);
    }

    [Fact]
    public async Task Resuming_inside_a_scope_is_refused_and_points_to_the_opening_step()
    {
        var plan = Plan(
            Step("prepare", Run("prepare")),
            Open("mount", "image", [Run("mount")], Run("discard")),
            Step("work", Run("work")),
            Close("unmount", "image", Run("commit")),
            Step("after", Run("after")));

        var refused = await Execute(plan, new ExecutionOptions { StartAtStepId = "work" });

        Assert.Equal(ExecutionErrorCodes.ResumeInsideScope, refused.ErrorCode);
        Assert.Contains("« mount »", refused.Error);
        Assert.Empty(_runner.Requests);
        Assert.Equal("mount", PlanScopes.SafeResumeStepId(plan, "work"));

        var afterScope = await Execute(plan, new ExecutionOptions { StartAtStepId = "after" });
        Assert.True(afterScope.Success);
        Assert.Equal(["tool.exe after"], _runner.CommandLines);
    }

    [Fact]
    public async Task Resuming_in_open_scopes_restores_their_rollback()
    {
        _runner.On("work", FakeProcessRunner.Exit(1));
        var plan = Plan(
            Open("mount", "image", [Run("mount")], Run("discard")),
            Step("work", Run("work")),
            Close("unmount", "image", Run("commit")));

        var result = await Execute(plan, new ExecutionOptions { StartAtStepId = "work", ResumeInOpenScopes = true });

        Assert.Equal(["tool.exe work", "tool.exe discard"], _runner.CommandLines);
        Assert.Equal("mount", result.ResumeStepId);
        Assert.Equal([StepOutcome.Skipped, StepOutcome.Failed, StepOutcome.NotRun], result.Steps.Select(s => s.Outcome));
    }

    [Fact]
    public async Task Cancellation_stops_the_action_runs_finally_and_rolls_back()
    {
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _runner.OnAsync(r => r.Arguments == "long", async (_, _, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return FakeProcessRunner.Ok();
        });
        var work = Step("work", Run("long"), Run("never"));
        work.Finally.Add(Run("unload"));
        var plan = Plan(Open("mount", "image", [Run("mount")], Run("discard")), work, Step("after", Run("after")));

        var execution = Execute(plan, token: cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();
        var result = await execution.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(result.Cancelled);
        Assert.False(result.Success);
        Assert.Equal(ExecutionErrorCodes.Cancelled, result.ErrorCode);
        Assert.Equal("mount", result.ResumeStepId);
        Assert.Equal(["tool.exe mount", "tool.exe long", "tool.exe unload", "tool.exe discard"], _runner.CommandLines);
        Assert.Equal([StepOutcome.Succeeded, StepOutcome.Cancelled, StepOutcome.NotRun], result.Steps.Select(s => s.Outcome));
    }

    [Fact]
    public async Task Cancellation_before_start_runs_nothing()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await Execute(Plan(Step("a", Run("a"))), token: cts.Token);

        Assert.True(result.Cancelled);
        Assert.Empty(_runner.Requests);
        Assert.Equal(StepOutcome.NotRun, Assert.Single(result.Steps).Outcome);
        Assert.Equal("a", result.ResumeStepId);
    }

    [Fact]
    public async Task WhatIf_has_no_side_effect_and_describes_every_action()
    {
        var registry = new InMemoryRegistryEditor();
        var plan = Plan(
            Open("mount", "image", [Run("/Mount-Image", "dism.exe")], Run("/Unmount-Image /Discard", "dism.exe")),
            Step(
                "work",
                new WriteTextFileAction(@"C:\NTLike\Media\autounattend.xml", "<Password>Secret123!</Password>") { Sensitive = true },
                new RunProcessAction("net.exe", "user admin /password:Secret123!"),
                new PowerShellAction("Write-Output 'bonjour'"),
                new ApplyRegistryAction([RegistryOperation.SetDword(@"HKLM\NTLIKE_SOFTWARE\Test", "Value", 1)]),
                new RemoveProvisionedAppxAction(@"C:\NTLike\Mount\Install", ["*Bing*"]),
                new DeletePathAction(@"C:\NTLike\Temp\old") { TakeOwnership = true },
                new MessageAction("Attention") { Level = MessageLevel.Warning }),
            Close("unmount", "image", Run("/Unmount-Image /Commit", "dism.exe")));

        var result = await CreateExecutor(registry).ExecuteAsync(plan, new ExecutionOptions { WhatIf = true }, _observer);

        Assert.True(result.Success);
        Assert.True(result.WhatIf);
        Assert.Empty(_runner.Requests);
        Assert.Empty(_files.Operations);
        Assert.Empty(_dism.Calls);
        Assert.Empty(registry.Applied);
        var outputs = string.Join("\n", _observer.Outputs);
        Assert.Contains("[Simulation] Exécuter dism.exe", outputs);
        Assert.Contains("contenu sensible masqué", outputs);
        Assert.Contains("Motifs : *Bing*", outputs);
        Assert.Contains("HKLM\\NTLIKE_SOFTWARE\\Test\\Value = 1 (DWord)", outputs);
        Assert.Contains("| Write-Output 'bonjour'", outputs);
        Assert.DoesNotContain("Secret123!", outputs);
        Assert.Contains("/password:********", outputs);
        Assert.Equal(StepOutcome.SucceededWithWarnings, result.Steps[1].Outcome);
        Assert.DoesNotContain(_observer.Outputs, o => o.Contains("discard", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Observer_exceptions_do_not_break_the_execution()
    {
        var result = await CreateExecutor().ExecuteAsync(Plan(Step("a", Run("a"))), observer: new ThrowingObserver());

        Assert.True(result.Success);
    }

    [Fact]
    public async Task Log_file_is_timestamped_and_masks_secrets()
    {
        var directory = Directory.CreateTempSubdirectory("ntlike-log-");
        try
        {
            var logFile = Path.Combine(directory.FullName, "logs", "execution.log");
            _runner.On("net.exe", FakeProcessRunner.Ok("mot de passe : MonSecret42"));
            var executor = CreateExecutor();
            executor.Clock = () => new DateTimeOffset(2026, 12, 21, 8, 30, 15, 123, TimeSpan.Zero);
            var plan = Plan(Step(
                "secret",
                new RunProcessAction("net.exe", "use \\\\srv\\share /user:dom\\admin /password:MonSecret42"),
                new WriteTextFileAction(@"C:\NTLike\Media\unattend.xml", "<Value>MonSecret42</Value>") { Sensitive = true }));

            var result = await executor.ExecuteAsync(plan, new ExecutionOptions { LogFile = logFile, SensitiveValues = ["MonSecret42"] }, _observer);

            Assert.True(result.Success);
            var bytes = await File.ReadAllBytesAsync(logFile);
            Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
            var log = await File.ReadAllTextAsync(logFile);
            Assert.DoesNotContain("MonSecret42", log);
            Assert.DoesNotContain("MonSecret42", string.Join("\n", _observer.Outputs));
            Assert.Contains("contenu sensible non journalisé", log);
            var lines = log.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.All(lines, l => Assert.StartsWith("2026-12-21 08:30:15.123 [", l));
            Assert.Contains(lines, l => l.StartsWith("2026-12-21 08:30:15.123 [SORTIE] mot de passe : ********", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.Contains("[INFO  ] Étape 1/1 : Étape secret [secret]", StringComparison.Ordinal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Unwritable_log_is_reported_as_a_warning()
    {
        var directory = Directory.CreateTempSubdirectory("ntlike-log-");
        try
        {
            var result = await Execute(Plan(Step("a", Run("a"))), new ExecutionOptions { LogFile = directory.FullName });

            Assert.True(result.Success);
            Assert.Contains(_observer.Warnings, w => w.Contains("Impossible d'ouvrir le journal", StringComparison.Ordinal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Constructor_rejects_missing_dependencies()
    {
        Assert.Throws<ArgumentNullException>(() => new PlanExecutor(null!, _files, _dism));
        Assert.Throws<ArgumentNullException>(() => new PlanExecutor(_runner, null!, _dism));
        Assert.Throws<ArgumentNullException>(() => new PlanExecutor(_runner, _files, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => CreateExecutor().ExecuteAsync(null!));
    }

    private sealed class ThrowingObserver : IExecutionObserver
    {
        public void StepStarted(PlanStep step, int stepNumber, int stepCount) => throw new InvalidOperationException("observateur");

        public void ActionStarted(PlanStep step, PlanAction action) => throw new InvalidOperationException("observateur");

        public void Output(string line) => throw new InvalidOperationException("observateur");

        public void Progress(double percent) => throw new InvalidOperationException("observateur");

        public void Warning(string message) => throw new InvalidOperationException("observateur");

        public void StepCompleted(PlanStep step, StepResult result) => throw new InvalidOperationException("observateur");
    }
}
