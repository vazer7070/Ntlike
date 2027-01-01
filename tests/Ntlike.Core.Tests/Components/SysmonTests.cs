using Ntlike.Core.Components;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Dism.Planning;
using Ntlike.Core.Tests.Installed;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Components;

public class SysmonTests
{
    private const string Xml = "<Sysmon schemaversion=\"4.90\"><EventFiltering /></Sysmon>";

    private static Preset NewPreset(string? configuration = null) =>
        new() { Name = "Essai", Features = new FeatureOptions { EnableFeatures = ["Sysmon"], StartSysmon = true, SysmonConfiguration = configuration } };

    [Fact]
    public void Catalog_NamesTheFeature()
    {
        var entry = CatalogMatcher.FindFeature("Sysmon");
        Assert.NotNull(entry);
        Assert.True(entry.CanEnable);
        Assert.False(entry.AppliesToBuild(19045));
    }

    [Fact]
    public void Plan_EnablesTheFeatureAndCopiesTheConfiguration()
    {
        var inputs = new InMemoryPlanInputs().AddText(@"D:\Sysmon\regles.xml", Xml);
        var context = TestContexts.Create(NewPreset(@"D:\Sysmon\regles.xml"), inputs: inputs);

        var steps = ComponentPlanner.EnableFeatures(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Contains(steps.CommandLines(), c => c.Contains("/Enable-Feature", StringComparison.Ordinal) && c.Contains("Sysmon", StringComparison.Ordinal));
        var copy = Assert.Single(steps.ActionsOf<CopyAction>());
        Assert.Equal(@"D:\Sysmon\regles.xml", copy.Source);
        Assert.EndsWith(@"Windows\Setup\NTLike\Software\Sysmon\sysmon.xml", copy.Destination, StringComparison.Ordinal);
        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        ScriptChecks.AssertPowerShell51(hook.PowerShell);
    }

    [Fact]
    public void Plan_SaysThatTheConfigurationIsMissing_AndStartsNothingUnasked()
    {
        var context = TestContexts.Create(NewPreset(@"D:\absent.xml"), inputs: new InMemoryPlanInputs());
        _ = ComponentPlanner.EnableFeatures(context).ToList();
        Assert.Contains(context.Issues, i => i.Code == "NTL-COMP-021");

        var preset = NewPreset();
        preset.Features.StartSysmon = false;
        context = TestContexts.Create(preset);
        _ = ComponentPlanner.EnableFeatures(context).ToList();
        Assert.Empty(context.Contributions.SetupCompleteHooks);
    }

    [UnixPowerShellFact]
    public void FirstStart_LaunchesSysmon() => FirstStart(configured: false);

    [UnixPowerShellFact]
    public void FirstStart_LaunchesSysmonWithItsConfiguration() => FirstStart(configured: true);

    private static void FirstStart(bool configured)
    {
        var context = PostSetupTestHelpers.Context(NewPreset(configured ? @"D:\regles.xml" : null), inputs: new InMemoryPlanInputs().AddText(@"D:\regles.xml", Xml));
        _ = ComponentPlanner.EnableFeatures(context).ToList();
        using var sandbox = new PostSetupSandbox(context, """
            function Invoke-NtlikeProcess { param([string]$FilePath, [string]$ArgumentList, [int]$TimeoutMinutes) [System.IO.File]::WriteAllText((Join-Path $TestRoot 'sysmon.txt'), (Split-Path -Leaf $FilePath) + ' ' + ($ArgumentList -replace '\\', '/')) }
            function Get-Command { [CmdletBinding()] param([string]$Name, [string]$CommandType) [pscustomobject]@{ Path = 'sysmon.exe' } }
            """);

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        var line = sandbox.Computer("sysmon.txt");
        line = File.Exists(line) ? File.ReadAllText(line) : line;
        Assert.StartsWith("sysmon.exe -i", line, StringComparison.Ordinal);
        Assert.Equal(configured, line.EndsWith("Software/Sysmon/sysmon.xml\"", StringComparison.Ordinal));
    }

    [UnixPowerShellFact]
    public void InstalledWindows_IsComparedThenStarted()
    {
        using var pc = new InstalledSandbox();
        pc.Add("features", new System.Text.Json.Nodes.JsonObject { ["FeatureName"] = "Sysmon", ["State"] = "Disabled" });
        pc.Key(@"SYSTEM\ControlSet001\Services\Spooler");
        var preset = NewPreset(@"D:\regles.xml");
        var inputs = new InMemoryPlanInputs().AddText(@"D:\regles.xml", Xml);

        Assert.Equal(["Sysmon", "Surveillance de Sysmon"], pc.Compare(preset, inputs: inputs).Differences.Select(d => d.Name));

        var run = pc.Run(preset, "Apply", inputs: inputs);
        Assert.Contains("Sysmon.exe -i ", pc.Calls, StringComparison.Ordinal);
        Assert.DoesNotContain("REFUS", run.Error, StringComparison.Ordinal);

        pc.Key(@"SYSTEM\ControlSet001\Services\Sysmon");
        Assert.Empty(pc.Compare(preset, inputs: inputs).Differences);
    }
}
