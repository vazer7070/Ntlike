using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.Dism;
using static Ntlike.Core.Tests.Execution.ScriptRuntime;
using static Ntlike.Core.Tests.Execution.TestPlans;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Étape refaite une fois après un arrêt brutal ou un manque de mémoire, et processeurs laissés aux programmes.</summary>
public sealed class RestartOnCrashTests
{
    private const int Crash = unchecked((int)0xC0000005);
    private readonly FakeProcessRunner _runner = new();
    private readonly RecordingObserver _observer = new();

    private Task<ExecutionResult> Execute(bool restart, int? processors = null) =>
        new PlanExecutor(_runner, new InMemoryFileSystem(), new FakeDismService()).ExecuteAsync(
            Plan(
                new PlanStep
                {
                    Id = "export",
                    Title = "Compression",
                    RestartOnCrash = restart,
                    Actions = [new RunProcessAction("tool.exe", "efface"), new RunProcessAction("dism.exe", "un") { OutputKind = ProcessOutputKind.Dism }, new RunProcessAction("dism.exe", "deux") { OutputKind = ProcessOutputKind.Dism }],
                },
                Step("after", new RunProcessAction("tool.exe", "suite"))),
            new ExecutionOptions { Processors = processors },
            _observer);

    private static int Half(int count) => Math.Max(1, count / 2);

    [Theory]
    [InlineData(Crash, "")]
    [InlineData(1, "Error: 14")]
    [InlineData(1, "Error: 0x8007000e")]
    public async Task Step_is_done_again_from_its_first_action_with_half_the_processors(int code, string output)
    {
        _runner.On("dism.exe deux", FakeProcessRunner.Exit(code, output), FakeProcessRunner.Ok());

        var result = await Execute(restart: true);

        Assert.True(result.Success);
        Assert.Equal(["tool.exe efface", "dism.exe un", "dism.exe deux", "tool.exe efface", "dism.exe un", "dism.exe deux", "tool.exe suite"], _runner.CommandLines);
        int? half = Half(Environment.ProcessorCount);
        Assert.Equal([null, null, null, half, half, half, null], _runner.Requests.Select(r => r.Processors));
        Assert.Equal(StepOutcome.SucceededWithWarnings, result.Steps[0].Outcome);
        Assert.StartsWith($"Étape recommencée avec {half} processeur", Assert.Single(result.Steps[0].Warnings), StringComparison.Ordinal);
    }

    /// <summary>Un programme lancé par une opération de NTLike (capture FOG, extraction d'une mise à jour) a les mêmes processeurs que l'étape.</summary>
    [Fact]
    public async Task Programs_of_an_operation_get_the_processors_of_the_step()
    {
        await new PlanExecutor(_runner, new InMemoryFileSystem(), new FakeDismService()).ExecuteAsync(
            Plan(Step("capture", new Launches("un.exe"), new Launches("deux.exe", 1))),
            new ExecutionOptions { Processors = 3 },
            _observer);

        Assert.Equal(["un.exe", "deux.exe"], _runner.Requests.Select(r => r.FileName));
        Assert.Equal([3, 1], _runner.Requests.Select(r => r.Processors));
    }

    private sealed record Launches(string FileName, int? Processors = null) : HostedAction
    {
        public override string Summary => FileName;

        public override IReadOnlyList<string> Details => [FileName];

        public override string? Command => null;

        public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken) =>
            context.Processes.RunAsync(new ProcessRequest(FileName, string.Empty) { Processors = Processors }, null, cancellationToken);
    }

    /// <summary>Lit une liste de DISM, comme un inventaire.</summary>
    private sealed record Reads : HostedAction
    {
        public override string Summary => "Lecture";

        public override IReadOnlyList<string> Details => [];

        public override string? Command => null;

        public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken) =>
            context.GetService<IDismService>()!.GetMountedImagesAsync(cancellationToken);
    }

    /// <summary>Le service de l'ordinateur n'a ni le journal, ni le dossier temporaire, ni les processeurs de la construction.</summary>
    [Fact]
    public async Task Readings_of_dism_use_the_service_of_the_build()
    {
        var computer = new FakeDismRunner();
        var services = new Services(new DismService(computer));
        var build = new DismService(_runner, "dism.exe", new DismServiceOptions { LogPath = @"W:\Logs\dism.log" });

        var result = await new PlanExecutor(_runner, new InMemoryFileSystem(), build, services: services).ExecuteAsync(Plan(Step("lecture", new Reads())), new ExecutionOptions { Processors = 2 });

        Assert.True(result.Success, result.Error);
        var request = Assert.Single(_runner.Requests);
        Assert.Equal(2, request.Processors);
        Assert.Contains(@"/LogPath:""W:\Logs\dism.log""", request.Arguments, StringComparison.Ordinal);
        Assert.Empty(computer.Requests);
    }

    private sealed class Services(IDismService dism) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IDismService) ? dism : null;
    }

    [Fact]
    public async Task Second_crash_is_a_failure()
    {
        _runner.On("dism.exe un", FakeProcessRunner.Exit(Crash));

        var result = await Execute(restart: true, processors: 1);

        Assert.False(result.Success);
        Assert.Equal(["tool.exe efface", "dism.exe un", "tool.exe efface", "dism.exe un"], _runner.CommandLines);
        Assert.All(_runner.Requests, r => Assert.Equal(1, r.Processors));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, unchecked((int)0xC142011D))]
    [InlineData(true, unchecked((int)0xC000013A))]
    [InlineData(false, Crash)]
    public async Task Other_failures_and_other_steps_are_not_done_again(bool restart, int code)
    {
        _runner.On("dism.exe un", FakeProcessRunner.Exit(code));

        Assert.False((await Execute(restart)).Success);
        Assert.Equal(["tool.exe efface", "dism.exe un"], _runner.CommandLines);
    }

    [Theory]
    [InlineData(0xC0000005, true)]
    [InlineData(0xC0000374, true)]
    [InlineData(0x8007000E, true)]
    [InlineData(1455u, true)]
    [InlineData(0xC000013A, false)]
    [InlineData(0xC1420127, false)]
    [InlineData(0x800F081F, false)]
    [InlineData(112u, false)]
    public void Crash_or_lack_of_memory(uint code, bool expected) => Assert.Equal(expected, DismErrors.IsCrash(code));

    /// <summary>Le programme et ceux qu'il lance : <c>nproc</c> et PowerShell comptent les processeurs permis.</summary>
    [Fact]
    public async Task Program_gets_only_the_processors_left_to_it()
    {
        if (Environment.ProcessorCount < 2 || OperatingSystem.IsMacOS())
        {
            return;
        }

        var request = OperatingSystem.IsWindows()
            ? new ProcessRequest("cmd.exe", "/d /c \"ping -n 2 127.0.0.1 >nul & powershell -NoProfile -Command \"[Convert]::ToString([long](Get-Process -Id $PID).ProcessorAffinity, 2).Replace('0', '').Length\"\"")
            : new ProcessRequest("/bin/sh", "-c \"sleep 1; nproc\"");
        var runner = new ProcessRunner();

        Assert.Equal("1", (await runner.RunAsync(request with { Processors = 1 })).StandardOutput.Trim());
        Assert.NotEqual("1", (await runner.RunAsync(request)).StandardOutput.Trim());
    }

    [Fact]
    public void Exported_script_does_the_step_again_too()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var order = directory.Combine("ordre.log");
        BuildPlan Of(bool restart) => Plan(new PlanStep
        {
            Id = "export",
            Title = "Compression",
            RestartOnCrash = restart,
            Actions =
            [
                new RunProcessAction(Shell, $"-c \"nproc >> '{order}'\""),
                new RunProcessAction(Shell, $"-c \"if [ -e '{order}.vu' ]; then exit 0; fi; touch '{order}.vu'; echo 'Error: 14'; exit 14\"") { OutputKind = ProcessOutputKind.Dism },
            ],
        });

        var failed = Export(Of(restart: false), directory);
        Assert.True(failed.ExitCode == 1, failed.ToString());

        File.Delete(order);
        File.Delete(order + ".vu");
        var run = Export(Of(restart: true), directory);

        Assert.True(run.ExitCode == 0, run.ToString());
        var counts = File.ReadAllLines(order).Select(int.Parse).ToList();
        Assert.Equal(2, counts.Count);

        // Sous Linux, l'affinité est celle d'un fil : les programmes lancés n'en héritent qu'avec Windows.
        Assert.Contains($"Étape recommencée avec {Half(Environment.ProcessorCount)} processeur(s)", run.Output, StringComparison.Ordinal);
    }
}
