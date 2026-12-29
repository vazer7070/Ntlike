using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Deployment;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Deployment.Wds;

public class WdsPlannerTests
{
    private const string InstallScript = @"WDS\Import-NtlikeInstallImage.ps1";
    private const string BootScript = @"WDS\Import-NtlikeBootImage.ps1";
    private const string ClientScript = @"WDS\Set-NtlikeWdsClientUnattend.ps1";
    private const string ClientXml = @"WDS\NTLike-WdsClient.xml";
    private const string ImageUnattend = @"WDS\NTLike-ImageUnattend.xml";
    private const string HandsFreeValue = "AllowHandsFreeFunctionality";

    /// <summary>Constructions PowerShell ou reg.exe qui écrivent dans le registre.</summary>
    private static readonly string[] RegistryWrites = ["New-ItemProperty", "Set-ItemProperty", "-PropertyType", "reg add", "reg.exe", "SetValue(", "Set-Item "];

    private static Preset WdsPreset(Action<WdsOptions>? configure = null, Action<Preset>? preset = null) => Deploy.Preset(p =>
    {
        p.Deployment.Wds.Enabled = true;
        configure?.Invoke(p.Deployment.Wds);
        preset?.Invoke(p);
    });

    private static List<PlanStep> Plan(PlanContext context) => DeploymentPlanner.CreateArtifacts(context).ToList();

    private static IReadOnlyList<WriteTextFileAction> Scripts(IEnumerable<PlanStep> steps) =>
        steps.ActionsOf<WriteTextFileAction>().Where(a => a.Path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Par un tube, wdsutil écrit en UTF-16 : son message reste lisible dans l'erreur.</summary>
    [Fact]
    public void ErrorOfWdsutil_IsReadable()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = PwshRunner.Run(EmbeddedTemplates.ReadText("Deployment/Wds-ServerCommon.ps1") + """

            Set-Item -Path 'function:global:wdsutil.exe' -Value { $global:LASTEXITCODE = 5; ''; 'Accès refusé.'.ToCharArray() -join [char]0 }
            try { Invoke-NtlikeWdsUtil -Arguments '/Set-Server' } catch { [string]$_ }
            """);

        Assert.Contains("wdsutil /Set-Server a échoué (code 5) : Accès refusé.", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Disabled_ProducesNothing()
    {
        var context = Deploy.Global(Deploy.Preset());

        Assert.Empty(Plan(context));
    }

    [Fact]
    public void InstallImageScript_ImportsTheProducedWim_WithTheWimName()
    {
        var context = Deploy.Global(WdsPreset());

        var steps = Plan(context);

        var step = Assert.Single(steps.Named("wds-scripts"));
        Assert.Equal(PlanPhase.Artifacts, step.Phase);
        var script = steps.OutputFile(InstallScript);
        Assert.Equal(TextFileEncoding.Utf8Bom, script.Encoding);
        Assert.False(script.Sensitive);
        Deploy.AssertCrlf(script.Content);
        Assert.DoesNotContain("@@", script.Content);
        Assert.StartsWith("# Fichier généré par NTLike.", script.Content, StringComparison.Ordinal);
        Assert.Contains("[string]$ImagePath = 'C:\\NTLike\\Media\\sources\\install.wim',", script.Content, StringComparison.Ordinal);
        Assert.Contains("[int]$SourceIndex = 1,", script.Content, StringComparison.Ordinal);
        Assert.Contains("[string]$ImageGroup = 'NTLike',", script.Content, StringComparison.Ordinal);
        Assert.Contains("[string]$ImageName = 'Poste NTLike',", script.Content, StringComparison.Ordinal);
        Assert.Contains("[string]$FileName = 'Poste-NTLike.wim',", script.Content, StringComparison.Ordinal);
        Assert.Contains("[string]$UnattendFile = '',", script.Content, StringComparison.Ordinal);
        Assert.Contains("[string]$StagingPath = 'C:\\NTLikeStaging',", script.Content, StringComparison.Ordinal);
        Assert.Contains("$wimName = Get-NtlikeWimImageName -Path $Settings.ImagePath -Index $Settings.SourceIndex", script.Content, StringComparison.Ordinal);
        Assert.Contains("ImageName    = $wimName", script.Content, StringComparison.Ordinal);
        Assert.Contains("New-WdsInstallImageGroup -Name $Settings.ImageGroup", script.Content, StringComparison.Ordinal);
        Assert.Contains("Import-WdsInstallImage @import", script.Content, StringComparison.Ordinal);
        Assert.Contains("$null = Show-NtlikeHandsFreeState", script.Content, StringComparison.Ordinal);
        Assert.Contains(HandsFreeValue, script.Content, StringComparison.Ordinal);
        Assert.Contains("CVE-2026-0386", script.Content, StringComparison.Ordinal);

        var readme = steps.OutputFile(@"WDS\README.md");
        Assert.Equal(TextFileEncoding.Utf8Bom, readme.Encoding);
        Assert.Contains("| `Import-NtlikeInstallImage.ps1` | Importe `C:\\NTLike\\Media\\sources\\install.wim` (index 1", readme.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("AllowHandsFreeFunctionality", readme.Content, StringComparison.Ordinal);

        Assert.False(steps.WritesOutputFile(BootScript));
        Assert.False(steps.WritesOutputFile(ClientScript));
        Assert.Empty(steps.Named("wds-run"));
        Assert.Contains("NTL-WDS-001", context.Codes(IssueSeverity.Info));
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Theory]
    [InlineData(null, false, 6)] // première édition traitée, dans l'ordre demandé
    [InlineData(null, true, 2)] // la même édition, renumérotée après la suppression des autres (4 → 1, 6 → 2)
    [InlineData(4, false, 4)]
    [InlineData(1, true, 1)]
    public void InstallImageIndex_FollowsTheProducedImage(int? configured, bool removeOthers, int expected)
    {
        var context = Deploy.Global(
            WdsPreset(w => w.InstallImageIndex = configured, p => p.Output.RemoveOtherEditions = removeOthers),
            TestContexts.IsoRequest(6, 4));

        var steps = Plan(context);

        Assert.Contains("[int]$SourceIndex = " + expected + ",", steps.OutputFile(InstallScript).Content, StringComparison.Ordinal);
        Assert.DoesNotContain("NTL-WDS-018", context.Codes(IssueSeverity.Warning));
        Assert.Equal(configured is null, context.Codes(IssueSeverity.Info).Contains("NTL-WDS-018"));
    }

    [Theory]
    [InlineData(3, false, "n'est pas traitée par ce preset")]
    [InlineData(3, true, "n'existe pas dans l'image produite")]
    public void InstallImageIndex_OutsideTheProcessedEditions_IsReported(int configured, bool removeOthers, string reason)
    {
        var context = Deploy.Global(
            WdsPreset(w => w.InstallImageIndex = configured, p => p.Output.RemoveOtherEditions = removeOthers),
            TestContexts.IsoRequest(6, 4));

        _ = Plan(context);

        var issue = Assert.Single(context.Issues, i => i.Code == "NTL-WDS-018");
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Contains(reason, issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InstallImageIndex_BelowOne_IsAnError()
    {
        var context = Deploy.Global(WdsPreset(w => w.InstallImageIndex = 0));

        var steps = Plan(context);

        Assert.False(steps.WritesOutputFile(InstallScript));
        Assert.Contains("NTL-WDS-010", context.Codes(IssueSeverity.Error));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void InstallImage_NotAWim_IsExportedFirst(bool split, bool recovery)
    {
        var context = Deploy.Global(WdsPreset(preset: p =>
        {
            p.Output.SplitImage = split;
            p.Output.Compression = recovery ? CompressionKind.Recovery : CompressionKind.Maximum;
        }));

        var steps = Plan(context);

        PlanAssert.WellFormed(steps, context.Issues);
        var export = Assert.Single(steps.CommandLines(), c => c.Contains("/Export-Image", StringComparison.Ordinal));
        Assert.Contains(split ? "/SourceImageFile:\"C:\\NTLike\\Media\\sources\\install.swm\"" : "/SourceImageFile:\"C:\\NTLike\\Media\\sources\\install.esd\"", export, StringComparison.Ordinal);
        Assert.Equal(split, export.Contains("/SWMFile:\"C:\\NTLike\\Media\\sources\\install*.swm\"", StringComparison.Ordinal));
        var destination = Regex.Match(export, "/DestinationImageFile:\"([^\"]+)\"").Groups[1].Value;
        Assert.StartsWith(@"C:\NTLike\Output\WDS\", destination, StringComparison.Ordinal);
        Assert.EndsWith(".wim", destination, StringComparison.Ordinal);
        Assert.Contains(steps.ActionsOf<DeletePathAction>(), a => a.Path == destination);
        var script = steps.OutputFile(InstallScript).Content;
        Assert.Contains("[string]$ImagePath = '" + destination + "',", script, StringComparison.Ordinal);
        Assert.Contains("[int]$SourceIndex = 1,", script, StringComparison.Ordinal);
        Assert.Contains("NTL-WDS-009", context.Codes(IssueSeverity.Info));
        Assert.Empty(context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void ImageAnswerFile_IsAttached_WhenItHasNoPassword()
    {
        var context = Deploy.Global(WdsPreset(preset: p => p.Unattend.Enabled = true));

        var steps = Plan(context);

        Assert.True(steps.WritesOutputFile(ImageUnattend));
        Assert.Contains("[string]$UnattendFile = 'C:\\NTLike\\Output\\WDS\\NTLike-ImageUnattend.xml',", steps.OutputFile(InstallScript).Content, StringComparison.Ordinal);
        Assert.Contains("Test-NtlikeAnswerFileSecrets", steps.OutputFile(InstallScript).Content, StringComparison.Ordinal);
    }

    [Fact]
    public void ImageAnswerFile_WithPasswords_IsNotAttachedUnlessAsked()
    {
        var context = Deploy.Global(WdsPreset(preset: p =>
        {
            p.Unattend.Enabled = true;
            p.Unattend.AdministratorPassword = SecretValue.FromPlain("P@ssw0rd!");
        }));

        var steps = Plan(context);

        Assert.False(steps.WritesOutputFile(ImageUnattend));
        Assert.DoesNotContain("NTLike-ImageUnattend.xml", steps.OutputFile(InstallScript).Content, StringComparison.Ordinal);
        Assert.Contains("non associé", Assert.Single(context.Issues, i => i.Code == "NTL-WDS-005").Message, StringComparison.Ordinal);
        Assert.DoesNotContain(steps.ActionsOf<WriteTextFileAction>(), a => a.Content.Contains("P@ssw0rd!", StringComparison.Ordinal));
    }

    [Fact]
    public void ImageAnswerFile_WithPasswords_IsAttachedOnRequestWithAWarning()
    {
        var context = Deploy.Global(WdsPreset(preset: p =>
        {
            p.Unattend.Enabled = true;
            p.Unattend.AdministratorPassword = SecretValue.FromPlain("P@ssw0rd!");
            p.Deployment.Wds.AttachUnattendSecrets = true;
        }));

        var steps = Plan(context);

        Assert.True(steps.OutputFile(ImageUnattend).Sensitive);
        Assert.Contains("[string]$UnattendFile = 'C:\\NTLike\\Output\\WDS\\NTLike-ImageUnattend.xml',", steps.OutputFile(InstallScript).Content, StringComparison.Ordinal);
        Assert.Contains("NTL-WDS-005", context.Codes(IssueSeverity.Warning));
        Assert.DoesNotContain(steps.ActionsOf<WriteTextFileAction>().Where(a => !a.Sensitive), a => a.Content.Contains("P@ssw0rd!", StringComparison.Ordinal));
        Assert.DoesNotContain(context.Issues, i => (i.Message + i.Detail).Contains("P@ssw0rd!", StringComparison.Ordinal));
    }

    [Fact]
    public void ImageAnswerFile_EmbeddedInTheImage_IsNotAttached()
    {
        var context = Deploy.Global(WdsPreset(preset: p =>
        {
            p.Unattend.Enabled = true;
            p.Unattend.EmbedInImage = true;
        }));

        var steps = Plan(context);

        Assert.False(steps.WritesOutputFile(ImageUnattend));
        Assert.Contains("NTL-WDS-015", context.Codes(IssueSeverity.Info));
    }

    [Fact]
    public void BootImage_DefaultsToTheAdkKit()
    {
        var context = Deploy.Global(
            WdsPreset(w => w.ImportBootImage = true, p => p.Deployment.Network.Enabled = true),
            tools: FakeAdkTools.Full);

        var steps = Plan(context);

        var script = steps.OutputFile(BootScript);
        Assert.Equal(TextFileEncoding.Utf8Bom, script.Encoding);
        Assert.Contains("[string]$ImagePath = 'C:\\NTLike\\Output\\NetworkKit\\Media\\sources\\boot.wim',", script.Content, StringComparison.Ordinal);
        Assert.Contains("[string]$ImageName = 'NTLike WinPE (x64)',", script.Content, StringComparison.Ordinal);
        Assert.Contains("[string]$FileName = 'ntlike-winpe-x64.wim',", script.Content, StringComparison.Ordinal);
        Assert.Contains("$architectures = @('x64uefi')", script.Content, StringComparison.Ordinal);
        Assert.Contains("BootFolder       = 'x64'", script.Content, StringComparison.Ordinal);
        Assert.Contains("FromInstallMedia = $false", script.Content, StringComparison.Ordinal);
        Assert.Contains("Import-WdsBootImage @import", script.Content, StringComparison.Ordinal);
        Assert.Contains("'/Set-Server', ('/BootImage:' + $relative), ('/Architecture:' + $architecture)", script.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("NTL-WDS-006", context.Codes());
        Assert.True(steps.FindIndex(s => s.Id.Contains(":net-kit-iso:", StringComparison.Ordinal)) < steps.FindIndex(s => s.Id.Contains(":wds-scripts:", StringComparison.Ordinal)));
    }

    [Fact]
    public void BootImage_FromTheInstallMedia_IsDiscouraged()
    {
        var context = Deploy.Global(WdsPreset(w => w.ImportBootImage = true));

        var steps = Plan(context);

        var script = steps.OutputFile(BootScript).Content;
        Assert.Contains("[string]$ImagePath = 'C:\\NTLike\\Media\\sources\\boot.wim',", script, StringComparison.Ordinal);
        Assert.Contains("FromInstallMedia = $true", script, StringComparison.Ordinal);
        Assert.Contains("NTL-WDS-006", context.Codes(IssueSeverity.Warning));
        Assert.Contains("WDS bloque le boot.wim des supports Windows 11", steps.OutputFile(@"WDS\README.md").Content, StringComparison.Ordinal);
    }

    [Fact]
    public void BootImage_KitBuiltFromTheMedia_IsDiscouraged()
    {
        var context = Deploy.Global(WdsPreset(w => w.ImportBootImage = true, p => p.Deployment.Network.Enabled = true));

        var steps = Plan(context);

        Assert.Contains("'C:\\NTLike\\Output\\NetworkKit\\Media\\sources\\boot.wim'", steps.OutputFile(BootScript).Content, StringComparison.Ordinal);
        Assert.Contains(context.Issues, i => i.Code == "NTL-WDS-006" && i.Path == "Deployment.Network.KitImageSource");
    }

    [Fact]
    public void BootImage_WithoutAnySource_IsSkippedWithAWarning()
    {
        var context = Deploy.Global(WdsPreset(w => w.ImportBootImage = true), TestContexts.WimRequest());

        var steps = Plan(context);

        Assert.False(steps.WritesOutputFile(BootScript));
        Assert.True(steps.WritesOutputFile(InstallScript));
        Assert.Contains("NTL-WDS-011", context.Codes(IssueSeverity.Warning));
    }

    [Theory]
    [InlineData(@"D:\WinPE\boot.iso")]
    [InlineData(@"D:\WinPE\absent.wim")]
    public void BootImage_CustomPath_IsValidated(string path)
    {
        var context = Deploy.Global(WdsPreset(w =>
        {
            w.ImportBootImage = true;
            w.BootImagePath = path;
        }), inputs: new InMemoryPlanInputs());

        var steps = Plan(context);

        Assert.False(steps.WritesOutputFile(BootScript));
        Assert.Contains("NTL-WDS-011", context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void BootImage_CustomPath_IsUsed()
    {
        var context = Deploy.Global(WdsPreset(w =>
        {
            w.ImportBootImage = true;
            w.BootImagePath = @"{preset}\WinPE\boot.wim";
            w.BootImageName = "WinPE atelier";
        }));

        var steps = Plan(context);

        var script = steps.OutputFile(BootScript).Content;
        Assert.Contains("[string]$ImagePath = 'C:\\NTLike\\WinPE\\boot.wim',", script, StringComparison.Ordinal);
        Assert.Contains("[string]$ImageName = 'WinPE atelier',", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ClientAnswerFile_HoldsTheAccount_OnlyWithTheOverride()
    {
        var context = Deploy.Global(WdsPreset(w =>
        {
            w.ConfigureClientUnattend = true;
            w.AllowHandsFreeOverride = true;
            w.ClientDomain = "CORP";
            w.ClientUsername = "svc-wds";
            w.ClientPassword = SecretValue.FromPlain("Wds-Secret-42");
        }));

        var steps = Plan(context);

        var xml = steps.OutputFile(ClientXml);
        Assert.True(xml.Sensitive);
        Assert.Contains("<Username>svc-wds</Username>", xml.Content, StringComparison.Ordinal);
        Assert.Contains("<Password>Wds-Secret-42</Password>", xml.Content, StringComparison.Ordinal);
        Assert.DoesNotContain(steps.ActionsOf<WriteTextFileAction>().Where(a => !a.Sensitive), a => a.Content.Contains("Wds-Secret-42", StringComparison.Ordinal));
        Assert.Contains("if (-not $true) { throw $message }", steps.OutputFile(ClientScript).Content, StringComparison.Ordinal);
        Assert.Contains("NTL-WDS-004", context.Codes(IssueSeverity.Warning));
        Deploy.AssertPowerShell51(("client", steps.OutputFile(ClientScript).Content));
    }

    [Fact]
    public void ClientAnswerFile_SelectsTheImage_WithoutCredentials_AndNeverEnablesHandsFree()
    {
        var context = Deploy.Global(WdsPreset(w =>
        {
            w.ConfigureClientUnattend = true;
            w.ClientDomain = "CORP";
            w.ClientUsername = "svc-wds";
            w.ClientPassword = SecretValue.FromPlain("Wds-Secret-42");
        }));

        var steps = Plan(context);

        var xml = steps.OutputFile(ClientXml);
        Assert.False(xml.Sensitive);
        Assert.DoesNotContain("Wds-Secret-42", xml.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("svc-wds", xml.Content, StringComparison.Ordinal);
        Assert.DoesNotContain(steps.ActionsOf<WriteTextFileAction>(), a => a.Content.Contains("Wds-Secret-42", StringComparison.Ordinal));

        var script = steps.OutputFile(ClientScript).Content;
        Assert.Contains("[string]$AnswerFile = 'C:\\NTLike\\Output\\WDS\\NTLike-WdsClient.xml',", script, StringComparison.Ordinal);
        Assert.Contains("'/Set-Server', '/WdsUnattend', '/Policy:Enabled', ('/File:WdsClientUnattend\\' + $Settings.FileName)", script, StringComparison.Ordinal);
        Assert.Contains("$handsFree = Show-NtlikeHandsFreeState", script, StringComparison.Ordinal);
        Assert.Contains("EnableHandsFree = $false", script, StringComparison.Ordinal);
        Assert.DoesNotContain("$Force", script, StringComparison.Ordinal);
        Assert.All(RegistryWrites, w => Assert.DoesNotContain(w, script, StringComparison.OrdinalIgnoreCase));

        Assert.Contains("NTL-WDS-004", context.Codes(IssueSeverity.Warning));
        Assert.Contains("if (-not $false) { throw $message }", script, StringComparison.Ordinal);
        Assert.Contains("NTL-WDS-013", context.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void HandsFreeOverride_IsOnlyAppliedWithForce_BehindAProminentWarning()
    {
        var context = Deploy.Global(WdsPreset(w =>
        {
            w.ConfigureClientUnattend = true;
            w.AllowHandsFreeOverride = true;
            w.ImportBootImage = true;
        }));

        var steps = Plan(context);

        var script = steps.OutputFile(ClientScript).Content;
        Assert.Contains("[System.Management.Automation.PSCredential]$Credential,\r\n    [switch]$Force\r\n)", script, StringComparison.Ordinal);
        Assert.Contains("EnableHandsFree = [bool]$Force", script, StringComparison.Ordinal);
        var guard = script.IndexOf("if ($Settings.EnableHandsFree) {", StringComparison.Ordinal);
        var warning = script.IndexOf("Write-Warning 'ACTIVATION DU MODE MAINS LIBRES WDS", StringComparison.Ordinal);
        var write = script.IndexOf("New-ItemProperty -LiteralPath $handsFreeKey -Name 'AllowHandsFreeFunctionality' -PropertyType DWord -Value 1 -Force", StringComparison.Ordinal);
        Assert.True(guard > 0 && guard < warning && warning < write);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(script, "New-ItemProperty"));
        Assert.Contains("Restart-Service -Name 'WDSServer'", script, StringComparison.Ordinal);
        Assert.Contains("NTL-WDS-002", context.Codes(IssueSeverity.Warning));
        Assert.Contains("-Force` écrit la valeur 1", steps.OutputFile(@"WDS\README.md").Content, StringComparison.Ordinal);

        foreach (var other in new[] { InstallScript, BootScript })
        {
            var content = steps.OutputFile(other).Content;
            Assert.All(RegistryWrites, w => Assert.DoesNotContain(w, content, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void HandsFreeOverride_WithoutClientAnswerFile_IsIgnored()
    {
        var context = Deploy.Global(WdsPreset(w => w.AllowHandsFreeOverride = true));

        var steps = Plan(context);

        Assert.Contains("NTL-WDS-003", context.Codes(IssueSeverity.Warning));
        Assert.All(Scripts(steps), s => Assert.All(RegistryWrites, w => Assert.DoesNotContain(w, s.Content, StringComparison.OrdinalIgnoreCase)));
    }

    public static TheoryData<bool, bool, bool, bool> Combinations()
    {
        var data = new TheoryData<bool, bool, bool, bool>();
        foreach (var client in new[] { false, true })
        {
            foreach (var overrideHandsFree in new[] { false, true })
            {
                foreach (var boot in new[] { false, true })
                {
                    foreach (var run in new[] { false, true })
                    {
                        data.Add(client, overrideHandsFree, boot, run);
                    }
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Combinations))]
    public void Scripts_NeverWriteTheHandsFreeValue_WithoutTheOverride_AndNtlikeNeverPassesForce(bool client, bool overrideHandsFree, bool boot, bool run)
    {
        var context = Deploy.Global(WdsPreset(w =>
        {
            w.ConfigureClientUnattend = client;
            w.AllowHandsFreeOverride = overrideHandsFree;
            w.ImportBootImage = boot;
            w.RunImport = run;
        }));

        var steps = Plan(context);

        var scripts = Scripts(steps);
        Assert.NotEmpty(scripts);
        foreach (var script in scripts)
        {
            Assert.DoesNotContain("AllowHandsFreeDeployment", script.Content, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Get-ItemProperty -LiteralPath $key -Name 'AllowHandsFreeFunctionality'", script.Content, StringComparison.Ordinal);
            var mayWrite = overrideHandsFree && client && script.Path.EndsWith(ClientScript, StringComparison.OrdinalIgnoreCase);
            if (!mayWrite)
            {
                Assert.All(RegistryWrites, w => Assert.DoesNotContain(w, script.Content, StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain("$Force", script.Content, StringComparison.Ordinal);
            }
        }

        var runs = steps.Named("wds-run");
        Assert.Equal(run ? scripts.Count : 0, runs.Count);
        foreach (var action in runs.ActionsOf<PowerShellAction>())
        {
            Assert.DoesNotContain("-Force", action.Script, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void RunImport_RunsTheScripts_AfterTheKitIsPublished()
    {
        var context = Deploy.Global(
            WdsPreset(
                w =>
                {
                    w.ImportBootImage = true;
                    w.ConfigureClientUnattend = true;
                    w.RunImport = true;
                },
                p =>
                {
                    p.Deployment.Network.Enabled = true;
                    p.Deployment.Network.PublishToShare = true;
                }),
            tools: FakeAdkTools.Full);

        var steps = Plan(context);

        var runs = steps.Named("wds-run");
        Assert.Equal(3, runs.Count);
        Assert.All(runs, r =>
        {
            Assert.Equal(FailurePolicy.Continue, r.OnFailure);
            Assert.True(r.IsLongRunning);
        });
        var scripts = runs.ActionsOf<PowerShellAction>().Select(a => a.Script).ToList();
        Assert.Equal("$ErrorActionPreference = 'Stop'\r\n& 'C:\\NTLike\\Output\\WDS\\Import-NtlikeInstallImage.ps1' -Replace\r\n", scripts[0]);
        Assert.Equal("$ErrorActionPreference = 'Stop'\r\n& 'C:\\NTLike\\Output\\WDS\\Import-NtlikeBootImage.ps1' -Replace\r\n", scripts[1]);
        Assert.Contains("1. `.\\Import-NtlikeBootImage.ps1` ; avec `-SetAsDefault`,", steps.OutputFile(@"WDS\README.md").Content, StringComparison.Ordinal);
        Assert.Equal("$ErrorActionPreference = 'Stop'\r\n& 'C:\\NTLike\\Output\\WDS\\Set-NtlikeWdsClientUnattend.ps1'\r\n", scripts[2]);

        var names = steps.Names().ToList();
        Assert.True(names.IndexOf("net-publish") < names.IndexOf("wds-run"));
        Assert.True(names.IndexOf("wds-scripts") < names.IndexOf("net-publish"));
        Assert.Equal("wds-run", names[^1]);
        PlanAssert.WellFormed(steps, context.Issues);
        Deploy.AssertPowerShell51(scripts.Select((s, i) => ("run" + i, s)).ToArray());
    }

    [Fact]
    public void Remoting_TargetsTheServer()
    {
        var context = Deploy.Global(WdsPreset(w =>
        {
            w.Server = "wds01.corp.example";
            w.UseRemoting = true;
            w.StagingPath = @"D:\Staging NTLike";
        }));

        var steps = Plan(context);

        var script = steps.OutputFile(InstallScript).Content;
        Assert.Contains("[string]$Server = 'wds01.corp.example',", script, StringComparison.Ordinal);
        Assert.Contains("[bool]$UseRemoting = $true,", script, StringComparison.Ordinal);
        Assert.Contains("[string]$StagingPath = 'D:\\Staging NTLike',", script, StringComparison.Ordinal);
        Assert.Contains("Copy-Item -LiteralPath $source -Destination $destination -ToSession $session -Force", script, StringComparison.Ordinal);
        Assert.Contains("Invoke-Command -Session $session -ScriptBlock $Work -ArgumentList $Settings", script, StringComparison.Ordinal);
        Assert.DoesNotContain("NTL-WDS-008", context.Codes());
    }

    [Fact]
    public void RemoteServer_WithoutRemoting_IsRunThroughRemoting()
    {
        var context = Deploy.Global(WdsPreset(w =>
        {
            w.Server = "wds01";
            w.RunImport = true;
        }));

        var steps = Plan(context);

        Assert.Contains("wds01", Assert.Single(steps.Named("wds-run").ActionsOf<PowerShellAction>()).Script + steps.OutputFile(InstallScript).Content, StringComparison.Ordinal);
        Assert.Contains("$UseRemoting", steps.OutputFile(InstallScript).Content, StringComparison.Ordinal);
        Assert.Contains("NTL-WDS-007", context.Codes(IssueSeverity.Warning));
    }

    [Theory]
    [InlineData("wds01", false)]
    [InlineData(null, true)]
    public void IncompleteRemoting_IsReported(string? server, bool useRemoting)
    {
        var context = Deploy.Global(WdsPreset(w =>
        {
            w.Server = server;
            w.UseRemoting = useRemoting;
        }));

        var steps = Plan(context);

        Assert.Contains("NTL-WDS-008", context.Codes(IssueSeverity.Warning));
        Assert.Contains("[bool]$UseRemoting = $false,", steps.OutputFile(InstallScript).Content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ImageGroup", "Groupe/NTLike", "NTL-WDS-010")]
    [InlineData("Server", "wds 01", "NTL-WDS-010")]
    [InlineData("StagingPath", @"\\srv\share", "NTL-WDS-014")]
    [InlineData("StagingPath", "Staging", "NTL-WDS-014")]
    public void InvalidSettings_StopTheScripts(string option, string value, string code)
    {
        var context = Deploy.Global(WdsPreset(w =>
        {
            switch (option)
            {
                case "ImageGroup":
                    w.ImageGroup = value;
                    break;
                case "Server":
                    w.Server = value;
                    w.UseRemoting = true;
                    break;
                default:
                    w.StagingPath = value;
                    break;
            }
        }));

        Assert.Empty(Plan(context));
        Assert.Contains(code, context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void AllScripts_AreWindowsPowerShell51()
    {
        var plain = Plan(Deploy.Global(
            WdsPreset(
                w =>
                {
                    w.ImportBootImage = true;
                    w.ConfigureClientUnattend = true;
                    w.IncludeBiosClients = true;
                },
                p => p.Unattend.Enabled = true)));
        var forced = Plan(Deploy.Global(WdsPreset(w =>
        {
            w.ConfigureClientUnattend = true;
            w.AllowHandsFreeOverride = true;
            w.Server = "wds01";
            w.UseRemoting = true;
        })));

        Deploy.AssertPowerShell51(
            ("install", plain.OutputFile(InstallScript).Content),
            ("boot", plain.OutputFile(BootScript).Content),
            ("client", plain.OutputFile(ClientScript).Content),
            ("client-override", forced.OutputFile(ClientScript).Content),
            ("install-remote", forced.OutputFile(InstallScript).Content));
        Assert.Contains("[bool]$IncludeBiosClients = $true,", plain.OutputFile(ClientScript).Content, StringComparison.Ordinal);
        Assert.Contains("[bool]$IncludeBiosClients = $true,", plain.OutputFile(BootScript).Content, StringComparison.Ordinal);
    }
}
