using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Execution;

/// <summary>
/// L'ensemble des actions est fermé : chaque type concret de <see cref="PlanAction"/> doit être pris en charge par
/// l'exécuteur, la simulation, l'aperçu et l'export PowerShell. Un nouveau type sans exemple ici fait échouer le test.
/// </summary>
public sealed class PlanActionCoverageTests
{
    private const string Mount = @"C:\NTLike\Mount\Install";
    private const string Software = @"HKLM\NTLIKE_SOFTWARE";

    /// <summary>Un exemple de chaque action, sans description (le résumé est alors généré).</summary>
    private static readonly PlanAction[] Samples =
    [
        new RunProcessAction("tool.exe", "/x"),
        new PowerShellAction("Write-Output 'ok'"),
        new WriteTextFileAction(@"C:\NTLike\Temp\a.txt", "contenu"),
        new CopyAction(@"C:\src\a.txt", @"C:\NTLike\Temp\b.txt"),
        new CreateDirectoryAction(@"C:\NTLike\Temp\dossier"),
        new DeletePathAction(@"C:\src\a.txt"),
        new MessageAction("Message de test"),
        new ApplyRegistryAction([RegistryOperation.SetDword(Software + @"\Test", "A", 1)]),
        new UnhidePackagesAction(Software),
        new RemoveProvisionedAppxAction(Mount, ["*App*"]),
        new RemoveCapabilitiesAction(Mount, ["*Capacité*"]),
        new DisableFeaturesAction(Mount, ["*Fonction*"]),
        new RemovePackagesAction(Mount, ["*Paquet*"]),
        new RemoveDriversAction(Mount, ["*.inf"]),
        new SampleHostedAction(),
    ];

    public static TheoryData<string> ActionTypes => new(ConcreteTypes().Select(t => t.Name).Order(StringComparer.Ordinal));

    [Fact]
    public void Every_action_type_has_exactly_one_sample() =>
        Assert.Equal(
            ConcreteTypes().Select(t => t.FullName).Order(StringComparer.Ordinal),
            Samples.Select(s => s.GetType().FullName).Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(ActionTypes))]
    public void Preview_describes_the_action(string type)
    {
        var action = Sample(type);
        var title = PlanTextRenderer.DescribeAction(action);

        Assert.NotEqual(type, title);
        Assert.False(string.IsNullOrWhiteSpace(title));
        Assert.Equal("Titre imposé", PlanTextRenderer.DescribeAction(action with { Description = "Titre imposé" }));

        var text = PlanTextRenderer.Render(PlanOf(action));
        Assert.Contains("- " + title, text);
        Assert.All(PlanTextRenderer.DescribeActionDetails(action), d => Assert.Contains(d, text));
        // Sans détail, le titre doit se suffire à lui-même : création de dossier et message uniquement.
        Assert.Equal(action is CreateDirectoryAction or MessageAction, PlanTextRenderer.DescribeActionDetails(action).Count == 0);
    }

    [Theory]
    [MemberData(nameof(ActionTypes))]
    public async Task Simulation_describes_the_action_without_any_effect(string type)
    {
        var action = Sample(type);
        var world = new World();

        var result = await world.Execute(action, new ExecutionOptions { WhatIf = true });

        Assert.True(result.Success, result.Error);
        Assert.True(result.WhatIf);
        Assert.Equal("[Simulation] " + PlanTextRenderer.DescribeAction(action), world.Observer.Outputs[0]);
        Assert.Equal(1 + PlanTextRenderer.DescribeActionDetails(action).Count, world.Observer.Outputs.Count);
        Assert.Empty(world.Runner.Requests);
        Assert.Empty(world.Files.Operations);
        Assert.Empty(world.Dism.Calls);
        Assert.Empty(world.Registry.Applied);
    }

    [Theory]
    [MemberData(nameof(ActionTypes))]
    public async Task Executor_runs_the_action(string type)
    {
        var action = Sample(type);
        var world = new World();

        var result = await world.Execute(action);

        Assert.True(result.Success, result.Error);
        Assert.Equal(StepOutcome.Succeeded, Assert.Single(result.Steps).Outcome);
        var effects = world.Runner.Requests.Count + world.Files.Operations.Count + world.Registry.Applied.Count + world.Observer.Outputs.Count;
        Assert.True(effects > 0, "Aucun effet observable.");
    }

    [Theory]
    [MemberData(nameof(ActionTypes))]
    public void Export_writes_a_command_for_the_action(string type)
    {
        var action = Sample(type);
        var plan = PlanOf(action);

        var script = new PowerShellScriptExporter().Export(plan);

        ScriptChecks.AssertPowerShell51(script);
        Assert.DoesNotContain("non pris en charge", Body(script));
        Assert.DoesNotContain("non prise en charge", Body(script));
        Assert.Contains("# " + PlanTextRenderer.DescribeAction(action), Body(script));
        // Au moins une commande en plus du titre commenté.
        var bare = Body(new PowerShellScriptExporter().Export(plan, new ScriptExportOptions { IncludeComments = false }));
        var none = Body(new PowerShellScriptExporter().Export(PlanOf(), new ScriptExportOptions { IncludeComments = false }));
        Assert.True(bare.Split("\r\n").Length > none.Split("\r\n").Length, "Aucune commande exportée.");
    }

    private static IEnumerable<Type> ConcreteTypes() =>
        typeof(PlanAction).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(PlanAction)) && !t.IsSubclassOf(typeof(HostedAction)) && !t.IsAbstract)
            .Append(typeof(SampleHostedAction));

    private static PlanAction Sample(string type) => Samples.Single(s => s.GetType().Name == type);

    private static BuildPlan PlanOf(params PlanAction[] actions) => TestPlans.Plan(TestPlans.Step("s", actions));

    /// <summary>Partie du script propre au plan (après les fonctions communes).</summary>
    private static string Body(string script) => script[script.IndexOf("# Exécution du plan", StringComparison.Ordinal)..];

    /// <summary>Représente toutes les <see cref="HostedAction"/>, traitées de la même façon.</summary>
    private sealed record SampleHostedAction : HostedAction
    {
        public override string Summary => "Publier un exemple";

        public override IReadOnlyList<string> Details => ["Détail d'exemple"];

        public override string Command => "exemple publier";

        public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
        {
            context.Report("Exemple publié");
            return Task.CompletedTask;
        }
    }

    /// <summary>Système simulé où chaque action d'exemple réussit.</summary>
    private sealed class World
    {
        public World()
        {
            Files.AddFile(@"C:\src\a.txt", "a");
            Registry.Set(CbsPackages.PackagesKey(Software) + @"\Paquet~x~amd64~~10.0.1.1", "Visibility", RegistryValueType.DWord, "2");
            Dism.Appx.Add(new AppxPackageInfo { DisplayName = "Une.App", PackageName = "Une.App_1.0_neutral_~_x" });
            Dism.Capabilities.Add(new CapabilityInfo { Name = "Une.Capacité~~~~0.0.1.0", State = InstallState.Installed });
            Dism.Features.Add(new FeatureInfo { Name = "UneFonction", State = FeatureState.Enabled });
            Dism.Packages.Add(new PackageInfo { Identity = "Un-Paquet~x~amd64~~10.0.1.1", State = InstallState.Installed });
            Dism.Drivers.Add(new DriverInfo { PublishedName = "oem0.inf", OriginalFileName = "pilote.inf" });
        }

        public FakeProcessRunner Runner { get; } = new();

        public InMemoryFileSystem Files { get; } = new();

        public FakeDismService Dism { get; } = new();

        public InMemoryRegistryEditor Registry { get; } = new();

        public RecordingObserver Observer { get; } = new();

        public Task<ExecutionResult> Execute(PlanAction action, ExecutionOptions? options = null) =>
            new PlanExecutor(Runner, Files, Dism, registry: Registry).ExecuteAsync(PlanOf(action), options, Observer);
    }
}
