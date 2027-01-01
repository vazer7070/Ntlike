using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Deployment.Fog;

public class FogClientPlannerTests
{
    private const string Msi = @"D:\Sources\FOG\fog-agent-1.0.0-x64.msi";
    private const string Payload = @"C:\NTLike\Mount\Install\Windows\Setup\NTLike\Deploy\FOG";
    private static readonly string Fingerprint = new('a', 64);

    private static Preset FogPreset(Action<FogOptions>? configure = null) => Deploy.Preset(p =>
    {
        var fog = p.Deployment.Fog;
        fog.Enabled = true;
        fog.ServerUrl = "https://fog.example.test/fog";
        fog.ClientMsiPath = Msi;
        fog.CaFingerprint = Fingerprint;
        configure?.Invoke(fog);
    });

    [Fact]
    public void Disabled_ProducesNoStepAndNoHook()
    {
        var context = TestContexts.Create(Deploy.Preset());

        var steps = DeploymentPlanner.ApplyToImage(context).ToList();

        Assert.Empty(steps);
        Assert.Empty(context.Contributions.SetupCompleteHooks);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Agent_CopiesMsiIntoPayload_AndInstallsItLast()
    {
        var context = TestContexts.Create(FogPreset());

        var steps = DeploymentPlanner.ApplyToImage(context).ToList();

        var step = Assert.Single(steps);
        Assert.Equal(PlanPhase.Deployment, step.Phase);
        Assert.StartsWith("install#1:fog-client:", step.Id, StringComparison.Ordinal);
        var copy = Assert.Single(steps.ActionsOf<CopyAction>());
        Assert.Equal(Msi, copy.Source);
        Assert.Equal(Payload + @"\fog-agent-1.0.0-x64.msi", copy.Destination);
        Assert.False(copy.Recurse);

        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.Equal(PostSetupHookStage.Final, hook.Stage);
        Assert.False(hook.ContainsSecret);
        Assert.Contains(@"Join-Path $NtlikeRoot 'Deploy\FOG\fog-agent-1.0.0-x64.msi'", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\\msiexec.exe') -ArgumentList $fogArguments", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("' SERVER=\"https://fog.example.test/fog\"'", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("' CAFINGERPRINT=\"" + Fingerprint + "\"'", hook.PowerShell, StringComparison.Ordinal);
        Assert.DoesNotContain("TOKEN=", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("Get-Service -Name 'fog-agent'", hook.PowerShell, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?im)^\s*exit\b", hook.PowerShell);
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Agent_WithoutDelay_IsInstalledBeforeSoftware()
    {
        var context = TestContexts.Create(FogPreset(f => f.DelayClientUntilSetupComplete = false));

        _ = DeploymentPlanner.ApplyToImage(context).ToList();

        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.Equal(PostSetupHookStage.BeforeSoftware, hook.Stage);
        Assert.True(hook.Order < 900);
    }

    [Fact]
    public void Agent_WithEnrollmentToken_MarksTheHookAsSecret_AndMasksTheTokenInTheMsiLog()
    {
        var context = TestContexts.Create(FogPreset(f => f.AgentEnrollmentToken = SecretValue.FromPlain("  enroll-123ABC  ")));

        _ = DeploymentPlanner.ApplyToImage(context).ToList();

        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.True(hook.ContainsSecret);
        Assert.Contains("$fogToken = 'enroll-123ABC'", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("' TOKEN=\"' + $fogToken + '\"'", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains(".Replace($fogToken, '********')", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("Remove-Variable -Name fogToken", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("NTL-FOG-015", context.Codes(IssueSeverity.Info));
    }

    [Fact]
    public void Agent_WithInvalidToken_IsRejected()
    {
        var context = TestContexts.Create(FogPreset(f => f.AgentEnrollmentToken = SecretValue.FromPlain("bad token'")));

        Assert.Empty(DeploymentPlanner.ApplyToImage(context));

        Assert.Empty(context.Contributions.SetupCompleteHooks);
        Assert.Contains("NTL-FOG-011", context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void UnresolvableToken_IsReportedOnce_AndNoEditionGetsTheClient()
    {
        var preset = FogPreset(f => f.AgentEnrollmentToken = SecretValue.FromEnvironment("NTLIKE_TEST_FOG_TOKEN"));
        var context = TestContexts.Create(preset, TestContexts.IsoRequest(1, 2), secrets: new SecretResolver(environment: _ => null));

        var first = DeploymentPlanner.ApplyToImage(context).ToList();
        var firstHooks = context.Contributions.SetupCompleteHooks.Count;
        context.EndEdition();
        context.BeginEdition(new ImageTarget
        {
            Kind = ImageTargetKind.Install,
            ImageFile = context.InstallImagePath,
            Index = 2,
            MountDirectory = context.Layout.MountDirectoryFor(ImageTargetKind.Install),
            Architecture = ImageArchitecture.Amd64,
        });
        var second = DeploymentPlanner.ApplyToImage(context).ToList();

        Assert.Empty(first);
        Assert.Empty(second);
        Assert.Equal(0, firstHooks);
        Assert.Empty(context.Contributions.SetupCompleteHooks);
        Assert.Single(context.Issues, i => i.Code == "NTL-SECRET-001");
    }

    [Fact]
    public void Legacy_UsesTheDocumentedMsiProperties_AndStartsTheService()
    {
        var context = TestContexts.Create(FogPreset(f =>
        {
            f.ClientKind = FogClientKind.Legacy;
            f.ClientMsiPath = @"D:\Sources\FOG\FOGService.msi";
            f.ServerUrl = "http://fog.example.test/fog";
            f.ClientHttps = true;
            f.ClientTray = true;
        }));

        _ = DeploymentPlanner.ApplyToImage(context).ToList();

        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.Contains("WEBADDRESS=\"fog.example.test\" WEBROOT=\"/fog\" HTTPS=\"1\" USETRAY=\"1\"", hook.PowerShell, StringComparison.Ordinal);
        // Windows PowerShell 5.1 ne connaît pas le démarrage différé (Set-Service) : sc.exe le rétablit avant le démarrage.
        var delayed = hook.PowerShell.IndexOf("-FilePath (Join-Path $env:SystemRoot 'System32\\sc.exe') -ArgumentList 'config FOGService start= delayed-auto'", StringComparison.Ordinal);
        Assert.True(delayed > 0);
        Assert.True(delayed < hook.PowerShell.IndexOf("Start-Service -Name 'FOGService'", StringComparison.Ordinal));
        Assert.DoesNotContain("Set-Service", hook.PowerShell, StringComparison.Ordinal);
        Assert.DoesNotContain("CAFINGERPRINT", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("NTL-FOG-013", context.Codes(IssueSeverity.Info));
        Assert.DoesNotContain("NTL-FOG-014", context.Codes());
    }

    [Fact]
    public void PlainHttp_IsReported()
    {
        var context = TestContexts.Create(FogPreset(f => f.ServerUrl = "http://fog.example.test/fog"));

        _ = DeploymentPlanner.ApplyToImage(context).ToList();

        Assert.Contains("NTL-FOG-014", context.Codes(IssueSeverity.Warning));
        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.Contains("SERVER=\"http://fog.example.test/fog\"", hook.PowerShell, StringComparison.Ordinal);
    }

    [Fact]
    public void ClientServerAddress_OverridesTheHost()
    {
        var context = TestContexts.Create(FogPreset(f => f.ClientServerAddress = "10.0.0.5"));

        _ = DeploymentPlanner.ApplyToImage(context).ToList();

        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.Contains("SERVER=\"https://10.0.0.5/fog\"", hook.PowerShell, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://10.0.0.5")]
    [InlineData("fog server")]
    [InlineData(@"fog\server")]
    public void InvalidClientServerAddress_IsRejected(string address)
    {
        var context = TestContexts.Create(FogPreset(f => f.ClientServerAddress = address));

        Assert.Empty(DeploymentPlanner.ApplyToImage(context));

        Assert.Empty(context.Contributions.SetupCompleteHooks);
        Assert.Contains("NTL-FOG-002", context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void Download_OverHttps_IsVerifiedWithTheExpectedHash()
    {
        var hash = string.Concat(Enumerable.Repeat("0123456789abcdef", 4));
        var context = TestContexts.Create(FogPreset(f =>
        {
            f.ClientMsiPath = null;
            f.ClientDownloadUrl = "https://download.example.test/fog-agent.msi";
            f.ClientMsiSha256 = hash;
        }));

        var steps = DeploymentPlanner.ApplyToImage(context).ToList();

        Assert.Empty(steps);
        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.Contains("Wait-NtlikeNetwork -TimeoutSeconds", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("Invoke-WebRequest -Uri 'https://download.example.test/fog-agent.msi' -OutFile $fogMsi -UseBasicParsing", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("-ne '" + hash.ToUpperInvariant() + "'", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("if ($fogDownloaded) { Remove-Item", hook.PowerShell, StringComparison.Ordinal);
    }

    /// <summary>Le paquet pris sur le serveur FOG passe par le certificat de son autorité, que Windows ne connaît pas.</summary>
    [Theory]
    [InlineData(FogClientKind.Agent, true)]
    [InlineData(FogClientKind.Legacy, true)]
    [InlineData(FogClientKind.Agent, false)]
    public void Download_FromTheFogServer_IsCheckedWithItsAuthority(FogClientKind kind, bool genuine)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var authority = FogCertificatePinningTests.CreateCa("CN=FOG Server CA");
        using var other = FogCertificatePinningTests.CreateCa("CN=FOG Server CA");
        using var server = new FakeFogTlsServer(authority, genuine ? null : other);
        server.Routes["GET client/client.msi"] = "contenu du paquet";
        var context = TestContexts.Create(FogPreset(f =>
        {
            f.ClientKind = kind;
            f.ServerUrl = server.Url;
            f.CaFingerprint = FogCertificatePinning.ComputeFingerprint(authority);
            f.ClientMsiPath = null;
            f.ClientDownloadUrl = server.Url + "/client/client.msi";
        }));
        _ = DeploymentPlanner.ApplyToImage(context).ToList();

        var run = PowerShellRunner.Run(
            PowerShellRunner.Connect(server.Url) + """
            $ErrorActionPreference = 'Stop'
            $env:TEMP = $PSScriptRoot
            $env:SystemRoot = $PSScriptRoot
            $NtlikeRoot = $PSScriptRoot
            $NtlikeLogDir = $PSScriptRoot
            function Wait-NtlikeNetwork { return $true }
            function Write-NtlikeLog { }
            function Request-NtlikeReboot { }
            function Get-Service { return 'service' }
            function Start-Service { }
            function Invoke-NtlikeProcess { if (Test-Path -LiteralPath $fogMsi) { Write-Host ('MSI|' + [IO.File]::ReadAllText($fogMsi)) } return 0 }
            try {

            """ + Assert.Single(context.Contributions.SetupCompleteHooks).PowerShell + """

            }
            catch { Write-Host ('THROW|' + $_.Exception.Message) }
            """,
            new Dictionary<string, string> { ["NO_PROXY"] = "localhost", ["no_proxy"] = "localhost" });

        Assert.True(run.ExitCode == 0, run.StandardError);
        Assert.True(genuine == run.StandardOutput.Contains("MSI|contenu du paquet", StringComparison.Ordinal), run.StandardOutput + run.StandardError);
        Assert.True(genuine != run.StandardOutput.Contains("THROW|", StringComparison.Ordinal), run.StandardOutput + run.StandardError);
        Assert.DoesNotContain("NTL-FOG-013", context.Codes());
    }

    [Fact]
    public void Download_OverHttp_WithoutHash_IsRejected()
    {
        var context = TestContexts.Create(FogPreset(f =>
        {
            f.ClientMsiPath = null;
            f.ClientDownloadUrl = "http://fog.example.test/fog/client/fog-agent.msi";
        }));

        Assert.Empty(DeploymentPlanner.ApplyToImage(context));

        Assert.Empty(context.Contributions.SetupCompleteHooks);
        Assert.Contains("NTL-FOG-005", context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void MissingSource_IsAnError()
    {
        var context = TestContexts.Create(FogPreset(f => f.ClientMsiPath = null));

        Assert.Empty(DeploymentPlanner.ApplyToImage(context));

        Assert.Contains("NTL-FOG-003", context.Codes(IssueSeverity.Error));
        Assert.Empty(context.Contributions.SetupCompleteHooks);
    }

    [Fact]
    public void MissingMsi_IsDetectedWhenInputsAreAvailable()
    {
        var context = TestContexts.Create(FogPreset(), inputs: new InMemoryPlanInputs());

        Assert.Empty(DeploymentPlanner.ApplyToImage(context));

        Assert.Contains("NTL-FOG-004", context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void CaCertificate_IsCopiedAndPassedToTheAgent()
    {
        var inputs = new InMemoryPlanInputs().AddBytes(Msi, [1, 2, 3]).AddBytes(@"D:\Sources\FOG\ca.cert.pem", [4, 5, 6]);
        var context = TestContexts.Create(FogPreset(f => f.CaCertificatePath = @"D:\Sources\FOG\ca.cert.pem"), inputs: inputs);

        var steps = DeploymentPlanner.ApplyToImage(context).ToList();

        Assert.Contains(steps.ActionsOf<CopyAction>(), c => c.Destination == Payload + @"\ca.cert.pem");
        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.Contains("$fogCa = Join-Path $NtlikeRoot 'Deploy\\FOG\\ca.cert.pem'", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("' CA=\"' + $fogCa + '\"'", hook.PowerShell, StringComparison.Ordinal);
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Agent_OnX86_IsRejected()
    {
        var context = TestContexts.Create(FogPreset(), architecture: ImageArchitecture.X86);

        Assert.Empty(DeploymentPlanner.ApplyToImage(context));

        Assert.Contains("NTL-FOG-012", context.Codes(IssueSeverity.Error));
        Assert.Empty(context.Contributions.SetupCompleteHooks);
    }

    [Theory]
    [InlineData(ImageTargetKind.BootWinPE)]
    [InlineData(ImageTargetKind.BootSetup)]
    [InlineData(ImageTargetKind.WinRE)]
    [InlineData(ImageTargetKind.Kit)]
    public void OnlyInstallImagesReceiveTheClient(ImageTargetKind kind)
    {
        var context = TestContexts.Create(FogPreset(), kind: kind);

        Assert.Empty(DeploymentPlanner.ApplyToImage(context));
        Assert.Empty(context.Contributions.SetupCompleteHooks);
    }

    [Fact]
    public void DomainJoinByFog_WithoutTheClient_IsReported()
    {
        var context = TestContexts.Create(FogPreset(f => f.InstallClient = false));
        context.Preset.Domain.Mode = DomainJoinMode.FogClient;

        Assert.Empty(DeploymentPlanner.ApplyToImage(context));

        Assert.Contains("NTL-FOG-026", context.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void DomainJoinByFog_WithTheClient_ExplainsTheApproval()
    {
        var context = TestContexts.Create(FogPreset());
        context.Preset.Domain.Mode = DomainJoinMode.FogClient;

        _ = DeploymentPlanner.ApplyToImage(context).ToList();

        Assert.Contains("NTL-FOG-027", context.Codes(IssueSeverity.Info));
    }

    [Fact]
    public void HookScripts_RunFromPowerShell40()
    {
        string Hook(Preset preset)
        {
            var context = TestContexts.Create(preset);
            _ = DeploymentPlanner.ApplyToImage(context).ToList();
            return Assert.Single(context.Contributions.SetupCompleteHooks).PowerShell;
        }

        Deploy.AssertPowerShell40(
            ("agent", Hook(FogPreset(f => f.AgentEnrollmentToken = SecretValue.FromPlain("enroll-123")))),
            ("agent-ca", Hook(FogPreset(f => f.CaCertificatePath = @"D:\Sources\FOG\ca.cert.pem"))),
            ("legacy", Hook(FogPreset(f =>
            {
                f.ClientKind = FogClientKind.Legacy;
                f.ClientMsiPath = @"D:\Sources\FOG\FOGService.msi";
            }))),
            ("download", Hook(FogPreset(f =>
            {
                f.ClientMsiPath = null;
                f.ClientDownloadUrl = "https://fog.example.test/fog/client/fog-agent.msi";
                f.ClientMsiSha256 = new string('b', 64);
            }))));
    }
}
