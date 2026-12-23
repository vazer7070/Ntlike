using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using static Ntlike.Core.Tests.Execution.TestPlans;

namespace Ntlike.Core.Tests.Execution;

/// <summary>
/// Portées dont l'étape d'ouverture ou de fermeture n'aboutit pas : le retour arrière s'exécute une fois, et une seule.
/// </summary>
public sealed class PlanExecutorScopeTests
{
    private readonly FakeProcessRunner _runner = new();
    private readonly RecordingObserver _observer = new();

    private Task<ExecutionResult> Execute(BuildPlan plan, ExecutionOptions? options = null, CancellationToken token = default) =>
        new PlanExecutor(_runner, new InMemoryFileSystem(), new FakeDismService()) { DelayAsync = (_, _) => Task.CompletedTask }
            .ExecuteAsync(plan, options, _observer, token);

    /// <summary>Plan réaliste : deux images montées tour à tour dans le même dossier, dans une portée englobante.</summary>
    private static BuildPlan TwoImages() => Plan(
        Open("workspace", "workspace", [Run("prepare")], Run("clean workspace")),
        Mount(1),
        Step("work#1", Run("work 1")),
        Close("unmount#1", "image#1", Run("commit 1")),
        Mount(2),
        Step("work#2", Run("work 2")),
        Close("unmount#2", "image#2", Run("commit 2")),
        Close("finish", "workspace", Run("finish")));

    private static PlanStep Mount(int index) =>
        Open($"mount#{index}", $"image#{index}", [Run($"check {index}"), Run($"mount {index}"), Run($"verify {index}")], Run($"discard {index}"), Run($"cleanup {index}"));

    private static IEnumerable<string> Lines(params string[] arguments) => arguments.Select(a => "tool.exe " + a);

    [Fact]
    public async Task Failure_in_the_middle_of_the_opening_step_rolls_the_scope_back_once()
    {
        _runner.On("mount 1", FakeProcessRunner.Exit(5));
        var plan = TwoImages();
        plan.Steps[1].Finally.Add(Run("finally 1"));

        var result = await Execute(plan);

        Assert.Equal(Lines("prepare", "check 1", "mount 1", "finally 1", "discard 1", "cleanup 1", "clean workspace"), _runner.CommandLines);
        Assert.False(result.Completed);
        Assert.Equal(ExecutionErrorCodes.StepFailed, result.ErrorCode);
        Assert.Equal("mount#1", result.FailedStepId);
        Assert.Equal("workspace", result.ResumeStepId);
        Assert.Empty(result.RollbackErrors);
        Assert.Equal(
            [StepOutcome.Succeeded, StepOutcome.Failed, .. Enumerable.Repeat(StepOutcome.NotRun, 6)],
            result.Steps.Select(s => s.Outcome));
    }

    /// <summary>Winre.wim retiré de l'image : son traitement est sauté, la construction continue.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scope_without_its_required_file_is_skipped_with_a_warning(bool present)
    {
        var files = new InMemoryFileSystem();
        if (present)
        {
            files.AddFile(@"C:\M\Winre.wim", "x");
        }

        var plan = TwoImages();
        var mount = plan.Steps[1];
        plan.Steps[1] = new PlanStep { Id = mount.Id, Title = mount.Title, TargetLabel = "WinRE", Actions = mount.Actions, OpensScope = mount.OpensScope! with { RequiredFile = @"C:\M\Winre.wim" } };

        var result = await new PlanExecutor(_runner, files, new FakeDismService()).ExecuteAsync(plan, observer: _observer);

        Assert.True(result.Success, result.Error);
        Assert.Equal(present ? 12 : 7, _runner.CommandLines.Count);
        Assert.Equal(present ? [] : [@"WinRE ignoré, fichier absent : C:\M\Winre.wim"], result.Warnings);
        Assert.Equal(
            [StepOutcome.Succeeded, .. Enumerable.Repeat(present ? StepOutcome.Succeeded : StepOutcome.NotRun, 3), .. Enumerable.Repeat(StepOutcome.Succeeded, 4)],
            result.Steps.Select(s => s.Outcome));
    }

    [Fact]
    public async Task Cancellation_in_the_middle_of_the_opening_step_rolls_the_scope_back_once()
    {
        using var cts = new CancellationTokenSource();
        _runner.OnAsync(r => r.Arguments == "mount 1", async (_, _, token) =>
        {
            await cts.CancelAsync();
            token.ThrowIfCancellationRequested();
            return FakeProcessRunner.Ok();
        });

        var result = await Execute(TwoImages(), token: cts.Token);

        Assert.True(result.Cancelled);
        Assert.Equal(Lines("prepare", "check 1", "mount 1", "discard 1", "cleanup 1", "clean workspace"), _runner.CommandLines);
        Assert.Equal("mount#1", result.FailedStepId);
        Assert.Equal("workspace", result.ResumeStepId);
        Assert.Equal(StepOutcome.Cancelled, result.Steps[1].Outcome);
        Assert.Contains("Retour arrière des portées ouvertes effectué", result.Error);
    }

    [Fact]
    public async Task Failing_rollback_of_the_opening_step_does_not_stop_the_others_and_is_not_repeated()
    {
        _runner.On("mount 1", FakeProcessRunner.Exit(5));
        _runner.On("discard 1", FakeProcessRunner.Exit(6));
        _runner.On("clean workspace", FakeProcessRunner.Exit(7));

        var result = await Execute(TwoImages());

        Assert.Equal(Lines("prepare", "check 1", "mount 1", "discard 1", "cleanup 1", "clean workspace"), _runner.CommandLines);
        Assert.Equal(2, result.RollbackErrors.Count);
        Assert.Contains("« image#1 »", result.RollbackErrors[0]);
        Assert.Contains("code de sortie 6", result.RollbackErrors[0]);
        Assert.Contains("« workspace »", result.RollbackErrors[1]);
        Assert.Contains("code de sortie 7", result.RollbackErrors[1]);
        Assert.Contains("code de sortie 5", result.Error);
    }

    [Fact]
    public async Task Failed_closing_step_rolls_the_scope_back_once()
    {
        _runner.On("commit 1", FakeProcessRunner.Exit(5));

        var result = await Execute(TwoImages());

        Assert.Equal(
            Lines("prepare", "check 1", "mount 1", "verify 1", "work 1", "commit 1", "discard 1", "cleanup 1", "clean workspace"),
            _runner.CommandLines);
        Assert.Equal("unmount#1", result.FailedStepId);
        Assert.Equal("workspace", result.ResumeStepId);
    }

    [Fact]
    public async Task Continuing_after_a_failed_mount_undoes_it_at_once_and_skips_the_steps_of_the_image()
    {
        _runner.On("mount 1", FakeProcessRunner.Exit(5));

        var result = await Execute(TwoImages(), new ExecutionOptions { ContinueOnError = true });

        Assert.Equal(
            Lines(
                "prepare",
                "check 1", "mount 1", "discard 1", "cleanup 1",
                "check 2", "mount 2", "verify 2", "work 2", "commit 2",
                "finish"),
            _runner.CommandLines);
        Assert.True(result.Completed);
        Assert.False(result.Success);
        Assert.Equal(ExecutionErrorCodes.CompletedWithErrors, result.ErrorCode);
        Assert.Equal("workspace", result.ResumeStepId);
        Assert.Equal(
            ["workspace", "mount#1", "work#1", "unmount#1", "mount#2", "work#2", "unmount#2", "finish"],
            result.Steps.Select(s => s.StepId));
        Assert.Equal(
            [
                StepOutcome.Succeeded, StepOutcome.Failed, StepOutcome.NotRun, StepOutcome.NotRun,
                StepOutcome.Succeeded, StepOutcome.Succeeded, StepOutcome.Succeeded, StepOutcome.Succeeded,
            ],
            result.Steps.Select(s => s.Outcome));
        Assert.Contains("Portée « image#1 » non ouverte : 2 étapes non exécutées (work#1, unmount#1).", _observer.Warnings);
        Assert.DoesNotContain(_observer.Warnings, w => w.Contains("Portées encore ouvertes", StringComparison.Ordinal));
        Assert.Contains("done work#1 NotRun", _observer.Events);
        Assert.DoesNotContain(_observer.Events, e => e.StartsWith("start work#1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Continuing_after_a_failed_unmount_discards_the_image_before_the_next_one()
    {
        _runner.On("commit 1", FakeProcessRunner.Exit(5));

        var result = await Execute(TwoImages(), new ExecutionOptions { ContinueOnError = true });

        Assert.Equal(
            Lines(
                "prepare",
                "check 1", "mount 1", "verify 1", "work 1", "commit 1", "discard 1", "cleanup 1",
                "check 2", "mount 2", "verify 2", "work 2", "commit 2",
                "finish"),
            _runner.CommandLines);
        Assert.True(result.Completed);
        Assert.Equal("unmount#1", result.FailedStepId);
        Assert.DoesNotContain(_observer.Warnings, w => w.Contains("non ouverte", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Continuing_after_a_failed_outer_scope_skips_the_inner_ones_and_undoes_them()
    {
        _runner.On("prepare", FakeProcessRunner.Exit(5));
        var plan = TwoImages();
        plan.Steps.Add(Step("after", Run("after")));

        var result = await Execute(plan, new ExecutionOptions { ContinueOnError = true });

        Assert.Equal(Lines("prepare", "clean workspace", "after"), _runner.CommandLines);
        Assert.Equal(7, result.Steps.Count(s => s.Outcome == StepOutcome.NotRun));

        // Fermeture de la portée externe en échec alors qu'une portée interne est restée ouverte : les deux sont annulées.
        _runner.Requests.Clear();
        var unbalanced = Plan(
            Open("outer", "a", [Run("open a")], Run("undo a")),
            Open("inner", "b", [Run("open b")], Run("undo b")),
            Close("close", "a", Run("prepare close")),
            Step("after", Run("after")));

        var second = await Execute(unbalanced, new ExecutionOptions { ContinueOnError = true });

        Assert.Equal(Lines("open a", "open b", "prepare close", "undo b", "undo a", "after"), _runner.CommandLines);
        Assert.True(second.Completed);
    }

    [Fact]
    public async Task Optional_opening_step_without_closing_step_ends_the_plan_after_its_rollback()
    {
        _runner.On("open", FakeProcessRunner.Exit(5));
        var plan = Plan(
            new PlanStep { Id = "open", Title = "Ouvrir", Actions = [Run("open")], OpensScope = new ScopeOpen("image", [Run("undo")]), OnFailure = FailurePolicy.Continue },
            Step("work", Run("work")));

        var result = await Execute(plan);

        Assert.Equal(Lines("open", "undo"), _runner.CommandLines);
        Assert.True(result.Completed);
        Assert.Equal([StepOutcome.Failed, StepOutcome.NotRun], result.Steps.Select(s => s.Outcome));
    }

    [Fact]
    public async Task Abandoned_scope_is_not_rolled_back_again_when_the_plan_stops_later()
    {
        _runner.On("mount 1", FakeProcessRunner.Exit(5));
        using var cts = new CancellationTokenSource();
        _runner.OnAsync(r => r.Arguments == "work 2", async (_, _, token) =>
        {
            await cts.CancelAsync();
            token.ThrowIfCancellationRequested();
            return FakeProcessRunner.Ok();
        });

        var result = await Execute(TwoImages(), new ExecutionOptions { ContinueOnError = true }, cts.Token);

        Assert.True(result.Cancelled);
        Assert.Single(_runner.CommandLines, "tool.exe discard 1");
        Assert.Equal(
            Lines("discard 2", "cleanup 2", "clean workspace"),
            _runner.CommandLines.TakeLast(3));
    }

    [Fact]
    public void Last_step_of_a_scope_is_its_closing_step()
    {
        var steps = TwoImages().Steps;

        Assert.Equal(7, PlanScopes.LastStepOf(steps, 0));
        Assert.Equal(3, PlanScopes.LastStepOf(steps, 1));
        Assert.Equal(6, PlanScopes.LastStepOf(steps, 4));
        Assert.Throws<ArgumentException>(() => PlanScopes.LastStepOf(steps, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => PlanScopes.LastStepOf(steps, 8));

        // Identifiant réutilisé par une portée imbriquée, puis portée jamais fermée.
        List<PlanStep> reused = [Open("a", "x", []), Open("b", "x", []), Close("c", "x"), Close("d", "x"), Open("e", "x", []), Step("f")];
        Assert.Equal(3, PlanScopes.LastStepOf(reused, 0));
        Assert.Equal(2, PlanScopes.LastStepOf(reused, 1));
        Assert.Equal(5, PlanScopes.LastStepOf(reused, 4));
    }
}
