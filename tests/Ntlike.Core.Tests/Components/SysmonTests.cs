using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Components;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Dism.Planning;
using Ntlike.Core.Tests.Installed;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Media.Usb;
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

    /// <summary>Une image capturée peut déjà avoir Sysmon : « -i » y échouerait, et le preset ne changerait pas sa configuration.</summary>
    [UnixPowerShellTheory]
    [InlineData(false, "", "sysmon.exe -i")]
    [InlineData(true, "", "sysmon.exe -i FICHIER")]
    [InlineData(false, "Running", "")]
    [InlineData(true, "Running", "sysmon.exe -c FICHIER")]
    [InlineData(false, "Stopped", "démarre Sysmon")]
    [InlineData(true, "Stopped", "démarre Sysmon, sysmon.exe -c FICHIER")]
    public void FirstStart_LaunchesSysmonWithItsConfiguration(bool configured, string service, string expected)
    {
        var context = PostSetupTestHelpers.Context(NewPreset(configured ? @"D:\regles.xml" : null), inputs: new InMemoryPlanInputs().AddText(@"D:\regles.xml", Xml));
        _ = ComponentPlanner.EnableFeatures(context).ToList();
        using var sandbox = new PostSetupSandbox(context, $$"""
            function Write-TestSysmon { param([string]$Text) [System.IO.File]::AppendAllText((Join-Path $TestRoot 'sysmon.txt'), $Text + "`n") }
            function Invoke-NtlikeProcess { param([string]$FilePath, [string]$ArgumentList, [int]$TimeoutMinutes) Write-TestSysmon ((Split-Path -Leaf $FilePath) + ' ' + ($ArgumentList -replace '\\', '/' -replace '".*/Software/Sysmon/sysmon.xml"', 'FICHIER')) }
            function Get-Command { [CmdletBinding()] param([string]$Name, [string]$CommandType) [pscustomobject]@{ Path = 'sysmon.exe' } }
            function Get-Service { [CmdletBinding()] param([string]$Name) if ($Name -eq 'sysmon*' -and '{{service}}') { [pscustomobject]@{ Name = 'Sysmon'; Status = '{{service}}' } } }
            function Start-Service { [CmdletBinding()] param([string]$Name) Write-TestSysmon ('démarre ' + $Name) }
            """);

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        var calls = sandbox.Computer("sysmon.txt");
        Assert.Equal(expected, File.Exists(calls) ? string.Join(", ", File.ReadAllLines(calls)) : string.Empty);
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

    /// <summary>Sysmon déjà installé : il est démarré, puis reçoit la configuration du preset, sauf s'il a déjà la même.</summary>
    [UnixPowerShellFact]
    public void InstalledSysmon_IsStartedAndGivenItsConfiguration()
    {
        using var pc = new InstalledSandbox();
        pc.Add("features", new System.Text.Json.Nodes.JsonObject { ["FeatureName"] = "Sysmon", ["State"] = "Enabled" });
        pc.Key(@"SYSTEM\ControlSet001\Services\Sysmon");
        pc.Add("stopped", "Sysmon");
        var preset = NewPreset(@"D:\regles.xml");
        var inputs = new InMemoryPlanInputs().AddText(@"D:\regles.xml", Xml);

        Assert.Equal(["Surveillance de Sysmon"], pc.Compare(preset, inputs: inputs).Differences.Select(d => d.Name));
        var run = pc.Run(preset, "Apply", inputs: inputs);
        Assert.Equal(0, run.ExitCode);
        Assert.Matches(@"^démarre Sysmon\nSysmon\.exe -c \S+\n$", pc.Calls);
        Assert.Contains("Modifié : Configuration de Sysmon", run.Output, StringComparison.Ordinal);

        // Rien ne dit ce que Sysmon a chargé : ni différence, ni conformité affirmée.
        var result = pc.Compare(preset, inputs: inputs);
        Assert.True(result.IsCompliant);
        Assert.Contains("Sysmon : configuration non comparée.", result.Notes);

        pc.Text(@"SYSTEM\CurrentControlSet\Services\SysmonDrv\Parameters", "Empreinte", "SHA256=" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Xml))));
        Assert.DoesNotContain("Sysmon : configuration non comparée.", pc.Compare(preset, inputs: inputs).Notes);
        var calls = pc.Calls;
        Assert.Equal(0, pc.Run(preset, "Apply", inputs: inputs).ExitCode);
        Assert.Equal(calls, pc.Calls);
    }
}
