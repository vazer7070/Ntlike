using System.Text.Json;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Snapins demandés par un preset : paquets, noms, fiche de chacun et réserves.</summary>
public class FogSnapinPlannerTests
{
    private const string Secret = "Pa55-Ntlike-Secret-7419";

    [Fact]
    public void EverySoftware_BecomesASnapin()
    {
        var context = Deploy.Global(SnapinPreset(
            new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Msi, Source = @"D:\Sources\7z.msi", Arguments = "ADDLOCAL=ALL", Order = 1 },
            new SoftwareItem { Name = "Outil maison", Kind = SoftwareKind.Exe, Source = @"D:\Sources\Outil\setup.exe", Arguments = "/S", CopyWholeFolder = true, Order = 2 },
            new SoftwareItem { Name = "VLC", Kind = SoftwareKind.Winget, PackageId = "VideoLAN.VLC", Order = 3 },
            new SoftwareItem { Name = "Distant", Kind = SoftwareKind.Exe, Source = "https://downloads.example.test/setup.exe", Order = 4 },
            new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.PowerShell, Source = @"D:\Sources\config-7z.ps1", Order = 5 },
            new SoftwareItem { Name = "OpenSSL", Kind = SoftwareKind.Chocolatey, PackageId = "openssl", Order = 6 },
            new SoftwareItem { Name = "Réglages", Kind = SoftwareKind.Registry, Source = @"D:\Sources\reglages.reg", Order = 7 },
            new SoftwareItem { Name = "Hors snapin", Kind = SoftwareKind.Msi, Source = @"D:\Sources\image.msi", Snapin = SoftwareSnapin.Never },
            new SoftwareItem { Name = "Inactif", Kind = SoftwareKind.Msi, Source = @"D:\Sources\inactif.msi", Enabled = false }));

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Equal(["fog-snapin", "fog-snapin", "fog-snapin", "fog-snapin", "fog-snapin", "fog-snapin", "fog-snapin", "fog-snapins-manifest"], steps.Names());
        Assert.All(steps.Named("fog-snapin"), s => Assert.Equal(FailurePolicy.Continue, s.OnFailure));
        var actions = steps.ActionsOf<FogSnapinPackAction>().ToList();
        Assert.Equal(["7-Zip.zip", "Outil-maison.zip", "VLC.zip", "Distant.zip", "7-Zip-2.zip", "OpenS-SL.zip", "Reglages.zip"], actions.Select(a => a.Destination.Split('\\')[^1]));
        Assert.All(actions, a => Assert.StartsWith(Deploy.Output + @"\FOG\Snapins\", a.Destination, StringComparison.Ordinal));
        Assert.Equal(@"--only snapins --item 2 --output ""C:\NTLike\Output\FOG""", actions[1].CommandOptions);
        Assert.Contains(@"Dossier : D:\Sources\Outil", actions[1].Details);
        Assert.Contains("Téléchargé par le poste : VideoLAN.VLC", actions[2].Details);
        Assert.Contains("Téléchargé par le poste : https://downloads.example.test/setup.exe", actions[3].Details);

        using var manifest = JsonDocument.Parse(steps.OutputFile(@"FOG\Snapins\snapins.json").Content);
        var entries = manifest.RootElement.EnumerateArray().ToList();
        Assert.Equal(["7-Zip", "Outil maison", "VLC", "Distant", "7-Zip (2)", "OpenSSL", "Réglages"], entries.Select(e => e.GetProperty("name").GetString()));
        Assert.Equal(actions.Select(a => a.Destination.Split('\\')[^1]), entries.Select(e => e.GetProperty("file").GetString()));
        Assert.All(entries, e =>
        {
            Assert.Equal("cmd.exe", e.GetProperty("rw").GetString());
            Assert.Equal("/d /s /c \"\"[FOG_SNAPIN_PATH]\\ntlike-install.cmd\"\"", e.GetProperty("rwa").GetString());
            Assert.Equal((30 + 60) * 60, e.GetProperty("timeout").GetInt32());

            // Sans ces champs, FOG crée un snapin désactivé, non répliqué et avec ses propres codes de retour.
            Assert.Equal(1, e.GetProperty("isEnabled").GetInt32());
            Assert.Equal(1, e.GetProperty("toReplicate").GetInt32());
            Assert.Equal("windows", e.GetProperty("os").GetString());
            Assert.Equal("0=success\n1618=retry\n3010=reboot", e.GetProperty("returnCodes").GetString());
            Assert.False(e.TryGetProperty("action", out _));
        });
        Assert.Contains("NTL-FOG-024", context.Codes(IssueSeverity.Info));
    }

    [Fact]
    public void Script_KeepsEveryOptionOfTheSoftware()
    {
        var item = new SoftwareItem
        {
            Name = "Agent",
            Kind = SoftwareKind.Msi,
            Source = @"D:\Sources\agent.msi",
            Arguments = "CLE={secret}",
            SecretArguments = SecretValue.FromPlain(Secret),
            WorkingDirectory = @"%ProgramData%\Agent",
            Conditions = new DeploymentConditions { Manufacturers = ["Dell*"], MinimumBuild = 26100 },
            Detection = new SoftwareDetection { Kind = DetectionKind.File, Path = @"%ProgramFiles%\Agent\agent.exe", MinimumVersion = "5.0" },
            RestartAfter = RestartBehavior.Always,
        };
        var context = Deploy.Global(SnapinPreset(item));

        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();
        var package = Assert.Single(FogSnapinPackage.List(context));
        var files = package.GeneratedFiles(Secret).ToDictionary(f => f.Name, f => new System.Text.UTF8Encoding(false).GetString(f.Content).TrimStart('\uFEFF'));

        Assert.Equal(["Scripts/Secrets/", "ntlike-install.cmd", "ntlike-install.ps1"], files.Keys.Select(k => k.StartsWith("Scripts/Secrets/", StringComparison.Ordinal) ? "Scripts/Secrets/" : k).Order(StringComparer.Ordinal));
        Assert.Equal(Secret, files.Single(f => f.Key.StartsWith("Scripts/", StringComparison.Ordinal)).Value);
        ScriptChecks.AssertBatchFile(files["ntlike-install.cmd"]);
        var script = files["ntlike-install.ps1"];
        ScriptChecks.AssertPowerShell51(script);
        Assert.All(["Dell*", "26100", @"%ProgramFiles%\Agent\agent.exe", @"%ProgramData%\Agent", "CLE={secret}", "Snapin-agent"], text => Assert.Contains(text, script, StringComparison.Ordinal));
        Assert.DoesNotContain(Secret, script, StringComparison.Ordinal);

        using var manifest = JsonDocument.Parse(steps.OutputFile(@"FOG\Snapins\snapins.json").Content);
        Assert.Equal("reboot", manifest.RootElement[0].GetProperty("action").GetString());
        var action = Assert.Single(steps.ActionsOf<FogSnapinPackAction>());
        Assert.True(action.HasSecrets && action.UsesSecret(Secret));
        Assert.DoesNotContain(Secret, action + string.Join('\n', action.Details) + action.Command + action.CommandOptions, StringComparison.Ordinal);
        Assert.Contains("NTL-FOG-036", context.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void Script_DoesNotChangeWithTheDate()
    {
        var preset = SnapinPreset(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Msi, Source = @"D:\Sources\outil.msi" });
        var later = TestContexts.IsoRequest(1);
        later.Timestamp = TestContexts.FixedTime.AddYears(1);

        Assert.Equal(Script(Deploy.Global(preset)), Script(Deploy.Global(preset, later)));

        static byte[] Script(PlanContext context) => Assert.Single(FogSnapinPackage.List(context)).GeneratedFiles(null).Single(f => f.Name == FogWindowsSnapin.ScriptFileName).Content;
    }

    [Fact]
    public void InstallersFromTheInternet_AreFetchedFirst_WhenAsked()
    {
        var preset = SnapinPreset(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Exe, Source = "https://downloads.example.test/outil.exe", Embed = true });

        var steps = DeploymentPlanner.CreateArtifacts(Deploy.Global(preset)).ToList();
        Assert.Equal(["fog-snapin-download", "fog-snapin", "fog-snapins-manifest"], steps.Names());
        var download = Assert.Single(steps.ActionsOf<DownloadSoftwareAction>()).Download;
        Assert.Contains($"Dossier : {download.Directory} (https://downloads.example.test/outil.exe)", Assert.Single(steps.ActionsOf<FogSnapinPackAction>()).Details);

        // Publication seule : la récupération passe avant l'envoi.
        var fog = preset.Deployment.Fog;
        fog.GenerateSnapins = false;
        fog.Publish.Enabled = true;
        fog.Publish.UploadSnapins = true;
        var publish = FogPublishPlanner.Publish(Deploy.Global(preset)).ToList();
        Assert.Equal(["fog-snapin-download", "fog-publish"], publish.Names());
        Assert.All(publish, s => Assert.Equal((PlanPhase.Publish, FailurePolicy.Continue), (s.Phase, s.OnFailure)));
        fog.GenerateSnapins = true;
        Assert.Equal(["fog-publish"], FogPublishPlanner.Publish(Deploy.Global(preset)).ToList().Names());
    }

    [Fact]
    public void AnotherMoment_IsReported()
    {
        var context = Deploy.Global(SnapinPreset(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Msi, Source = @"D:\Sources\outil.msi", Phase = PostSetupPhase.EveryUserFirstLogon }));

        _ = DeploymentPlanner.CreateArtifacts(context).ToList();

        Assert.Equal("postSetup.software[0].phase", Assert.Single(context.Issues, i => i.Code == "NTL-FOG-035").Path);
    }

    [Fact]
    public void NoUsableSoftware_IsReported()
    {
        var context = Deploy.Global(SnapinPreset(new SoftwareItem { Name = "VLC", Kind = SoftwareKind.Winget }));

        Assert.Empty(DeploymentPlanner.CreateArtifacts(context));

        Assert.Contains("NTL-FOG-023", context.Codes(IssueSeverity.Warning));
        Assert.Contains(context.Issues, i => i.Severity == IssueSeverity.Error && i.Path == "postSetup.software[0].packageId");
    }

    [Fact]
    public void MissingFile_IsAnError_WhenItCanBeChecked()
    {
        var context = Deploy.Global(SnapinPreset(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Msi, Source = @"D:\Sources\7z.msi" }), inputs: new InMemoryPlanInputs());

        Assert.Empty(DeploymentPlanner.CreateArtifacts(context));

        Assert.Contains(context.Issues, i => i.Severity == IssueSeverity.Error && i.Path == "postSetup.software[0].source");
    }

    [Fact]
    public void FileOfTheMountedImage_IsRefused()
    {
        var context = Deploy.Global(SnapinPreset(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Exe, Source = @"{mount}\Tools\setup.exe" }));

        Assert.Empty(DeploymentPlanner.CreateArtifacts(context));

        Assert.Contains(context.Issues, i => i.Severity == IssueSeverity.Error && i.Path == "postSetup.software[0].source");
    }

    /// <summary>Le nom du snapin est aussi celui d'un dossier du poste, cité dans une ligne de commande.</summary>
    [Theory]
    [InlineData("7-Zip", "7-Zip")]
    [InlineData("  Réglages  100% ", "Réglages 100_")]
    [InlineData("Office [2024] : <Pro>", "Office (2024) - (Pro)")]
    [InlineData(@"A\B/C|D", "A-B-C-D")]
    [InlineData("Lecteur \"PDF\" ?", "Lecteur 'PDF' _")]
    [InlineData("Version 1.0...", "Version 1.0")]
    [InlineData("...", "Snapin")]
    public void SnapinName_IsAFolderName(string name, string expected)
    {
        Assert.Equal(expected, FogSnapinPackage.SnapinName(name));
        Assert.True(FogSnapinPackage.SnapinName(new string('é', 300)).Length <= 100);
    }

    /// <summary>FOG refuse un fichier dont le nom contient « ssl ».</summary>
    [Theory]
    [InlineData("OpenSSL", "OpenS-SL")]
    [InlineData("Classlib", "Clas-slib")]
    [InlineData("Lecteur", "Lecteur")]
    public void FileBaseName_IsAcceptedByFog(string name, string expected) => Assert.Equal(expected, FogSnapinPackage.FileBaseName(name));

    [Fact]
    public void LongTimeouts_DoNotOverflow()
    {
        var context = Deploy.Global(SnapinPreset(
            new SoftwareItem { Name = "Sans limite", Kind = SoftwareKind.Msi, Source = @"D:\a.msi", TimeoutMinutes = 0 },
            new SoftwareItem { Name = "Énorme", Kind = SoftwareKind.Msi, Source = @"D:\b.msi", TimeoutMinutes = int.MaxValue }));

        Assert.Equal([0, int.MaxValue], FogSnapinPackage.List(context).Select(p => p.TimeoutSeconds));
    }

    private static Preset SnapinPreset(params SoftwareItem[] software) => Deploy.Preset(p =>
    {
        var fog = p.Deployment.Fog;
        fog.Enabled = true;
        fog.ServerUrl = "https://fog.example.test/fog";
        fog.InstallClient = false;
        fog.GenerateCaptureKit = false;
        fog.GenerateSnapins = true;
        p.PostSetup.Software.AddRange(software);
    });
}
