using Ntlike.Core.Deployment;
using Ntlike.Core.Domain;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Deployment.Fog;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>Ordinateur avec une clé OEM : Windows ignore SetupComplete.cmd, et la phase système part d'un autre déclencheur.</summary>
public class OemComputerTests
{
    private const string JoinPassword = "J0in-Pa55-7419";

    /// <summary>Jonction au domaine puis agent FOG, tels quels, dans l'ordre, sans secret laissé, quel que soit le déclencheur.</summary>
    [Theory]
    [InlineData("SetupComplete")]
    [InlineData("PostOobe")]
    [InlineData("Startup")]
    public void Domain_join_and_fog_agent_work_with_every_trigger(string trigger)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var context = Context(Create(PostSetupLaunch.Automatic));
        _ = DomainPlanner.ApplyOffline(context).ToList();
        _ = DeploymentPlanner.ApplyToImage(context).ToList();
        using var sandbox = new PostSetupSandbox(
            context,
            ComputerNameRuntimeTests.Computer + "\n" + FogClientTokenTests.Doubles.Replace("@EXIT@", "0", StringComparison.Ordinal) + """

            function Start-NtlikePause { param([int]$Seconds) [System.IO.File]::Delete((Join-Path $TestRoot 'setup/OOBEInProgress')) }
            """);
        sandbox.Write(@"Deploy\FOG\fog-agent-1.0.0-x64.msi", "MSI");
        sandbox.RegisterLaunch();
        if (trigger == "Startup")
        {
            sandbox.SetSetup("OOBEInProgress", "1");
        }

        var run = sandbox.Run(trigger: trigger);

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        var steps = sandbox.Steps();
        Assert.All(steps, s => Assert.True(s.Status is "Succeeded" or "Skipped", $"{s.Name} : {s.Status}"));
        var names = steps.Select(s => s.Name).ToList();
        var join = names.IndexOf("Extrait (fin) : Jonction au domaine");
        var fog = names.IndexOf("Extrait (fin) : Client FOG (agent FOG)");
        Assert.True(join >= 0 && join < fog, string.Join("\n", names));
        Assert.Contains("JOIN ", sandbox.Log());
        Assert.Contains("Agent FOG installé", sandbox.Log());
        Assert.Contains($"Déclencheur : {trigger}.", sandbox.Log());
        Assert.Empty(sandbox.Launchers);
        Assert.Empty(sandbox.FilesContaining(JoinPassword));
        Assert.Empty(sandbox.FilesContaining(FogClientTokenTests.Token));
    }

    /// <summary>Le choix ne change que ce qui lance la phase : mêmes étapes, mêmes extraits, mêmes secrets.</summary>
    [Theory]
    [InlineData(PostSetupLaunch.SetupComplete)]
    [InlineData(PostSetupLaunch.AfterOobe)]
    [InlineData(PostSetupLaunch.BeforeOobe)]
    [InlineData(PostSetupLaunch.FirstLogon)]
    public void The_phase_is_the_same_whatever_starts_it(PostSetupLaunch launch)
    {
        static (IEnumerable<string> Names, IEnumerable<string> Hooks) Content(PostSetupLaunch launch)
        {
            var steps = new PlanBuilder().Build(Create(launch), TestContexts.IsoRequest(6)).Steps;
            return (
                PostSetupIntegrationTests.StepNames(steps.WrittenFile(Scripts + @"\PostSetup.ps1").Content).Where(n => n != "SetupComplete.cmd d'origine").ToList(),
                steps.ActionsOf<WriteTextFileAction>().Where(a => a.Path.Contains(@"\Secrets\", StringComparison.Ordinal)).Select(a => a.Path + "\n" + a.Content).ToList());
        }

        var expected = Content(PostSetupLaunch.Automatic);
        var actual = Content(launch);

        Assert.Contains("Extrait (fin) : Jonction au domaine", actual.Names);
        Assert.NotEmpty(actual.Hooks);
        Assert.Equal(expected.Names, actual.Names);
        Assert.Equal(expected.Hooks, actual.Hooks);
    }

    [Theory]
    [InlineData("Professional", PostSetupLaunch.Automatic, false)]
    [InlineData("Professional", PostSetupLaunch.SetupComplete, true)]
    [InlineData("Core", PostSetupLaunch.SetupComplete, true)]
    [InlineData("Enterprise", PostSetupLaunch.SetupComplete, false)]
    [InlineData("ServerStandard", PostSetupLaunch.SetupComplete, false)]
    [InlineData("Professional", PostSetupLaunch.AfterOobe, false)]
    public void Only_setupcomplete_alone_is_told_as_skipped(string edition, PostSetupLaunch launch, bool expected)
    {
        var image = TestContexts.Windows11Pro(6);
        image.EditionId = edition;
        var request = TestContexts.IsoRequest(6);
        request.KnownImages = [image];

        var plan = new PlanBuilder().Build(Create(launch), request);

        Assert.Equal(expected, plan.Issues.Any(i => i.Code == PostSetupIssueCodes.OemKeySkipsSetupComplete));
        Assert.Contains(plan.Steps, s => s.Title.Contains("lancement — " + PostSetupTriggers.Label(launch), StringComparison.Ordinal));
    }

    private static Preset Create(PostSetupLaunch launch) => NewPreset(p =>
    {
        p.PostSetup.Launch = launch;
        p.PostSetup.WaitForNetwork = false;
        p.PostSetup.CleanupAnswerFiles = false;
        p.Domain.Mode = DomainJoinMode.PostSetup;
        p.Domain.Domain = "corp.contoso.local";
        p.Domain.Username = "svc-join";
        p.Domain.Password = SecretValue.FromPlain(JoinPassword);
        var fog = p.Deployment.Fog;
        fog.Enabled = true;
        fog.ServerUrl = "https://fog.example.test/fog";
        fog.ClientMsiPath = @"D:\Sources\FOG\fog-agent-1.0.0-x64.msi";
        fog.CaFingerprint = new string('a', 64);
        fog.AgentEnrollmentToken = SecretValue.FromPlain(FogClientTokenTests.Token);
    });
}
