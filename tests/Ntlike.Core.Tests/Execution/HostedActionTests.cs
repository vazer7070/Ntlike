using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.Execution.ScriptRuntime;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Opérations réalisées par NTLike lui-même (<see cref="HostedAction"/>) : exécution, secrets et script exporté.</summary>
public sealed class HostedActionTests
{
    [Fact]
    public async Task Executor_gives_the_action_its_services_and_masks_its_texts()
    {
        var observer = new RecordingObserver();
        var service = new Service();
        var action = new Hosted((context, _) =>
        {
            Assert.Same(service, context.GetService<Service>());
            Assert.Null(context.GetService<Version>());
            context.Report("Envoi avec secret-42");
            context.ReportProgress(150);
            context.Warn("Réserve secret-42");
            return Task.CompletedTask;
        });

        var result = await Executor(service).ExecuteAsync(Plan(action), new ExecutionOptions { SensitiveValues = ["secret-42"] }, observer);

        Assert.True(result.Success, result.Error);
        var step = Assert.Single(result.Steps);
        Assert.Equal(StepOutcome.SucceededWithWarnings, step.Outcome);
        Assert.DoesNotContain("secret-42", string.Join('\n', observer.Outputs.Concat(step.Warnings)));
        Assert.Contains(observer.Outputs, o => o.StartsWith("Envoi avec ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failure_shows_the_message_of_the_action()
    {
        var result = await Executor().ExecuteAsync(Plan(new Hosted((_, _) => throw new InvalidOperationException("Serveur injoignable."))));

        Assert.False(result.Success);
        Assert.Contains("Publier : Serveur injoignable.", Assert.Single(result.Steps).Error);
        Assert.Equal(StepOutcome.Succeeded, result.Checks!.Outcome);
    }

    [Fact]
    public async Task Cancellation_ends_the_action()
    {
        using var source = new CancellationTokenSource();
        var action = new Hosted(async (_, token) =>
        {
            await source.CancelAsync();
            token.ThrowIfCancellationRequested();
        });

        var result = await Executor().ExecuteAsync(Plan(action), cancellationToken: source.Token);

        Assert.True(result.Cancelled);
    }

    [Fact]
    public async Task Every_check_runs_before_the_first_step_and_every_problem_is_reported()
    {
        var observer = new RecordingObserver();
        var runner = new FakeProcessRunner();
        var ran = false;
        Hosted Checked(Action<IHostedActionContext> check) => new((_, _) => { ran = true; return Task.CompletedTask; }) { Check = check };
        var plan = TestPlans.Plan(
            TestPlans.Step("a", TestPlans.Run("un")),
            TestPlans.Step("b", Checked(c => { c.Fail("Serveur A refusé (secret-42)."); c.Fail("Droit manquant."); c.Warn("Réserve."); })),
            TestPlans.Step("c", Checked(_ => throw new InvalidOperationException("Serveur C injoignable.")), Checked(c => c.Fail("Droit manquant."))));

        var result = await new PlanExecutor(runner, new InMemoryFileSystem(), new FakeDismService())
            .ExecuteAsync(plan, new ExecutionOptions { SensitiveValues = ["secret-42"] }, observer);

        Assert.False(ran);
        Assert.Empty(runner.CommandLines);
        Assert.Equal(ExecutionErrorCodes.ChecksFailed, result.ErrorCode);
        Assert.Equal(["Serveur A refusé (********).", "Droit manquant.", "Serveur C injoignable."], result.Checks!.Error!.ReplaceLineEndings("\n").Split('\n'));
        Assert.Equal(["Réserve."], result.Warnings);
        Assert.Equal("a", result.ResumeStepId);
        Assert.All(result.Steps, s => Assert.Equal(StepOutcome.NotRun, s.Outcome));
        Assert.Equal(["start checks 0/3", "action checks Hosted", "action checks Hosted", "action checks Hosted", "done checks Failed", "done a NotRun", "done b NotRun", "done c NotRun"], observer.Events);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Problem_is_a_warning_when_the_run_is_forced(bool allowErrors, bool continueOnError)
    {
        var ran = false;
        var action = new Hosted((_, _) => { ran = true; return Task.CompletedTask; }) { Check = c => c.Fail("Droit manquant.") };

        var result = await Executor().ExecuteAsync(Plan(action), new ExecutionOptions { AllowPlanWithErrors = allowErrors, ContinueOnError = continueOnError });

        Assert.True(result.Success, result.Error);
        Assert.True(ran);
        Assert.Equal(StepOutcome.SucceededWithWarnings, result.Checks!.Outcome);
        Assert.Equal(["Droit manquant."], result.Warnings);
    }

    [Fact]
    public async Task Simulation_and_skipped_steps_check_nothing()
    {
        var checks = 0;
        var plan = TestPlans.Plan(TestPlans.Step("a", new Hosted((_, _) => Task.CompletedTask) { Check = _ => checks++ }), TestPlans.Step("b", new MessageAction("ok")));

        Assert.Null((await Executor().ExecuteAsync(plan, new ExecutionOptions { WhatIf = true })).Checks);
        Assert.Null((await Executor().ExecuteAsync(plan, new ExecutionOptions { StartAtStepId = "b" })).Checks);
        Assert.Equal(0, checks);
    }

    [Fact]
    public async Task Failed_check_leaves_a_mounted_image_as_it_is()
    {
        var runner = new FakeProcessRunner();
        var plan = TestPlans.Plan(
            TestPlans.Open("mount", "install#1", [TestPlans.Run("monter")], TestPlans.Run("annuler")),
            TestPlans.Step("b", new Hosted((_, _) => Task.CompletedTask) { Check = c => c.Fail("Droit manquant.") }),
            new PlanStep { Id = "unmount", Title = "Fermer", ClosesScope = new ScopeClose("install#1") });

        var result = await new PlanExecutor(runner, new InMemoryFileSystem(), new FakeDismService())
            .ExecuteAsync(plan, new ExecutionOptions { StartAtStepId = "b", ResumeInOpenScopes = true });

        Assert.Equal(ExecutionErrorCodes.ChecksFailed, result.ErrorCode);
        Assert.Equal("b", result.ResumeStepId);
        Assert.Empty(runner.CommandLines);
        Assert.Equal([StepOutcome.Skipped, StepOutcome.NotRun, StepOutcome.NotRun], result.Steps.Select(s => s.Outcome));
    }

    [Fact]
    public async Task Cancelled_check_ends_the_run()
    {
        using var source = new CancellationTokenSource();
        var result = await Executor().ExecuteAsync(Plan(new Hosted((_, _) => Task.CompletedTask) { Check = _ => source.Cancel() }), cancellationToken: source.Token);

        Assert.True(result.Cancelled);
        Assert.Equal(ExecutionErrorCodes.Cancelled, result.ErrorCode);
        Assert.Equal(StepOutcome.Cancelled, result.Checks!.Outcome);
    }

    [Theory]
    [InlineData(20, null)]
    [InlineData(10, @"Espace libre sur C:\ : 10 Go, environ 12,5 Go nécessaires.")]
    public async Task Missing_space_is_only_a_warning(int free, string? expected)
    {
        const long Gigabyte = 1L << 30;
        var files = new InMemoryFileSystem { FreeBytes = free * Gigabyte };
        PlanStep Step(string id, string path, long bytes) => new() { Id = id, Title = id, DiskSpace = [new DiskSpaceNeed(path, bytes)], Actions = [new MessageAction("ok")] };
        var plan = TestPlans.Plan(Step("a", @"C:\NTLike\Media", 5 * Gigabyte), Step("b", @"c:\Images\x.vhdx", 15 * Gigabyte / 2), Step("c", @"D:\x.iso", Gigabyte));

        var result = await new PlanExecutor(new FakeProcessRunner(), files, new FakeDismService()).ExecuteAsync(plan);

        Assert.True(result.Success, result.Error);
        Assert.Equal(expected is null ? [] : [expected], result.Warnings);
        Assert.Equal(expected is null, result.Checks is null);
    }

    [Fact]
    public void Build_estimates_the_space_of_its_steps()
    {
        var preset = new Ntlike.Core.Presets.Preset { Name = "Poste" };
        preset.Output.CreateIso = true;
        preset.Output.VirtualDisk.Enabled = true;
        preset.Output.VirtualDisk.SizeGb = 8;
        var plan = new PlanBuilder().Build(preset, TestContexts.IsoRequest(1, 2));

        Assert.Equal(
            ["media.extract", "mount", "iso.create", "virtual-disk"],
            plan.Steps.Where(s => s.DiskSpace.Count > 0).Select(s => s.Id.Split(':')[1]).Where(n => n != "install.export"));
        Assert.Equal(8L << 30, plan.Steps.Single(s => s.Id.Contains("virtual-disk", StringComparison.Ordinal)).DiskSpace[0].Bytes);
        Assert.All(plan.Steps.SelectMany(s => s.DiskSpace), n => Assert.Matches(@"^[A-Z]:\\", n.Path));
    }

    [Fact]
    public void Script_asks_for_ntlike_only_when_an_action_needs_it()
    {
        var without = new PowerShellScriptExporter().Export(TestPlans.Plan(TestPlans.Step("s", new MessageAction("ok"))));
        Assert.DoesNotContain("[string]$NtlikePath", without);

        var with = new PowerShellScriptExporter().Export(Plan(new Hosted((_, _) => Task.CompletedTask)));
        Assert.Contains("[string]$NtlikePath", with);
        Assert.Contains(@"[string]$PresetPath = 'C:\Presets\poste d''essai.ntlike.json'", with);
        Assert.Contains("Invoke-NtlHosted -Command 'fog publish' -Description 'Publier'", with);
        Assert.DoesNotContain("'Publier' -NoConfirmation", with);
        ScriptChecks.AssertPowerShell51(with);
    }

    [Fact]
    public void Script_runs_ntlike_with_the_preset()
    {
        if (!Available() || OperatingSystem.IsWindows())
        {
            return;
        }

        using var directory = new TempDirectory();
        var tool = directory.Combine("ntlike.exe");
        var received = directory.Combine("arguments.txt");
        File.WriteAllText(tool, $"#!/bin/sh\nfor a in \"$@\"; do echo \"$a\" >> '{received}'; done\n");
        File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var plan = Plan(new Hosted((_, _) => Task.CompletedTask));

        // Sans -NtlikePath : ntlike.exe du dossier du script.
        var found = Export(plan, directory);
        Assert.True(found.ExitCode == 0, found.ToString());
        Assert.Equal(["fog", "publish", @"C:\Presets\poste d'essai.ntlike.json", "--workspace", plan.Layout.Root, "--yes"], File.ReadAllLines(received));

        File.Move(tool, directory.Combine("autre.exe"));
        var missing = Export(plan, directory);
        Assert.True(missing.ExitCode == 1, missing.ToString());
        Assert.Contains("ntlike.exe introuvable", missing.Output);

        File.Delete(received);
        var given = Export(plan, directory, arguments: ["-NtlikePath", directory.Combine("autre.exe"), "-PresetPath", "autre.json"]);
        Assert.True(given.ExitCode == 0, given.ToString());
        Assert.Equal(["fog", "publish", "autre.json", "--workspace", plan.Layout.Root, "--yes"], File.ReadAllLines(received));

        // Action sans confirmation : pas de « --yes ».
        File.Delete(received);
        var quiet = Export(Plan(new Hosted((_, _) => Task.CompletedTask) { Confirm = false }), directory, arguments: ["-NtlikePath", directory.Combine("autre.exe")]);
        Assert.True(quiet.ExitCode == 0, quiet.ToString());
        Assert.DoesNotContain("--yes", File.ReadAllLines(received));

        // Échec toléré : ntlike.exe absent ou en échec n'est qu'un avertissement.
        var tolerant = Plan(new Hosted((_, _) => Task.CompletedTask) { Tolerant = true });
        var absent = Export(tolerant, directory);
        Assert.True(absent.ExitCode == 0, absent.ToString());
        Assert.Contains("ntlike.exe introuvable", absent.Output);
        File.WriteAllText(directory.Combine("refus.exe"), "#!/bin/sh\nexit 10\n");
        File.SetUnixFileMode(directory.Combine("refus.exe"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Assert.Equal(0, Export(tolerant, directory, arguments: ["-NtlikePath", directory.Combine("refus.exe")]).ExitCode);

        // Options propres à l'action.
        File.Delete(received);
        var options = Export(Plan(new Hosted((_, _) => Task.CompletedTask) { Options = @"--dir ""C:\Mes logiciels\l'outil""" }), directory, arguments: ["-NtlikePath", directory.Combine("autre.exe")]);
        Assert.True(options.ExitCode == 0, options.ToString());
        Assert.Equal(["fog", "publish", "--dir", @"C:\Mes logiciels\l'outil"], File.ReadAllLines(received).Take(4));
    }

    private static PlanExecutor Executor(Service? service = null) =>
        new(new FakeProcessRunner(), new InMemoryFileSystem(), new FakeDismService(), services: service);

    private static BuildPlan Plan(HostedAction action)
    {
        var plan = TestPlans.Plan(TestPlans.Step("s", action));
        return new BuildPlan { Title = plan.Title, PresetFile = @"C:\Presets\poste d'essai.ntlike.json", Layout = plan.Layout, CreatedAt = plan.CreatedAt, Steps = plan.Steps };
    }

    private sealed class Service : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(Service) ? this : null;
    }

    private sealed record Hosted(Func<IHostedActionContext, CancellationToken, Task> Body) : HostedAction
    {
        public override string Summary => "Publier";

        public override IReadOnlyList<string> Details => ["Serveur : fog.exemple.local"];

        public override string Command => "fog publish";

        public string? Options { get; init; }

        public bool Confirm { get; init; } = true;

        public bool Tolerant { get; init; }

        public override bool AllowFailure => Tolerant;

        public override string? CommandOptions => Options;

        public override bool AsksConfirmation => Confirm;

        public Action<IHostedActionContext>? Check { get; init; }

        public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken) => Body(context, cancellationToken);

        public override Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken)
        {
            Check?.Invoke(context);
            return Task.CompletedTask;
        }
    }
}
