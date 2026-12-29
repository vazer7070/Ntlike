using Ntlike.Core.Catalog;
using Ntlike.Core.Deployment;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Deployment;

public class DeploymentPlannerTests
{
    /// <summary>Preset qui active toutes les intégrations et tous leurs artefacts.</summary>
    private static Preset Everything(bool embedPassword = false) => Deploy.Preset(p =>
    {
        var fog = p.Deployment.Fog;
        fog.Enabled = true;
        fog.ServerUrl = "https://fog.example.test/fog";
        fog.ClientMsiPath = @"D:\Sources\FOG\fog-agent-x64.msi";
        fog.CaFingerprint = new string('c', 64);
        fog.AgentEnrollmentToken = SecretValue.FromPlain("enroll-42");
        fog.GenerateIpxeMenu = true;
        fog.GenerateSnapins = true;
        p.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Msi, Source = @"D:\Sources\7z.msi" });

        var wds = p.Deployment.Wds;
        wds.Enabled = true;
        wds.ImportBootImage = true;
        wds.ConfigureClientUnattend = true;
        wds.RunImport = true;

        var network = p.Deployment.Network;
        network.Enabled = true;
        network.SharePath = @"\\srv-deploy\NTLikeDeploy$";
        network.ShareUser = @"CORP\svc-deploy";
        network.UseBootEx = true;
        network.PublishToShare = true;
        if (embedPassword)
        {
            network.EmbedSharePassword = true;
            network.SharePassword = SecretValue.FromPlain("Lecture-Seule-1");
        }

        p.Unattend.Enabled = true;
    });

    [Fact]
    public void CreateArtifacts_OrdersTheIntegrations_AndIsWellFormed()
    {
        var context = Deploy.Global(Everything(), tools: FakeAdkTools.Full);

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        var names = steps.Names().ToList();
        Assert.True(names.IndexOf("net-readme") < names.IndexOf("fog-capture-kit"));
        Assert.True(names.IndexOf("fog-capture-kit") < names.IndexOf("fog-ipxe"));
        Assert.True(names.IndexOf("fog-ipxe") < names.IndexOf("fog-snapin"));
        Assert.True(names.IndexOf("fog-snapins-manifest") < names.IndexOf("wds-scripts"));
        Assert.True(names.IndexOf("wds-scripts") < names.IndexOf("net-publish"));
        Assert.True(names.IndexOf("net-publish") < names.IndexOf("wds-run"));
        Assert.All(steps.Where(s => s.Id.Split(':')[1].Split('-')[0] is "net" or "fog" or "wds"), s => Assert.Equal(PlanPhase.Artifacts, s.Phase));
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void CreateArtifacts_WritesEveryFileWithTheRightEncoding()
    {
        var context = Deploy.Global(Everything(), tools: FakeAdkTools.Full);

        var files = DeploymentPlanner.CreateArtifacts(context).ActionsOf<WriteTextFileAction>().ToList();

        Assert.NotEmpty(files);
        var scripts = new List<(string Name, string Script)>();
        foreach (var file in files)
        {
            Assert.DoesNotContain("@@", file.Content);
            switch (WinPath.GetExtension(file.Path).ToLowerInvariant())
            {
                case ".cmd":
                    Assert.Equal(TextFileEncoding.Ascii, file.Encoding);
                    ScriptChecks.AssertBatchFile(file.Content);
                    break;
                case ".ps1":
                    Assert.Equal(TextFileEncoding.Utf8Bom, file.Encoding);
                    Deploy.AssertCrlf(file.Content);
                    scripts.Add((WinPath.GetFileName(file.Path), file.Content));
                    break;
                case ".ipxe":
                    Assert.Equal(TextFileEncoding.Ascii, file.Encoding);
                    Deploy.AssertLf(file.Content);
                    Assert.All(file.Content, c => Assert.True(c < 128));
                    break;
                case ".txt" when file.Path.Contains(@"\Scripts\diskpart-", StringComparison.OrdinalIgnoreCase):
                    Assert.Equal(TextFileEncoding.Ascii, file.Encoding);
                    ScriptChecks.AssertBatchFile(file.Content);
                    break;
                case ".md":
                    Assert.Equal(TextFileEncoding.Utf8Bom, file.Encoding);
                    break;
                case ".xml":
                case ".json":
                    Assert.Equal(TextFileEncoding.Utf8, file.Encoding);
                    break;
            }
        }

        Assert.Equal(5, scripts.Count);
        Deploy.AssertPowerShell51([.. scripts]);
    }

    [Fact]
    public void CreateArtifacts_FlagsOnlyTheFilesThatHoldSecrets()
    {
        var context = Deploy.Global(Everything(embedPassword: true), tools: FakeAdkTools.Full);

        var files = DeploymentPlanner.CreateArtifacts(context).ActionsOf<WriteTextFileAction>().ToList();

        var withPassword = files.Where(f => f.Content.Contains("Lecture-Seule-1", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, withPassword.Count);
        Assert.All(withPassword, f => Assert.True(f.Sensitive));
        Assert.All(withPassword, f => Assert.EndsWith("startnet.cmd", f.Path, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(files, f => f.Content.Contains("enroll-42", StringComparison.Ordinal));
        Assert.All(files.Where(f => f.Path.Contains(@"\WDS\", StringComparison.Ordinal)), f => Assert.False(f.Sensitive));
    }

    [Fact]
    public void ApplyToImage_AndCreateArtifacts_AreIndependentOfEachOther()
    {
        var preset = Everything();
        var edition = TestContexts.Create(preset, tools: FakeAdkTools.Full);

        var imageSteps = DeploymentPlanner.ApplyToImage(edition).ToList();

        Assert.All(imageSteps, s => Assert.StartsWith("install#1:", s.Id, StringComparison.Ordinal));
        var hook = Assert.Single(edition.Contributions.SetupCompleteHooks);
        Assert.True(hook.ContainsSecret);
        edition.EndEdition();
        var artifacts = DeploymentPlanner.CreateArtifacts(edition).ToList();
        Assert.DoesNotContain(artifacts, s => s.Id.StartsWith("install#", StringComparison.Ordinal));
        Assert.Null(edition.Target);
    }

    [Fact]
    public void Templates_AreAllEmbedded()
    {
        foreach (var name in new[]
        {
            "Fog-PrepareCapture.ps1", "Fog-ModelDrivers.ps1", "Fog-DriversHook.ps1", "Wds-ClientCommon.ps1", "Wds-ServerCommon.ps1", "Wds-ImportInstallImage.ps1",
            "Wds-ImportBootImage.ps1", "Wds-ClientUnattend.ps1", "Wds-HandsFreeOverride.ps1",
        })
        {
            var text = EmbeddedTemplates.ReadText("Deployment/" + name);
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.DoesNotContain("VBScript", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("wmic", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("cscript", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Layout_PlacesArtifactsUnderTheOutputFolder()
    {
        var layout = new WorkspaceLayout(@"C:\NTLike");

        Assert.Equal(@"C:\NTLike\Output\FOG\CaptureKit", DeploymentLayout.FogCaptureKitDirectory(layout));
        Assert.Equal(@"C:\NTLike\Output\FOG\Ipxe", DeploymentLayout.FogIpxeDirectory(layout));
        Assert.Equal(@"C:\NTLike\Output\FOG\Snapins", DeploymentLayout.FogSnapinsDirectory(layout));
        Assert.Equal(@"C:\NTLike\Output\WDS", DeploymentLayout.WdsDirectory(layout));
        Assert.Equal(@"C:\NTLike\Output\NetworkKit\Share", DeploymentLayout.NetworkKitShareDirectory(layout));
        Assert.Equal(@"C:\NTLike\Output\NetworkKit\Media\sources\boot.wim", DeploymentLayout.NetworkKitBootImage(layout));
        Assert.Equal(@"C:\NTLike\Output\NetworkKit\NTLike-WinPE.iso", DeploymentLayout.NetworkKitIso(layout));
        Assert.Equal(@"Images\install.wim", DeploymentLayout.ShareImageRelativePath(new NetworkDeployOptions()));
        Assert.Equal(@"Win11\Poste.wim", DeploymentLayout.ShareImageRelativePath(new NetworkDeployOptions { ImageFileName = "/Win11/Poste.wim" }));
    }
}
