using System.Text.Json;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Deployment.Fog;

public class FogArtifactsPlannerTests
{
    private static Preset FogPreset(Action<Preset>? configure = null) => Deploy.Preset(p =>
    {
        p.Deployment.Fog.Enabled = true;
        p.Deployment.Fog.ServerUrl = "https://fog.example.test/fog";
        p.Deployment.Fog.InstallClient = false;
        configure?.Invoke(p);
    });

    [Fact]
    public void Disabled_ProducesNoArtifact()
    {
        var context = Deploy.Global(Deploy.Preset());

        Assert.Empty(DeploymentPlanner.CreateArtifacts(context));
    }

    [Fact]
    public void CaptureKit_ContainsTheSysprepAnswerFile_TheScript_TheImageDefinitionAndAReadme()
    {
        var context = Deploy.Global(FogPreset());

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        var step = Assert.Single(steps.Named("fog-capture-kit"));
        Assert.Equal(PlanPhase.Artifacts, step.Phase);
        Assert.Contains(steps.ActionsOf<CreateDirectoryAction>(), a => a.Path == Deploy.Output + @"\FOG\CaptureKit");
        Assert.Equal(TextFileEncoding.Utf8, steps.OutputFile(@"FOG\CaptureKit\unattend-sysprep.xml").Encoding);

        var script = steps.OutputFile(@"FOG\CaptureKit\prepare-capture.ps1");
        Assert.Equal(TextFileEncoding.Utf8Bom, script.Encoding);
        Assert.False(script.Sensitive);
        Deploy.AssertCrlf(script.Content);
        Assert.DoesNotContain("@@", script.Content);
        Assert.Contains("[string]$FogServer = 'https://fog.example.test/fog',", script.Content, StringComparison.Ordinal);
        Assert.Contains("[string]$ImageName = 'Poste NTLike',", script.Content, StringComparison.Ordinal);
        Assert.Contains("'/generalize /oobe ' + $mode + ' /unattend:\"' + $AnswerFile + '\"'", script.Content, StringComparison.Ordinal);
        Assert.Contains("$AnswerFile = Join-Path $PSScriptRoot 'unattend-sysprep.xml'", script.Content, StringComparison.Ordinal);
        Assert.Contains("key.pem", script.Content, StringComparison.Ordinal);
        Assert.Contains("FOGService", script.Content, StringComparison.Ordinal);
        Assert.Contains("NTLIKE_FOG_TOKEN", script.Content, StringComparison.Ordinal);
        Assert.Contains("[Security.Principal.WindowsIdentity]::GetCurrent().User.Value -eq 'S-1-5-18'", script.Content, StringComparison.Ordinal);

        using var definition = JsonDocument.Parse(steps.OutputFile(@"FOG\CaptureKit\fog-image.json").Content);
        Assert.Equal("Poste NTLike", definition.RootElement.GetProperty("name").GetString());

        var readme = steps.OutputFile(@"FOG\CaptureKit\README.md");
        Assert.Equal(TextFileEncoding.Utf8Bom, readme.Encoding);
        Assert.Contains("sysprep /generalize /oobe /shutdown /unattend:", readme.Content, StringComparison.Ordinal);
        Assert.Contains("**Ne lancez jamais ce script, ni sysprep, depuis un snapin FOG, une tâche planifiée SYSTEM ou `SetupComplete.cmd`.**", readme.Content, StringComparison.Ordinal);
        Assert.Contains("Windows 11 24H2 et 25H2 et sur Windows Server 2025", readme.Content, StringComparison.Ordinal);
        Assert.Contains("`start= delayed-auto` pour `FOGService`", readme.Content, StringComparison.Ordinal);
        Assert.Contains("Il ne l'écrit que dans `ControlSet001`", readme.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("Ce preset demande le système 99", readme.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void CaptureKit_ForTheOtherSystem_ExplainsThatNoNameIsWritten()
    {
        var context = Deploy.Global(FogPreset(p => p.Deployment.Fog.OsId = FogOperatingSystems.Other));

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        using var definition = JsonDocument.Parse(steps.OutputFile(@"FOG\CaptureKit\fog-image.json").Content);
        Assert.Equal(99, definition.RootElement.GetProperty("osID").GetInt32());
        Assert.Contains("**Ce preset demande le système 99** : corrigez `deployment.fog.osId`", steps.OutputFile(@"FOG\CaptureKit\README.md").Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Snapins_NeverRunSysprep()
    {
        var context = Deploy.Global(FogPreset(p =>
        {
            p.Deployment.Fog.GenerateCaptureKit = false;
            p.Deployment.Fog.GenerateSnapins = true;
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Généralisation", Kind = SoftwareKind.Command, Arguments = "sysprep.exe /generalize /oobe /shutdown", Order = 1 });
            p.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Msi, Source = @"D:\Sources\7z.msi", Order = 2 });
        }));

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        Assert.Single(steps.Named("fog-snapin"));
        var issue = Assert.Single(context.Issues, i => i.Code == "NTL-FOG-020");
        Assert.Contains("Généralisation", issue.Message, StringComparison.Ordinal);
        Assert.Contains("compte SYSTEM", issue.Message, StringComparison.Ordinal);
        Assert.Contains("n'y lancez pas sysprep", steps.OutputFile(@"FOG\Snapins\README.md").Content, StringComparison.Ordinal);
    }

    [Fact]
    public void CaptureKit_WithPasswordsInTheAnswerFile_IsMarkedSensitive()
    {
        var context = Deploy.Global(FogPreset(p =>
        {
            p.Unattend.Enabled = true;
            p.Unattend.AdministratorPassword = SecretValue.FromPlain("P@ssw0rd!");
        }));

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        var answer = steps.OutputFile(@"FOG\CaptureKit\unattend-sysprep.xml");
        Assert.True(answer.Sensitive);
        Assert.Contains("$AnswerFileIsSensitive = $true", steps.OutputFile(@"FOG\CaptureKit\prepare-capture.ps1").Content, StringComparison.Ordinal);
        Assert.Contains("NTL-FOG-021", context.Codes(IssueSeverity.Warning));
        Assert.Contains("- Il contient des mots de passe ou des identifiants, en clair ou simplement encodés : protégez ce kit.\n", steps.OutputFile(@"FOG\CaptureKit\README.md").Content, StringComparison.Ordinal);
    }

    [Fact]
    public void CaptureKit_ExplainsWhatTheDeployedMachinesDoNotGet()
    {
        string Readme(Action<Preset> configure) =>
            DeploymentPlanner.CreateArtifacts(Deploy.Global(FogPreset(configure))).ToList().OutputFile(@"FOG\CaptureKit\README.md").Content;

        var plain = Readme(_ => { });
        Assert.Contains("ne sont pas exécutés de nouveau sur les postes déployés", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("les postes déployés ne seront pas joints", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("Le modèle de nom du preset", plain, StringComparison.Ordinal);

        var combined = Readme(p =>
        {
            p.Domain.Mode = DomainJoinMode.PostSetup;
            p.Unattend.Enabled = true;
            p.Unattend.ComputerNameMode = ComputerNameMode.Pattern;
            p.Unattend.ComputerName = "PC-{SERIAL}";
        });
        Assert.Contains("**Jonction au domaine : les postes déployés ne seront pas joints.**", combined, StringComparison.Ordinal);
        Assert.Contains("- Le modèle de nom du preset n'est appliqué qu'à la machine de référence", combined, StringComparison.Ordinal);

        var kept = Readme(p => p.PostSetup.DeletePayloadWhenDone = false);
        Assert.Contains(@"supprimez `%SystemRoot%\Setup\NTLike\Scripts\PostSetup.ps1` de la machine de référence", kept, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "le script ajoute cette suppression à `SetupComplete.cmd`")]
    [InlineData(false, "Le preset a désactivé son nettoyage (`postSetup.cleanupAnswerFiles`)")]
    public void CaptureKit_FollowsTheAnswerFileCleanupOfThePreset(bool cleanup, string explanation)
    {
        var steps = DeploymentPlanner.CreateArtifacts(Deploy.Global(FogPreset(p => p.PostSetup.CleanupAnswerFiles = cleanup))).ToList();

        Assert.Contains($"$CleanAnswerFiles = ${(cleanup ? "true" : "false")}", steps.OutputFile(@"FOG\CaptureKit\prepare-capture.ps1").Content, StringComparison.Ordinal);
        Assert.Contains(explanation, steps.OutputFile(@"FOG\CaptureKit\README.md").Content, StringComparison.Ordinal);
    }

    [Fact]
    public void CaptureKit_CustomAnswerFile_IsCopied()
    {
        var inputs = new InMemoryPlanInputs().AddText(@"D:\Presets\sysprep.xml", "<unattend xmlns=\"urn:schemas-microsoft-com:unattend\" />");
        var context = Deploy.Global(FogPreset(p => p.Unattend.CustomAnswerFile = @"D:\Presets\sysprep.xml"), inputs: inputs);

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        var copy = Assert.Single(steps.ActionsOf<CopyAction>(), c => c.Destination.EndsWith("unattend-sysprep.xml", StringComparison.Ordinal));
        Assert.Equal(@"D:\Presets\sysprep.xml", copy.Source);
        Assert.False(steps.WritesOutputFile(@"FOG\CaptureKit\unattend-sysprep.xml"));
    }

    [Fact]
    public void CaptureKit_MissingCustomAnswerFile_IsAnError()
    {
        var context = Deploy.Global(FogPreset(p => p.Unattend.CustomAnswerFile = @"D:\Presets\absent.xml"), inputs: new InMemoryPlanInputs());

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        Assert.Empty(steps.Named("fog-capture-kit"));
        Assert.Contains("NTL-FOG-028", context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void CaptureScript_IsWindowsPowerShell51()
    {
        var plain = DeploymentPlanner.CreateArtifacts(Deploy.Global(FogPreset())).ToList();
        var delayed = DeploymentPlanner.CreateArtifacts(Deploy.Global(FogPreset(p =>
        {
            p.Deployment.Fog.DelayClientUntilSetupComplete = false;
            p.Deployment.Fog.AllowInsecureHttp = true;
            p.Deployment.Fog.ServerUrl = "http://fog.example.test/fog";
        }))).ToList();

        Deploy.AssertPowerShell51(
            ("capture", plain.OutputFile(@"FOG\CaptureKit\prepare-capture.ps1").Content),
            ("capture-http", delayed.OutputFile(@"FOG\CaptureKit\prepare-capture.ps1").Content));
    }

    [Fact]
    public void IpxeEntry_BootsTheKitThroughWimboot_AndReturnsToTheMenu()
    {
        var context = Deploy.Global(FogPreset(p =>
        {
            p.Deployment.Fog.GenerateCaptureKit = false;
            p.Deployment.Fog.GenerateIpxeMenu = true;
        }));

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        var script = steps.OutputFile(@"FOG\Ipxe\ntlike-winpe.ipxe");
        Assert.Equal(TextFileEncoding.Ascii, script.Encoding);
        Deploy.AssertLf(script.Content);
        Assert.Equal(
            "kernel ${boot-url}/service/ipxe/wimboot\n"
            + "initrd ${boot-url}/ntlike/BCD BCD\n"
            + "initrd ${boot-url}/ntlike/boot.sdi boot.sdi\n"
            + "initrd ${boot-url}/ntlike/boot.wim boot.wim\n"
            + "boot || goto MENU\n",
            script.Content);

        using var entry = JsonDocument.Parse(steps.OutputFile(@"FOG\Ipxe\pxemenuoptions.json").Content);
        Assert.Equal("ntlike.winpe", entry.RootElement.GetProperty("name").GetString());
        Assert.True(FogIpxe.EndsWithBootOrMenu(entry.RootElement.GetProperty("params").GetString()!));

        var readme = steps.OutputFile(@"FOG\Ipxe\README.md").Content;
        Assert.Contains("| `BCD` |", readme, StringComparison.Ordinal);
        Assert.Contains("| `boot.sdi` |", readme, StringComparison.Ordinal);
        Assert.Contains("| `boot.wim` |", readme, StringComparison.Ordinal);
        Assert.Contains("NTL-FOG-022", context.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void IpxeEntry_ListsTheKitFilesToHost_WhenTheKitIsBuilt()
    {
        var context = Deploy.Global(
            FogPreset(p =>
            {
                p.Deployment.Fog.GenerateCaptureKit = false;
                p.Deployment.Fog.GenerateIpxeMenu = true;
                p.Deployment.Fog.IpxeFilesBaseUrl = "http://files.example.test/kit/";
                p.Deployment.Network.Enabled = true;
            }),
            tools: FakeAdkTools.Full);

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        Assert.StartsWith("kernel ${boot-url}/service/ipxe/wimboot\ninitrd http://files.example.test/kit/BCD BCD\n", steps.OutputFile(@"FOG\Ipxe\ntlike-winpe.ipxe").Content, StringComparison.Ordinal);
        var readme = steps.OutputFile(@"FOG\Ipxe\README.md").Content;
        Assert.Contains(@"C:\NTLike\Output\NetworkKit\Media\Boot\BCD", readme, StringComparison.Ordinal);
        Assert.Contains(@"C:\NTLike\Output\NetworkKit\Media\Boot\boot.sdi", readme, StringComparison.Ordinal);
        Assert.Contains(@"C:\NTLike\Output\NetworkKit\Media\sources\boot.wim", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("NTL-FOG-022", context.Codes());
        Assert.DoesNotContain("NTL-FOG-029", context.Codes());
    }

    [Fact]
    public void IpxeEntry_WarnsThatArm64KitsAreNotVerified()
    {
        var request = TestContexts.IsoRequest(1);
        var image = TestContexts.Windows11Pro(index: 1);
        image.Architecture = ImageArchitecture.Arm64;
        request.KnownImages.Add(image);
        var context = Deploy.Global(
            FogPreset(p =>
            {
                p.Deployment.Fog.GenerateCaptureKit = false;
                p.Deployment.Fog.GenerateIpxeMenu = true;
                p.Deployment.Network.Enabled = true;
            }),
            request,
            tools: FakeAdkTools.Full);

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        Assert.Single(steps.Named("fog-ipxe"));
        Assert.Contains("NTL-FOG-029", context.Codes(IssueSeverity.Warning));
    }

    [Theory]
    [InlineData("ftp://files.example.test/kit")]
    [InlineData("http://files.example.test/mon kit")]
    public void IpxeEntry_RejectsAnInvalidBaseUrl(string url)
    {
        var context = Deploy.Global(FogPreset(p =>
        {
            p.Deployment.Fog.GenerateIpxeMenu = true;
            p.Deployment.Fog.IpxeFilesBaseUrl = url;
        }));

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        Assert.Empty(steps.Named("fog-ipxe"));
        Assert.Contains("NTL-FOG-016", context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void IpxeEntry_WarnsAboutNonAsciiLabels()
    {
        var context = Deploy.Global(FogPreset(p =>
        {
            p.Deployment.Fog.GenerateIpxeMenu = true;
            p.Deployment.Fog.IpxeMenuDescription = "Déploiement NTLike";
        }));

        _ = DeploymentPlanner.CreateArtifacts(context).ToList();

        Assert.Contains("NTL-FOG-018", context.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void Snapins_PackEachLocalInstaller_WithAnAsciiWrapper()
    {
        var context = Deploy.Global(FogPreset(p =>
        {
            p.Deployment.Fog.GenerateCaptureKit = false;
            p.Deployment.Fog.GenerateSnapins = true;
            p.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Msi, Source = @"D:\Sources\7z.msi", Arguments = "ADDLOCAL=ALL", Order = 1 });
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Outil maison", Kind = SoftwareKind.Exe, Source = @"D:\Sources\Outil\setup.exe", Arguments = "/S", CopyWholeFolder = true, Order = 2 });
            p.PostSetup.Software.Add(new SoftwareItem { Name = "VLC", Kind = SoftwareKind.Winget, PackageId = "VideoLAN.VLC", Order = 3 });
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Distant", Kind = SoftwareKind.Exe, Source = "https://downloads.example.test/setup.exe", Order = 4 });
            p.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.PowerShell, Source = @"D:\Sources\config-7z.ps1", Order = 5 });
        }));

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        var snapins = steps.Named("fog-snapin");
        Assert.Equal(3, snapins.Count);
        Assert.All(snapins, s => Assert.Equal(FailurePolicy.Continue, s.OnFailure));

        var msi = steps.OutputFile(@"FOG\Snapins\7-Zip\ntlike-install.cmd");
        Assert.Equal(TextFileEncoding.Ascii, msi.Encoding);
        ScriptChecks.AssertBatchFile(msi.Content);
        Assert.Contains("\"%NTL_SYS%\\msiexec.exe\" /i \"%~dp07z.msi\" /qn /norestart ADDLOCAL=ALL\r\n", msi.Content, StringComparison.Ordinal);
        Assert.Contains(steps.ActionsOf<CopyAction>(), c => c.Source == @"D:\Sources\7z.msi" && c.Destination == Deploy.Output + @"\FOG\Snapins\7-Zip\7z.msi");

        var exe = steps.OutputFile(@"FOG\Snapins\Outil-maison\ntlike-install.cmd");
        ScriptChecks.AssertBatchFile(exe.Content);
        Assert.Contains("\"%~dp0setup.exe\" /S\r\n", exe.Content, StringComparison.Ordinal);
        Assert.Contains(steps.ActionsOf<CopyAction>(), c => c.Source == @"D:\Sources\Outil" && c.Destination == Deploy.Output + @"\FOG\Snapins\Outil-maison");

        var ps = steps.OutputFile(@"FOG\Snapins\7-Zip-2\ntlike-install.cmd");
        ScriptChecks.AssertBatchFile(ps.Content);
        Assert.Contains("powershell.exe\" -NoProfile -ExecutionPolicy Bypass -File \"%~dp0config-7z.ps1\"", ps.Content, StringComparison.Ordinal);

        using var manifest = JsonDocument.Parse(steps.OutputFile(@"FOG\Snapins\snapins.json").Content);
        var entries = manifest.RootElement.EnumerateArray().ToList();
        Assert.Equal(new[] { "7-Zip.zip", "Outil-maison.zip", "7-Zip-2.zip" }, entries.Select(e => e.GetProperty("file").GetString()!).ToArray());
        Assert.All(entries, e => Assert.Equal("/c \"[FOG_SNAPIN_PATH]\\ntlike-install.cmd\"", e.GetProperty("rwa").GetString()));
        Assert.Equal(1800, entries[0].GetProperty("timeout").GetInt32());
        Assert.All(entries, e =>
        {
            // Sans ces champs, FOG crée un snapin désactivé, non répliqué et avec ses propres codes de retour.
            Assert.Equal(1, e.GetProperty("isEnabled").GetInt32());
            Assert.Equal(1, e.GetProperty("toReplicate").GetInt32());
            Assert.Equal("windows", e.GetProperty("os").GetString());
            Assert.Equal("0=success\n1618=retry\n1641=reboot\n3010=reboot", e.GetProperty("returnCodes").GetString());
        });

        Assert.Equal(2, context.Issues.Count(i => i.Code == "NTL-FOG-020"));
        Assert.Contains("NTL-FOG-024", context.Codes(IssueSeverity.Info));

        var zips = steps.ActionsOf<PowerShellAction>().ToList();
        Assert.Equal(3, zips.Count);
        Assert.Contains(@"'C:\NTLike\Output\FOG\Snapins\7-Zip.zip'", zips[0].Script, StringComparison.Ordinal);
        Deploy.AssertPowerShell51(zips.Select((z, i) => ("zip" + i, z.Script)).ToArray());
    }

    [Fact]
    public void Snapins_WithoutEligibleSoftware_AreReported()
    {
        var context = Deploy.Global(FogPreset(p =>
        {
            p.Deployment.Fog.GenerateSnapins = true;
            p.PostSetup.Software.Add(new SoftwareItem { Name = "VLC", Kind = SoftwareKind.Winget, PackageId = "VideoLAN.VLC" });
        }));

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        Assert.Empty(steps.Named("fog-snapin"));
        Assert.Empty(steps.Named("fog-snapins-manifest"));
        Assert.Contains("NTL-FOG-023", context.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void Snapins_MissingSource_IsAnErrorWhenInputsAreAvailable()
    {
        var context = Deploy.Global(
            FogPreset(p =>
            {
                p.Deployment.Fog.GenerateCaptureKit = false;
                p.Deployment.Fog.GenerateSnapins = true;
                p.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Msi, Source = @"D:\Sources\7z.msi" });
            }),
            inputs: new InMemoryPlanInputs());

        _ = DeploymentPlanner.CreateArtifacts(context).ToList();

        Assert.Contains("NTL-FOG-025", context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void Snapins_MountToken_IsReportedInsteadOfThrowing()
    {
        var context = Deploy.Global(FogPreset(p =>
        {
            p.Deployment.Fog.GenerateCaptureKit = false;
            p.Deployment.Fog.GenerateSnapins = true;
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Exe, Source = @"{mount}\Tools\setup.exe" });
        }));

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        Assert.Empty(steps.Named("fog-snapin"));
        Assert.Contains("NTL-FOG-025", context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void SnapinWrapper_ForACommand_RunsItFromTheSnapinFolder()
    {
        var wrapper = FogArtifactsPlanner.SnapinWrapper(new SoftwareItem { Name = "Réglages 100%", Kind = SoftwareKind.Command }, null, "reg import \"%~dp0settings.reg\"");

        ScriptChecks.AssertBatchFile(wrapper);
        Assert.Contains("rem Snapin FOG : Reglages 100_\r\n", wrapper, StringComparison.Ordinal);
        Assert.Contains("cd /d \"%~dp0\"\r\n", wrapper, StringComparison.Ordinal);
        Assert.Contains("reg import \"%~dp0settings.reg\"\r\n", wrapper, StringComparison.Ordinal);
        Assert.EndsWith("exit /b %NTL_EXIT%\r\n", wrapper, StringComparison.Ordinal);
    }
}
