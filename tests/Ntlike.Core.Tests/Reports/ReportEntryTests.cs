using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Execution;
using static Ntlike.Core.Tests.Execution.TestPlans;

namespace Ntlike.Core.Tests.Reports;

/// <summary>Lignes que les étapes donnent au rapport de construction.</summary>
public sealed class ReportEntryTests
{
    private readonly FakeProcessRunner _runner = new();
    private readonly FakeDismService _dism = new();

    [Fact]
    public void A_line_is_read_back()
    {
        var entry = new ReportEntry(ReportSections.Protections, ReportStatus.Kept, "Écran « été »") { Detail = "Windows Update" };

        Assert.Equal(entry, ReportEntry.TryParse(entry.ToLine()));
        Assert.Contains("\"status\":\"kept\"", entry.ToLine());
        Assert.Contains("été", entry.ToLine());
    }

    [Theory]
    [InlineData("Bonjour")]
    [InlineData("##ntlike report ")]
    [InlineData("##ntlike report {")]
    [InlineData("##ntlike report {\"section\":\"updates\"}")]
    [InlineData("##ntlike report {\"section\":\"\",\"status\":\"done\",\"name\":\"x\"}")]
    [InlineData("##ntlike report {\"section\":\"updates\",\"status\":\"inconnu\",\"name\":\"x\"}")]
    public void Another_line_is_left_alone(string line) => Assert.Null(ReportEntry.TryParse(line));

    [Fact]
    public async Task An_action_and_a_script_give_lines_without_secrets()
    {
        var hosted = new Contributing(new ReportEntry(ReportSections.SecureBoot, ReportStatus.Changed, "db avec secret-42") { Detail = "secret-42" });
        _runner.On("tool.exe", FakeProcessRunner.Ok(new ReportEntry("protections", ReportStatus.Kept, "Windows Update").ToLine() + "\nautre ligne"));
        var step = new PlanStep { Id = "a", Title = "A", TargetLabel = "install.wim #1", Actions = [hosted, Run("x")] };

        var result = await Execute(Plan(step), new ExecutionOptions { SensitiveValues = ["secret-42"] });

        Assert.Equal(
            [
                new ReportEntry("secureBoot", ReportStatus.Changed, "db avec ********") { Detail = "********", Image = "install.wim #1", StepId = "a" },
                new ReportEntry("protections", ReportStatus.Kept, "Windows Update") { Image = "install.wim #1", StepId = "a" },
            ],
            result.Steps[0].Report);
    }

    [Fact]
    public async Task Planned_lines_follow_the_outcome_of_the_step()
    {
        _runner.On("refus", FakeProcessRunner.Exit(5));
        var entry = new ReportEntry(ReportSections.Updates, ReportStatus.Added, "KB5000001");
        PlanStep With(string id, string arguments) => new() { Id = id, Title = id, Actions = [Run(arguments)], Report = [entry] };

        var result = await Execute(Plan(With("a", "ok"), With("b", "refus"), With("c", "ok")));

        Assert.Equal([ReportStatus.Added, ReportStatus.Failed, ReportStatus.NotRun], result.Steps.Select(s => Assert.Single(s.Report).Status));
        Assert.Contains("code de sortie 5", result.Steps[1].Report[0].Detail);
    }

    [Fact]
    public async Task Removals_say_what_was_removed_refused_and_missing()
    {
        _dism.Appx.Add(new AppxPackageInfo { DisplayName = "Microsoft.BingNews", PackageName = "Microsoft.BingNews_1_x64" });
        _dism.Appx.Add(new AppxPackageInfo { DisplayName = "Microsoft.Refusée", PackageName = "Microsoft.Refusée_1_x64" });
        _runner.On("Refusée", FakeProcessRunner.Exit(unchecked((int)0x800F0825), "Error: 0x800f0825"));
        var action = new RemoveProvisionedAppxAction(@"C:\Mount", ["Microsoft.*", "Absente*", "!Gardée"]);

        var result = await Execute(Plan(Step("appx", action)));

        var report = result.Steps[0].Report;
        Assert.Equal(
            [(ReportStatus.NotFound, "Absente*"), (ReportStatus.Removed, "Microsoft.BingNews"), (ReportStatus.Refused, "Microsoft.Refusée")],
            report.Select(e => (e.Status, e.Name)));
        Assert.All(report, e => Assert.Equal(ReportSections.Components, e.Section));
        Assert.Contains("0x800F0825", report[2].Detail);
        Assert.DoesNotContain("Supprimer l'application", report[2].Detail);
    }

    [Fact]
    public void Sections_have_an_order_and_a_title()
    {
        Assert.Equal("Protections", ReportSections.Title("protections"));
        Assert.Equal("autre", ReportSections.Title("autre"));
        Assert.True(ReportSections.Order("components") < ReportSections.Order("autre"));
    }

    private Task<ExecutionResult> Execute(BuildPlan plan, ExecutionOptions? options = null) =>
        new PlanExecutor(_runner, new InMemoryFileSystem(), _dism).ExecuteAsync(plan, options);

    private sealed record Contributing(ReportEntry Entry) : HostedAction
    {
        public override string Summary => "Contribuer";

        public override IReadOnlyList<string> Details => [];

        public override string? Command => null;

        public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
        {
            context.Contribute(Entry);
            return Task.CompletedTask;
        }
    }
}
