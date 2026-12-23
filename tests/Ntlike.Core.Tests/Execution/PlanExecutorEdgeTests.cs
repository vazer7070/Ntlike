using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.Execution.TestPlans;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Cas limites de l'exécuteur : refus, notifications, noms des scripts temporaires, validation du registre.</summary>
public sealed class PlanExecutorEdgeTests
{
    private readonly FakeProcessRunner _runner = new();
    private readonly InMemoryFileSystem _files = new();
    private readonly FakeDismService _dism = new();
    private readonly RecordingObserver _observer = new();

    private PlanExecutor CreateExecutor(IRegistryEditor? registry = null) =>
        new(_runner, _files, _dism, registry: registry) { DelayAsync = (_, _) => Task.CompletedTask };

    [Fact]
    public async Task Refusals_notify_no_step_and_report_every_step_as_not_run()
    {
        var withErrors = Plan(Step("a", Run("a")), Step("b", Run("b")));
        withErrors.Issues.Add(new ValidationIssue(IssueSeverity.Error, "NTL-TEST-001", "Preset invalide"));
        var scoped = Plan(Open("mount", "image", [Run("mount")], Run("rollback")), Step("work", Run("work")), Close("unmount", "image"));

        var cases = new (BuildPlan Plan, ExecutionOptions Options, string Code)[]
        {
            (withErrors, new ExecutionOptions(), ExecutionErrorCodes.PlanHasErrors),
            (scoped, new ExecutionOptions { StartAtStepId = "absent" }, ExecutionErrorCodes.ResumeStepNotFound),
            (scoped, new ExecutionOptions { StartAtStepId = "work" }, ExecutionErrorCodes.ResumeInsideScope),
        };
        foreach (var (plan, options, code) in cases)
        {
            var observer = new RecordingObserver();

            var result = await CreateExecutor().ExecuteAsync(plan, options, observer);

            Assert.Equal(code, result.ErrorCode);
            Assert.False(result.Success);
            Assert.False(result.Completed);
            Assert.Equal(plan.Steps.Select(s => s.Id), result.Steps.Select(s => s.StepId));
            Assert.All(result.Steps, s => Assert.Equal(StepOutcome.NotRun, s.Outcome));
            Assert.Empty(observer.Events);
            Assert.Empty(observer.Completed);
        }

        Assert.Empty(_runner.Requests);
    }

    [Fact]
    public async Task Journal_write_failure_is_reported_once_and_does_not_stop_the_run()
    {
        using var directory = new TempDirectory("ntlike-log-");
        var logFile = directory.Combine("execution.log");
        var executor = CreateExecutor();
        var writes = 0;
        // L'horloge est lue à chaque écriture du journal : une IOException à la troisième simule un disque plein.
        executor.Clock = () => ++writes < 3
            ? new DateTimeOffset(2026, 12, 21, 8, 30, 0, TimeSpan.Zero)
            : throw new IOException("disque plein (simulation)");
        var plan = Plan(Step("a", Run("a")), Step("b", Run("b")));

        var result = await executor.ExecuteAsync(plan, new ExecutionOptions { LogFile = logFile }, _observer);

        Assert.True(result.Success);
        Assert.Equal(["a", "b"], _runner.Requests.Select(r => r.Arguments));
        var warning = Assert.Single(_observer.Warnings);
        Assert.Equal("Écriture du journal impossible, journal désactivé (l'exécution continue) : disque plein (simulation)", warning);
        var lines = await File.ReadAllLinesAsync(logFile);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("2026-12-21 08:30:00.000 [INFO  ] Début de l'exécution", lines[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_step_is_completed_exactly_once_in_plan_order()
    {
        _runner.On("fail", FakeProcessRunner.Exit(1));
        var plan = Plan(Step("a", Run("a")), Step("b", Run("b")), Step("c", Run("fail")), Step("d", Run("d")), Step("e", Run("e")));

        var result = await CreateExecutor().ExecuteAsync(plan, new ExecutionOptions { StartAtStepId = "b" }, _observer);

        Assert.Equal(ExecutionErrorCodes.StepFailed, result.ErrorCode);
        Assert.Equal(
            [
                (Id: "a", Outcome: StepOutcome.Skipped),
                (Id: "b", Outcome: StepOutcome.Succeeded),
                (Id: "c", Outcome: StepOutcome.Failed),
                (Id: "d", Outcome: StepOutcome.NotRun),
                (Id: "e", Outcome: StepOutcome.NotRun),
            ],
            _observer.Completed.Select(r => (Id: r.StepId, r.Outcome)));
        Assert.Equal(_observer.Completed.Select(r => r.StepId), result.Steps.Select(r => r.StepId));
        Assert.Equal(["start b 2/5", "start c 3/5"], _observer.Events.Where(e => e.StartsWith("start", StringComparison.Ordinal)));
        Assert.Equal("c", result.FailedStepId);
        Assert.Equal("c", result.ResumeStepId);
    }

    [Fact]
    public async Task Temporary_scripts_get_unique_safe_names()
    {
        PlanExecutorTestsHelpers.KeepWrittenScripts(_runner, _files, out var scripts);
        var plan = Plan(
            Step("a b", new PowerShellAction("1")),
            Step("a_b", new PowerShellAction("2")),
            Step("A_B", new PowerShellAction("3")),
            Step("CON", new PowerShellAction("4")),
            Step("..", new PowerShellAction("5")),
            Step(new string('x', 120), new PowerShellAction("6")));

        var result = await CreateExecutor().ExecuteAsync(plan);

        Assert.True(result.Success);
        var paths = _runner.CommandLines.Select(c => c[(c.IndexOf("-File \"", StringComparison.Ordinal) + 7)..^1]).ToList();
        Assert.Equal(
            [
                @"C:\NTLike\Temp\Scripts\a_b.ps1",
                @"C:\NTLike\Temp\Scripts\a_b-2.ps1",
                @"C:\NTLike\Temp\Scripts\A_B-3.ps1",
                @"C:\NTLike\Temp\Scripts\_CON.ps1",
                @"C:\NTLike\Temp\Scripts\script.ps1",
                @"C:\NTLike\Temp\Scripts\" + new string('x', 80) + ".ps1",
            ],
            paths);
        Assert.Equal(new[] { "1", "2", "3", "4", "5", "6" }.Select(ScriptWarnings.Wrap), paths.Select(p => scripts[p].Content));
    }

    [Fact]
    public async Task Invalid_registry_operation_fails_the_action_before_any_change()
    {
        var registry = new InMemoryRegistryEditor();
        var action = new ApplyRegistryAction(
        [
            RegistryOperation.SetDword(@"HKLM\NTLIKE_SOFTWARE\Test", "Valide", 1),
            new RegistryOperation { Key = @"HKLM\NTLIKE_SOFTWARE\Test", Name = "Token", Data = "Secr3t" },
        ]);

        var result = await CreateExecutor(registry).ExecuteAsync(Plan(Step("registry", action)), observer: _observer);

        var step = Assert.Single(result.Steps);
        Assert.Equal(StepOutcome.Failed, step.Outcome);
        Assert.Equal(
            @"Appliquer 2 opérations de registre : opération de registre n° 2 invalide (HKLM\NTLIKE_SOFTWARE\Test\Token = ******** (DWord)) : "
            + "donnée DWORD invalide : entier décimal (de -2147483648 à 4294967295) ou hexadécimal 0x… attendu.",
            step.Error);
        Assert.Empty(registry.Applied);
    }

    [Fact]
    public async Task Unknown_registry_root_is_reported_in_french()
    {
        var action = new ApplyRegistryAction([RegistryOperation.SetDword(@"HKXX\Test", "A", 1)]);

        var result = await CreateExecutor(new InMemoryRegistryEditor()).ExecuteAsync(Plan(Step("registry", action)));

        Assert.EndsWith("racine de registre inconnue (HKLM, HKCU, HKCR, HKU ou HKCC attendue).", Assert.Single(result.Steps).Error);
    }

    [Fact]
    public async Task Dynamic_removal_reporting_3010_requires_a_reboot()
    {
        _dism.Capabilities.Add(new CapabilityInfo { Name = "App.StepsRecorder~~~~0.0.1.0", State = InstallState.Installed });
        _runner.On("/Remove-Capability", FakeProcessRunner.Exit(3010));

        var result = await CreateExecutor().ExecuteAsync(Plan(Step("caps", new RemoveCapabilitiesAction(@"C:\M", ["App.*"]))));

        Assert.True(result.Success);
        Assert.True(result.RebootRequired);
    }

    [Fact]
    public async Task Secrets_are_masked_in_observer_outputs_warnings_and_errors()
    {
        _runner.On("fuite", FakeProcessRunner.Exit(2, output: "jeton Secr3t affiché"));
        var plan = Plan(Step("a", new MessageAction("avertissement Secr3t") { Level = MessageLevel.Warning }, Run("fuite")));

        var result = await CreateExecutor().ExecuteAsync(plan, new ExecutionOptions { SensitiveValues = ["Secr3t"] }, _observer);

        Assert.DoesNotContain(_observer.Outputs.Concat(_observer.Warnings), l => l.Contains("Secr3t", StringComparison.Ordinal));
        Assert.Contains(_observer.Outputs, l => l == "jeton ******** affiché");
        Assert.DoesNotContain("Secr3t", result.Error);
        Assert.DoesNotContain("Secr3t", Assert.Single(result.Steps).Error);
    }
}
