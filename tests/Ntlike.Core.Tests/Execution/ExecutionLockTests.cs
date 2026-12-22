using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using static Ntlike.Core.Tests.Execution.ScriptRuntime;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Une seule construction à la fois sur un ordinateur (<see cref="ExecutionOptions.LockFile"/>).</summary>
public sealed class ExecutionLockTests : IDisposable
{
    private readonly TempDirectory _directory = new("ntlike-verrou-");
    private readonly FakeProcessRunner _runner = new();
    private readonly PhysicalFileSystem _files = new();

    public void Dispose() => _directory.Dispose();

    private string LockFile => _directory.Combine("NTLike", "construction.lock");

    private Task<ExecutionResult> Execute(ExecutionOptions options) =>
        new PlanExecutor(_runner, _files, new FakeDismService()).ExecuteAsync(TestPlans.Plan(TestPlans.Step("travail", TestPlans.Run("travail"))), options);

    [Fact]
    public void Lock_is_exclusive_and_leaves_no_file()
    {
        using (var held = _files.TryLock(LockFile))
        {
            Assert.NotNull(held);
            Assert.Null(_files.TryLock(LockFile));
        }

        Assert.False(File.Exists(LockFile));
        using var again = _files.TryLock(LockFile);
        Assert.NotNull(again);
    }

    [Fact]
    public async Task Second_build_is_refused_while_the_first_one_runs()
    {
        using (_files.TryLock(LockFile))
        {
            var refused = await Execute(new ExecutionOptions { LockFile = LockFile });

            Assert.False(refused.Success);
            Assert.Equal(ExecutionErrorCodes.AlreadyRunning, refused.ErrorCode);
            Assert.Equal("Une autre construction est en cours sur cet ordinateur.", refused.Error);
            Assert.All(refused.Steps, step => Assert.Equal(StepOutcome.NotRun, step.Outcome));
            Assert.Empty(_runner.Requests);
            Assert.True((await Execute(new ExecutionOptions { LockFile = LockFile, WhatIf = true })).Success);
        }

        // Verrou pris pendant l'exécution, puis rendu.
        IDisposable? during = Stream.Null;
        _runner.OnAsync(_ => true, (_, _, _) =>
        {
            during = _files.TryLock(LockFile);
            return Task.FromResult(FakeProcessRunner.Ok());
        });
        Assert.True((await Execute(new ExecutionOptions { LockFile = LockFile })).Success);
        Assert.Null(during);
        Assert.True((await Execute(new ExecutionOptions { LockFile = LockFile })).Success);
    }

    [Fact]
    public async Task Unavailable_lock_does_not_prevent_the_build()
    {
        // Le dossier du verrou ne peut pas être créé : un fichier porte son nom.
        File.WriteAllText(_directory.Combine("fichier"), string.Empty);

        var result = await Execute(new ExecutionOptions { LockFile = _directory.Combine("fichier", "construction.lock") });

        Assert.True(result.Success, result.Error);
    }

    [Fact]
    public void Exported_script_shares_the_lock_of_the_computer()
    {
        if (!Available())
        {
            return;
        }

        var target = _directory.Combine("fait.txt");
        var plan = TestPlans.Plan(TestPlans.Step("travail", new WriteTextFileAction(target, "x")));
        var script = InsertBeforePlan(
            new PowerShellScriptExporter().Export(plan, new ScriptExportOptions { RequireAdministrator = false, Tools = Tools() }),
            $"$env:ProgramData = '{_directory.FullName}'");

        using (_files.TryLock(LockFile))
        {
            var refused = RunLocal(script, _directory);
            Assert.Equal(3, refused.ExitCode);
            Assert.Contains("Une autre construction est en cours sur cet ordinateur.", refused.Output, StringComparison.Ordinal);
            Assert.False(File.Exists(target));
        }

        var run = RunLocal(script, _directory);
        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.True(File.Exists(target));
        Assert.False(File.Exists(LockFile));
    }
}
