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
    public void Script_asks_for_ntlike_only_when_an_action_needs_it()
    {
        var without = new PowerShellScriptExporter().Export(TestPlans.Plan(TestPlans.Step("s", new MessageAction("ok"))));
        Assert.DoesNotContain("[string]$NtlikePath", without);

        var with = new PowerShellScriptExporter().Export(Plan(new Hosted((_, _) => Task.CompletedTask)));
        Assert.Contains("[string]$NtlikePath", with);
        Assert.Contains(@"[string]$PresetPath = 'C:\Presets\poste d''essai.ntlike.json'", with);
        Assert.Contains("Invoke-NtlHosted -Command 'fog publish' -Description 'Publier'", with);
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
        Assert.Equal(["fog", "publish", @"C:\Presets\poste d'essai.ntlike.json", "--yes", "--workspace", plan.Layout.Root], File.ReadAllLines(received));

        File.Move(tool, directory.Combine("autre.exe"));
        var missing = Export(plan, directory);
        Assert.True(missing.ExitCode == 1, missing.ToString());
        Assert.Contains("ntlike.exe introuvable", missing.Output);

        File.Delete(received);
        var given = Export(plan, directory, arguments: ["-NtlikePath", directory.Combine("autre.exe"), "-PresetPath", "autre.json"]);
        Assert.True(given.ExitCode == 0, given.ToString());
        Assert.Equal(["fog", "publish", "autre.json", "--yes", "--workspace", plan.Layout.Root], File.ReadAllLines(received));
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

        public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken) => Body(context, cancellationToken);
    }
}
