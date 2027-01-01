using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Deployment.Network;

public class NetworkKitPlannerTests
{
    private const string Share = @"NetworkKit\Share";
    private const string KitMedia = Deploy.Output + @"\NetworkKit\Media";
    private const string KitBootWim = KitMedia + @"\sources\boot.wim";
    private const string KitStartnet = @"C:\NTLike\Mount\Kit\Windows\System32\startnet.cmd";

    private static Preset KitPreset(Action<NetworkDeployOptions>? configure = null, Action<Preset>? preset = null) => Deploy.Preset(p =>
    {
        var network = p.Deployment.Network;
        network.Enabled = true;
        network.SharePath = @"\\srv-deploy\NTLikeDeploy$";
        network.ShareUser = @"CORP\svc-deploy";
        configure?.Invoke(network);
        preset?.Invoke(p);
    });

    private static List<PlanStep> Plan(PlanContext context) => DeploymentPlanner.CreateArtifacts(context).ToList();

    private static BuildRequest Arm64Request()
    {
        var request = TestContexts.IsoRequest(1);
        var image = TestContexts.Windows11Pro(index: 1);
        image.Architecture = ImageArchitecture.Arm64;
        request.KnownImages.Add(image);
        return request;
    }

    [Fact]
    public void Disabled_ProducesNothing()
    {
        var context = Deploy.Global(Deploy.Preset(), tools: FakeAdkTools.Full);

        Assert.Empty(Plan(context));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Adk_BuildsTheKitLikeCopype_AndMakesAnIso()
    {
        var context = Deploy.Global(KitPreset(), tools: FakeAdkTools.Full);

        var steps = Plan(context);

        Assert.Equal(
            new[] { "net-share", "net-stage-image", "net-winpe-files", "net-kit-media", "net-kit-mount", "net-kit-startnet", "net-kit-commit", "net-kit-unmount", "net-kit-secureboot", "net-kit-iso", "net-readme" },
            steps.Names().Where(n => n.StartsWith("net-", StringComparison.Ordinal)).ToArray());
        PlanAssert.WellFormed(steps, context.Issues);

        var media = Assert.Single(steps.Named("net-kit-media"));
        Assert.StartsWith("kit#1:", media.Id, StringComparison.Ordinal);
        Assert.Contains(media.Actions.OfType<DeletePathAction>(), a => a.Path == KitMedia);
        Assert.Contains(media.Actions.OfType<CopyAction>(), a => a.Source == FakeAdkTools.WinPERoot + @"\amd64\Media" && a.Destination == KitMedia);
        Assert.Contains(media.Actions.OfType<CopyAction>(), a => a.Source == FakeAdkTools.WinPERoot + @"\amd64\en-us\winpe.wim" && a.Destination == KitBootWim);

        var mount = Assert.Single(steps.Named("net-kit-mount"));
        Assert.Equal("kit#1", mount.OpensScope?.ScopeId);
        Assert.Contains(steps.CommandLines(), c => c.Contains("/Mount-Image /ImageFile:\"" + KitBootWim + "\" /Index:1 /MountDir:\"C:\\NTLike\\Mount\\Kit\"", StringComparison.Ordinal));
        var (commit, unmount) = (Assert.Single(steps.Named("net-kit-commit")), Assert.Single(steps.Named("net-kit-unmount")));
        Assert.Equal(("kit#1", "kit#1"), (commit.Commits?.ScopeId, unmount.ClosesScope?.ScopeId));
        Assert.StartsWith("/Commit-Image /MountDir:\"C:\\NTLike\\Mount\\Kit\"", Assert.IsType<RunProcessAction>(Assert.Single(commit.Actions)).Arguments, StringComparison.Ordinal);
        Assert.StartsWith("/Unmount-Image /MountDir:\"C:\\NTLike\\Mount\\Kit\" /Discard", Assert.IsType<RunProcessAction>(Assert.Single(unmount.Actions)).Arguments, StringComparison.Ordinal);

        var startnet = steps.WrittenFile(KitStartnet);
        Assert.Equal(TextFileEncoding.Ascii, startnet.Encoding);
        Assert.Equal(steps.OutputFile(@"NetworkKit\WinPE\startnet.cmd").Content, startnet.Content);

        var iso = Assert.Single(steps.Named("net-kit-iso"));
        Assert.Equal(FailurePolicy.Continue, iso.OnFailure);
        var oscdimg = Assert.Single(iso.Actions.OfType<RunProcessAction>());
        Assert.Equal(FakeAdkTools.OscdimgExe, oscdimg.FileName);
        var tools = FakeAdkTools.AdkRoot + @"\Deployment Tools\amd64\Oscdimg\";
        Assert.Equal(
            "-bootdata:2#p0,e,b\"" + tools + "etfsboot.com\"#pEF,e,b\"" + tools + "efisys.bin\" -u1 -udfver102 \"" + KitMedia + "\" \"" + Deploy.Output + "\\NetworkKit\\NTLike-WinPE.iso\"",
            oscdimg.Arguments);

        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void MediaBootImage_ExportsTheWinPEIndex_OfTheMediaBootWim()
    {
        var context = Deploy.Global(KitPreset());

        var steps = Plan(context);

        var media = Assert.Single(steps.Named("net-kit-media"));
        Assert.Contains(media.Actions.OfType<CopyAction>(), a => a.Source == @"C:\NTLike\Media\boot" && a.Destination == KitMedia + @"\Boot");
        Assert.Contains(media.Actions.OfType<CopyAction>(), a => a.Source == @"C:\NTLike\Media\efi" && a.Destination == KitMedia + @"\EFI");
        var export = Assert.Single(media.Actions.OfType<RunProcessAction>());
        Assert.Contains("/Export-Image /SourceImageFile:\"C:\\NTLike\\Media\\sources\\boot.wim\" /SourceIndex:1 /DestinationImageFile:\"" + KitBootWim + "\"", export.Arguments, StringComparison.Ordinal);
        Assert.Contains("/Bootable", export.Arguments, StringComparison.Ordinal);
        Assert.Contains("NTL-NET-024", context.Codes(IssueSeverity.Info));
        Assert.Contains("NTL-NET-027", context.Codes(IssueSeverity.Info));
        Assert.Empty(steps.Named("net-kit-iso"));
        PlanAssert.WellFormed(steps, context.Issues);
    }

    [Fact]
    public void MediaBootImage_Iso_UsesTheMediaBootSectors()
    {
        var context = Deploy.Global(KitPreset(n => n.KitImageSource = NetworkKitImageSource.MediaBootImage), tools: FakeAdkTools.Full);

        var steps = Plan(context);

        var oscdimg = Assert.Single(Assert.Single(steps.Named("net-kit-iso")).Actions.OfType<RunProcessAction>());
        Assert.StartsWith("-bootdata:2#p0,e,b\"" + KitMedia + "\\Boot\\etfsboot.com\"#pEF,e,b\"" + KitMedia + "\\EFI\\Microsoft\\Boot\\efisys.bin\"", oscdimg.Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void WimSource_WithoutAdk_WritesTheScriptsAndManualInstructions()
    {
        var context = Deploy.Global(KitPreset(), TestContexts.WimRequest());

        var steps = Plan(context);

        Assert.Empty(steps.Named("net-kit-media"));
        Assert.Empty(steps.Named("net-kit-mount"));
        Assert.Contains("NTL-NET-008", context.Codes(IssueSeverity.Warning));
        Assert.True(steps.WritesOutputFile(Share + @"\Scripts\deploy.cmd"));
        Assert.True(steps.WritesOutputFile(@"NetworkKit\WinPE\startnet.cmd"));
        var readme = steps.OutputFile(@"NetworkKit\README.md");
        Assert.Equal(TextFileEncoding.Utf8Bom, readme.Encoding);
        Assert.Contains("copype amd64 C:\\WinPE_amd64\n", readme.Content, StringComparison.Ordinal);
        Assert.Contains("copy /y WinPE\\startnet.cmd \"C:\\WinPE_amd64\\mount\\Windows\\System32\\startnet.cmd\"", readme.Content, StringComparison.Ordinal);
        Assert.Contains("MakeWinPEMedia /ISO", readme.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void KitImageSourceNone_OnlyWritesScripts()
    {
        var context = Deploy.Global(KitPreset(n => n.KitImageSource = NetworkKitImageSource.None), tools: FakeAdkTools.Full);

        var steps = Plan(context);

        Assert.Empty(steps.Named("net-kit-media"));
        Assert.Contains("NTL-NET-008", context.Codes(IssueSeverity.Info));
    }

    [Fact]
    public void AdkRequested_ButNotInstalled_IsReported()
    {
        var context = Deploy.Global(KitPreset(n => n.KitImageSource = NetworkKitImageSource.Adk));

        var steps = Plan(context);

        Assert.Empty(steps.Named("net-kit-media"));
        Assert.Contains("NTL-NET-014", context.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void Adk_WithoutWinPEWimForTheArchitecture_FallsBackToTheMedia()
    {
        var context = Deploy.Global(KitPreset(), tools: FakeAdkTools.Full, inputs: new InMemoryPlanInputs());

        var steps = Plan(context);

        var media = Assert.Single(steps.Named("net-kit-media"));
        Assert.Single(media.Actions.OfType<RunProcessAction>(), a => a.Arguments.Contains("/Export-Image", StringComparison.Ordinal));
    }

    [Fact]
    public void OptionalComponents_AreAddedWithTheirDependencies_InOrder()
    {
        var context = Deploy.Global(KitPreset(n => n.WinPEOptionalComponents.Add("WinPE-PowerShell.cab")), tools: FakeAdkTools.Full);

        var steps = Plan(context);

        var components = Assert.Single(steps.Named("net-kit-components"));
        var packages = components.Actions.OfType<RunProcessAction>().Select(a => a.Arguments).ToList();
        var ocs = FakeAdkTools.WinPERoot + @"\amd64\WinPE_OCs\";
        string[] expected = ["WinPE-WMI", "WinPE-NetFx", "WinPE-Scripting", "WinPE-PowerShell"];
        Assert.Equal(expected.Length * 2, packages.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Contains("/Image:\"C:\\NTLike\\Mount\\Kit\" /Add-Package /PackagePath:\"" + ocs + expected[i] + ".cab\"", packages[2 * i], StringComparison.Ordinal);
            Assert.Contains("/PackagePath:\"" + ocs + "en-us\\" + expected[i] + "_en-us.cab\"", packages[(2 * i) + 1], StringComparison.Ordinal);
        }

        Assert.All(components.Actions.OfType<RunProcessAction>().Where((_, i) => i % 2 == 1), a => Assert.True(a.AllowFailure));
        Assert.Equal(
            new[] { "net-kit-media", "net-kit-mount", "net-kit-components", "net-kit-startnet", "net-kit-commit", "net-kit-unmount", "net-kit-secureboot", "net-kit-iso" },
            steps.Names().Where(n => n.StartsWith("net-kit-", StringComparison.Ordinal)).ToArray());
        Assert.Contains("- `WinPE-PowerShell`", steps.OutputFile(@"NetworkKit\README.md").Content, StringComparison.Ordinal);
    }

    [Fact]
    public void OptionalComponents_WithInputs_OnlyAddExistingLanguagePacks_AndReportMissingPackages()
    {
        var ocs = FakeAdkTools.WinPERoot + @"\amd64\WinPE_OCs\";
        var inputs = new InMemoryPlanInputs()
            .AddBytes(FakeAdkTools.WinPERoot + @"\amd64\en-us\winpe.wim", [1])
            .AddBytes(ocs + "WinPE-WMI.cab", [1])
            .AddBytes(ocs + @"en-us\WinPE-WMI_en-us.cab", [1]);
        var context = Deploy.Global(KitPreset(n => n.WinPEOptionalComponents.AddRange(["WinPE-WMI", "WinPE-Absent"])), tools: FakeAdkTools.Full, inputs: inputs);

        var steps = Plan(context);

        var packages = Assert.Single(steps.Named("net-kit-components")).Actions.OfType<RunProcessAction>().ToList();
        Assert.Equal(3, packages.Count);
        Assert.All(packages, a => Assert.False(a.AllowFailure));
        Assert.Contains(context.Issues, i => i.Code == "NTL-NET-022" && i.Severity == IssueSeverity.Error && i.Message.Contains("WinPE-Absent.cab", StringComparison.Ordinal));
    }

    [Fact]
    public void OptionalComponents_WithoutAdk_AreIgnored()
    {
        var context = Deploy.Global(KitPreset(n => n.WinPEOptionalComponents.Add("WinPE-WMI")));

        var steps = Plan(context);

        Assert.Empty(steps.Named("net-kit-components"));
        Assert.Contains("NTL-NET-009", context.Codes(IssueSeverity.Warning));
    }

    [Theory]
    [InlineData("PowerShell")]
    [InlineData("WinPE-WMI;rm")]
    public void OptionalComponents_InvalidNames_AreErrors(string name)
    {
        var context = Deploy.Global(KitPreset(n => n.WinPEOptionalComponents.Add(name)), tools: FakeAdkTools.Full);

        _ = Plan(context);

        Assert.Contains("NTL-NET-022", context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void UnattendedKit_AddsStorageAndPowerShellInOrder_OrExplainsThePrerequisite()
    {
        var preset = KitPreset(n => n.ConfirmBeforeWipe = false);
        var context = Deploy.Global(preset, tools: FakeAdkTools.Full);
        var steps = Plan(context);
        var packages = Assert.Single(steps.Named("net-kit-components")).Actions.OfType<RunProcessAction>().Select(a => a.Arguments).ToList();
        var ps = packages.FindIndex(p => p.Contains(@"\WinPE-PowerShell.cab", StringComparison.Ordinal));
        var storage = packages.FindIndex(p => p.Contains(@"\WinPE-StorageWMI.cab", StringComparison.Ordinal));
        Assert.True(ps >= 0 && storage > ps);
        Assert.Contains(NetworkKitIssueCodes.UnattendedDiskCheck, context.Codes(IssueSeverity.Info));
        Assert.Empty(preset.Deployment.Network.WinPEOptionalComponents);

        var media = Deploy.Global(KitPreset(n => n.ConfirmBeforeWipe = false));
        var readme = Plan(media).OutputFile(@"NetworkKit\README.md").Content;
        var issue = Assert.Single(media.Issues, i => i.Code == NetworkKitIssueCodes.UnattendedDiskCheck);
        Assert.Equal(IssueSeverity.Info, issue.Severity);
        Assert.Contains("n'est interrogé que si la règle ne désigne pas un disque", issue.Message, StringComparison.Ordinal);
        Assert.Contains("si le WinPE n'a pas WMI et VBScript", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("- `WinPE-StorageWMI`", readme, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(TargetDiskChoice.Number, false, "", "")]
    [InlineData(TargetDiskChoice.Only, false, "", "WinPE-WMI WinPE-Scripting")]
    [InlineData(TargetDiskChoice.Only, false, "S4EWNX0M123456", "WinPE-WMI WinPE-NetFx WinPE-Scripting WinPE-PowerShell WinPE-StorageWMI")]
    [InlineData(TargetDiskChoice.NvmeThenSsd, false, "", "WinPE-WMI WinPE-NetFx WinPE-Scripting WinPE-PowerShell WinPE-StorageWMI")]
    [InlineData(TargetDiskChoice.Number, true, "", "WinPE-WMI WinPE-NetFx WinPE-Scripting WinPE-PowerShell WinPE-StorageWMI")]
    public void DiskRule_AddsOnlyTheComponentsItNeeds(TargetDiskChoice choice, bool keep, string serial, string expected)
    {
        void Rule(NetworkDeployOptions n) => n.TargetDisk = new() { Choice = choice, KeepOtherPartitions = keep, SerialNumbers = [serial] };
        var context = Deploy.Global(KitPreset(Rule), tools: FakeAdkTools.Full);
        var steps = Plan(context);
        var packages = steps.Named("net-kit-components").SelectMany(s => s.Actions).OfType<RunProcessAction>().Select(a => a.Arguments).Where(a => !a.Contains("en-us", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(expected.Split(' ', StringSplitOptions.RemoveEmptyEntries), packages.Select(p => p.Split(@"WinPE_OCs\")[1].Split(".cab")[0]));
        Assert.Contains("RuleChoice = \"" + (choice switch { TargetDiskChoice.Only => "only", TargetDiskChoice.NvmeThenSsd => "nvme", _ => "number" }) + "\"", steps.OutputFile(Share + @"\Scripts\disks.vbs").Content, StringComparison.Ordinal);

        // Le boot.wim du support ne reçoit rien : ce que la règle y perd est dit. diskpart y lit les partitions à garder.
        var media = Deploy.Global(KitPreset(Rule));
        _ = Plan(media);
        Assert.Equal(choice == TargetDiskChoice.NvmeThenSsd || serial.Length > 0, media.Codes(IssueSeverity.Warning).Contains(NetworkKitIssueCodes.DiskRuleNeedsStorage));
    }

    [Fact]
    public void UnattendedKit_WithoutBootImage_GivesTheRealPackageCommandsInOrder()
    {
        var context = Deploy.Global(KitPreset(n => n.ConfirmBeforeWipe = false), TestContexts.WimRequest());

        var steps = Plan(context);

        const string Dism = "Dism /Image:\"C:\\WinPE_amd64\\mount\" /Add-Package /PackagePath:\"%WinPERoot%\\amd64\\WinPE_OCs\\";
        var commands = steps.OutputFile(@"NetworkKit\README.md").Content.Split('\n').Where(l => l.Contains("/Add-Package", StringComparison.Ordinal)).ToList();
        string[] packages = ["WinPE-WMI", "WinPE-NetFx", "WinPE-Scripting", "WinPE-PowerShell", "WinPE-StorageWMI"];
        Assert.Equal(packages.Select(p => Dism + p + ".cab\""), commands.Where(l => l.StartsWith("Dism", StringComparison.Ordinal)));
        Assert.Equal(
            packages.Select(p => "if exist \"%WinPERoot%\\amd64\\WinPE_OCs\\en-us\\" + p + "_en-us.cab\" " + Dism + "en-us\\" + p + "_en-us.cab\""),
            commands.Where(l => l.StartsWith("if exist", StringComparison.Ordinal)));
        Assert.Equal(packages.Length * 2, commands.Count);
        Assert.Contains(NetworkKitIssueCodes.UnattendedDiskCheck, context.Codes(IssueSeverity.Warning));
        Assert.Empty(steps.Named("net-kit-components"));
    }

    [Fact]
    public void CollectHardware_WritesTheListToTheShareBeforeAnyQuestion()
    {
        var context = Deploy.Global(KitPreset(n => n.CollectHardware = true), tools: FakeAdkTools.Full);
        var steps = Plan(context);

        var files = steps.SelectMany(s => s.Actions).OfType<WriteTextFileAction>().ToList();
        Assert.Equal(TextFileEncoding.Ascii, files.Single(f => f.Path.EndsWith(@"\Scripts\materiel.vbs", StringComparison.Ordinal)).Encoding);
        Assert.Contains(steps.SelectMany(s => s.Actions).OfType<CreateDirectoryAction>(), d => d.Path.EndsWith(@"\Share\Materiel", StringComparison.Ordinal));
        Assert.Single(context.Issues, i => i.Code == "NTL-DRV-038");

        var deploy = files.Single(f => f.Path.EndsWith("deploy.cmd", StringComparison.Ordinal)).Content;
        var collected = deploy.IndexOf(@"""%NTL_SRC%\Scripts\materiel.vbs"" ""%NTL_SRC%\Materiel"" %NTL_SRC%", StringComparison.Ordinal);
        Assert.InRange(collected, 1, deploy.IndexOf("diskpart /s", StringComparison.Ordinal));
        Assert.True(collected < deploy.IndexOf("if not exist \"%NTL_IMAGE%\"", StringComparison.Ordinal));
        TestSupport.ScriptChecks.AssertBatchFile(deploy);

        var plain = Deploy.Global(KitPreset(_ => { }), tools: FakeAdkTools.Full);
        Assert.DoesNotContain(Plan(plain).SelectMany(s => s.Actions).OfType<WriteTextFileAction>(), f => f.Content.Contains("materiel", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UseBootEx_WithAdk_AddsTheSecureBootCmdlets_AndChecksTheDbBeforeBootex()
    {
        var context = Deploy.Global(KitPreset(n => n.UseBootEx = true), tools: FakeAdkTools.Full);

        var steps = Plan(context);

        Assert.Contains("NTL-NET-010", context.Codes(IssueSeverity.Info));
        var packages = Assert.Single(steps.Named("net-kit-components")).Actions.OfType<RunProcessAction>().Select(a => a.Arguments).ToList();
        Assert.Contains(packages, p => p.Contains(@"\WinPE-SecureBootCmdlets.cab", StringComparison.Ordinal));
        Assert.True(
            packages.FindIndex(p => p.Contains(@"\WinPE-PowerShell.cab", StringComparison.Ordinal))
            < packages.FindIndex(p => p.Contains(@"\WinPE-SecureBootCmdlets.cab", StringComparison.Ordinal)));

        var deploy = steps.OutputFile(Share + @"\Scripts\deploy.cmd").Content;
        Assert.Contains("if not exist W:\\Windows\\Boot\\EFI_EX\\ goto ntl_bootex_missing", deploy, StringComparison.Ordinal);
        Assert.Contains("Get-SecureBootUEFI -Name db", deploy, StringComparison.Ordinal);
        Assert.Contains("'Windows UEFI CA 2023'", deploy, StringComparison.Ordinal);
        Assert.Contains("set \"NTL_BOOTEX= /bootex\"", deploy, StringComparison.Ordinal);
        Assert.Contains("\"%NTL_BCDBOOT%\" W:\\Windows /s S: /f %NTL_MODE%%NTL_BOOTEX%", deploy, StringComparison.Ordinal);
    }

    [Fact]
    public void ForceBootEx_DoesNotReadTheFirmware()
    {
        var context = Deploy.Global(KitPreset(n => n.UseBootEx = n.ForceBootEx = true));

        var deploy = Plan(context).OutputFile(Share + @"\Scripts\deploy.cmd").Content;

        Assert.DoesNotContain("NTL-NET-010", context.Codes(IssueSeverity.Warning));
        Assert.DoesNotContain("Get-SecureBootUEFI", deploy, StringComparison.Ordinal);
        Assert.Contains("if not exist W:\\Windows\\Boot\\EFI_EX\\ goto ntl_bootex_missing", deploy, StringComparison.Ordinal);
        Assert.Contains("set \"NTL_BOOTEX= /bootex\"", deploy, StringComparison.Ordinal);
    }

    [Fact]
    public void BootCertificate_SwitchesTheKitLoader_AndItsBootSector()
    {
        var steps = Plan(Deploy.Global(KitPreset(n => n.BootCertificate = IsoBootCertificate.UefiCa2023), tools: FakeAdkTools.Full));

        var loader = Assert.IsType<SwitchMediaLoaderAction>(Assert.Single(Assert.Single(steps.Named("net-kit-secureboot")).Actions));
        Assert.Equal(IsoBootCertificate.UefiCa2023, loader.Choice);
        Assert.Contains("efisys_EX.bin", Assert.Single(Assert.Single(steps.Named("net-kit-iso")).Actions.OfType<RunProcessAction>()).Arguments, StringComparison.Ordinal);
        Assert.IsType<VerifyBootFilesAction>(Assert.Single(Assert.Single(Plan(Deploy.Global(KitPreset(), tools: FakeAdkTools.Full)).Named("net-kit-secureboot")).Actions));
    }

    [Fact]
    public void UseBootEx_WithoutAdk_IsAWarning()
    {
        var context = Deploy.Global(KitPreset(n => n.UseBootEx = true));

        _ = Plan(context);

        Assert.Contains("NTL-NET-010", context.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void ShareTree_ContainsTheDeploymentScriptsAndDriverFolders()
    {
        var context = Deploy.Global(KitPreset(), tools: FakeAdkTools.Full);

        var steps = Plan(context);

        var share = Assert.Single(steps.Named("net-share"));
        Assert.Contains(share.Actions.OfType<CreateDirectoryAction>(), a => a.Path == Deploy.Output + @"\" + Share + @"\Drivers\Common");
        Assert.Contains(share.Actions.OfType<CreateDirectoryAction>(), a => a.Path == Deploy.Output + @"\" + Share + @"\Images");
        Assert.Equal(TextFileEncoding.Ascii, steps.OutputFile(Share + @"\Scripts\deploy.cmd").Encoding);
        Assert.Equal(TextFileEncoding.Ascii, steps.OutputFile(Share + @"\Scripts\diskpart-uefi.txt").Encoding);
        Assert.False(steps.WritesOutputFile(Share + @"\Scripts\diskpart-bios.txt"));
        Assert.Equal(TextFileEncoding.Utf8Bom, steps.OutputFile(Share + @"\Drivers\README.txt").Encoding);
        Assert.False(steps.WritesOutputFile(Share + @"\Unattend\unattend.xml"));

        var stage = Assert.Single(steps.Named("net-stage-image"));
        Assert.True(stage.IsLongRunning);
        var copy = Assert.Single(stage.Actions.OfType<CopyAction>());
        Assert.Equal(@"C:\NTLike\Media\sources\install.wim", copy.Source);
        Assert.Equal(Deploy.Output + @"\" + Share + @"\Images\install.wim", copy.Destination);
    }

    [Fact]
    public void StageImageDisabled_DoesNotCopyTheImage()
    {
        var context = Deploy.Global(KitPreset(n => n.StageImage = false));

        var steps = Plan(context);

        Assert.Empty(steps.Named("net-stage-image"));
        Assert.Contains("Copiez l'image dans `", steps.OutputFile(@"NetworkKit\README.md").Content, StringComparison.Ordinal);
    }

    [Fact]
    public void SplitImage_IsStagedAsSwmFiles_AndAppliedWithSwmFile()
    {
        var context = Deploy.Global(KitPreset(preset: p => p.Output.SplitImage = true));

        var steps = Plan(context);

        Assert.Contains("NTL-NET-020", context.Codes(IssueSeverity.Warning));
        var deploy = steps.OutputFile(Share + @"\Scripts\deploy.cmd").Content;
        Assert.Contains("set \"NTL_IMAGE=%NTL_SRC%\\Images\\install.swm\"", deploy, StringComparison.Ordinal);
        Assert.Contains("set \"NTL_SWM=%%~dpnF*.swm\"", deploy, StringComparison.Ordinal);
        Assert.Contains("/LogPath:\"%NTL_WORK%\\dism-apply.log\" /SWMFile:\"%NTL_SWM%\"\r\n", deploy, StringComparison.Ordinal);

        var stage = Assert.Single(Assert.Single(steps.Named("net-stage-image")).Actions.OfType<PowerShellAction>());
        Assert.Contains("$ntlSource = 'C:\\NTLike\\Media\\sources'", stage.Script, StringComparison.Ordinal);
        Assert.Contains("$ntlDestination = 'C:\\NTLike\\Output\\NetworkKit\\Share\\Images'", stage.Script, StringComparison.Ordinal);
        Deploy.AssertPowerShell51(("stage-swm", stage.Script));
    }

    [Fact]
    public void RecoveryCompression_IsStagedAsEsd()
    {
        var context = Deploy.Global(KitPreset(preset: p => p.Output.Compression = CompressionKind.Recovery));

        var steps = Plan(context);

        var copy = Assert.Single(Assert.Single(steps.Named("net-stage-image")).Actions.OfType<CopyAction>());
        Assert.Equal(@"C:\NTLike\Media\sources\install.esd", copy.Source);
        Assert.EndsWith(@"\Images\install.esd", copy.Destination, StringComparison.Ordinal);
        Assert.Contains("set \"NTL_IMAGE=%NTL_SRC%\\Images\\install.esd\"", steps.OutputFile(Share + @"\Scripts\deploy.cmd").Content, StringComparison.Ordinal);
    }

    [Fact]
    public void ShareAnswerFile_IsWrittenWhenUnattendIsEnabled()
    {
        var context = Deploy.Global(KitPreset(preset: p => p.Unattend.Enabled = true));

        var steps = Plan(context);

        Assert.True(steps.WritesOutputFile(Share + @"\Unattend\unattend.xml"));
        Assert.Contains("copy /y \"%NTL_UNATTEND%\" W:\\Windows\\Panther\\unattend.xml", steps.OutputFile(Share + @"\Scripts\deploy.cmd").Content, StringComparison.Ordinal);
    }

    [Fact]
    public void ShareAnswerFile_WithPasswords_IsSensitive_AndReported()
    {
        var context = Deploy.Global(KitPreset(preset: p =>
        {
            p.Unattend.Enabled = true;
            p.Unattend.AdministratorPassword = SecretValue.FromPlain("P@ssw0rd!");
        }));

        var steps = Plan(context);

        Assert.True(steps.OutputFile(Share + @"\Unattend\unattend.xml").Sensitive);
        Assert.Contains("NTL-NET-011", context.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void ShareAnswerFile_IsOmittedWhenEmbeddedInTheImage()
    {
        var context = Deploy.Global(KitPreset(preset: p =>
        {
            p.Unattend.Enabled = true;
            p.Unattend.EmbedInImage = true;
        }));

        var steps = Plan(context);

        Assert.False(steps.WritesOutputFile(Share + @"\Unattend\unattend.xml"));
        Assert.Contains("NTL-NET-013", context.Codes(IssueSeverity.Info));
    }

    [Fact]
    public void Startnet_PromptsForThePassword_ByDefault()
    {
        var context = Deploy.Global(KitPreset());

        var steps = Plan(context);

        var startnet = steps.OutputFile(@"NetworkKit\WinPE\startnet.cmd");
        Assert.False(startnet.Sensitive);
        ScriptChecks.AssertBatchFile(startnet.Content);
        Assert.StartsWith("@echo off\r\n", startnet.Content, StringComparison.Ordinal);
        Assert.Contains("wpeinit\r\n", startnet.Content, StringComparison.Ordinal);
        Assert.Contains("set \"NTL_SHARE=\\\\srv-deploy\\NTLikeDeploy$\"\r\n", startnet.Content, StringComparison.Ordinal);
        Assert.Contains("set \"NTL_USER=CORP\\svc-deploy\"\r\n", startnet.Content, StringComparison.Ordinal);
        Assert.Contains("net use %NTL_DRIVE% \"%NTL_SHARE%\" * /user:\"%NTL_USER%\" /persistent:no\r\n", startnet.Content, StringComparison.Ordinal);
        Assert.Contains("call \"%NTL_DRIVE%\\Scripts\\deploy.cmd\"\r\n", startnet.Content, StringComparison.Ordinal);
        Assert.Contains("wpeutil SetKeyboardLayout 040c:0000040c", startnet.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("NTL_PASS", startnet.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Startnet_EmbeddedPassword_IsEscaped_ClearedAfterUse_AndSensitive()
    {
        var context = Deploy.Global(
            KitPreset(n =>
            {
                n.EmbedSharePassword = true;
                n.SharePassword = SecretValue.FromPlain("50%&Lecture!");
            }),
            tools: FakeAdkTools.Full);

        var steps = Plan(context);

        var startnet = steps.OutputFile(@"NetworkKit\WinPE\startnet.cmd");
        Assert.True(startnet.Sensitive);
        Assert.True(steps.WrittenFile(KitStartnet).Sensitive);
        ScriptChecks.AssertBatchFile(startnet.Content);
        Assert.Contains("set \"NTL_PASS=50%%&Lecture!\"\r\n", startnet.Content, StringComparison.Ordinal);
        Assert.Contains("net use %NTL_DRIVE% \"%NTL_SHARE%\" \"%NTL_PASS%\" /user:\"%NTL_USER%\" /persistent:no >nul\r\n", startnet.Content, StringComparison.Ordinal);
        Assert.Equal(2, startnet.Content.Split("set \"NTL_PASS=\"\r\n").Length - 1);
        Assert.Contains("NTL-NET-004", context.Codes(IssueSeverity.Warning));
        Assert.Contains("**Le mot de passe du partage est lisible dans startnet.cmd**", steps.OutputFile(@"NetworkKit\README.md").Content, StringComparison.Ordinal);
        Assert.DoesNotContain("50%&Lecture!", steps.OutputFile(@"NetworkKit\README.md").Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Startnet_WithoutAccount_PromptsForIt()
    {
        var context = Deploy.Global(KitPreset(n => n.ShareUser = null));

        var steps = Plan(context);

        var startnet = steps.OutputFile(@"NetworkKit\WinPE\startnet.cmd").Content;
        Assert.Contains("net use %NTL_DRIVE% \"%NTL_SHARE%\" /persistent:no\r\n", startnet, StringComparison.Ordinal);
        Assert.DoesNotContain("NTL_USER", startnet, StringComparison.Ordinal);
        Assert.Contains("NTL-NET-005", context.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void SharePasswordWithoutEmbedding_IsNotUsed()
    {
        var context = Deploy.Global(KitPreset(n => n.SharePassword = SecretValue.FromPlain("Zq9-unused-pw")), tools: FakeAdkTools.Full);

        var steps = Plan(context);

        Assert.Contains("NTL-NET-023", context.Codes(IssueSeverity.Info));
        Assert.DoesNotContain(steps.ActionsOf<WriteTextFileAction>(), a => a.Content.Contains("Zq9-unused-pw", StringComparison.Ordinal));
        Assert.DoesNotContain(steps.ActionsOf<WriteTextFileAction>(), a => a.Sensitive);
    }

    [Fact]
    public void EmbeddedPassword_ThatCannotBeResolved_StopsTheKit()
    {
        var context = Deploy.Global(
            KitPreset(n =>
            {
                n.EmbedSharePassword = true;
                n.SharePassword = SecretValue.FromEnvironment("NTLIKE_TEST_SHARE_PASSWORD");
            }),
            secrets: new SecretResolver(environment: _ => null));

        Assert.Empty(Plan(context).Named("net-share"));
        Assert.Contains("NTL-SECRET-001", context.Codes(IssueSeverity.Error));
    }

    [Theory]
    [InlineData(true, false, "NTL-NET-003")]
    [InlineData(false, true, "NTL-NET-003")]
    public void EmbeddedPassword_WithoutAccountOrPassword_IsAskedAtStartup(bool withUser, bool withPassword, string code)
    {
        var context = Deploy.Global(KitPreset(n =>
        {
            n.EmbedSharePassword = true;
            n.ShareUser = withUser ? @"CORP\svc-deploy" : null;
            n.SharePassword = withPassword ? SecretValue.FromPlain("secret") : null;
        }));

        var steps = Plan(context);

        Assert.DoesNotContain(steps.ActionsOf<WriteTextFileAction>(), f => f.Content.Contains("secret", StringComparison.Ordinal) && f.Path.EndsWith("startnet.cmd", StringComparison.Ordinal));
        Assert.True(steps.WritesOutputFile(@"NetworkKit\WinPE\startnet.cmd"));
        Assert.Contains(code, context.Codes(IssueSeverity.Warning));
    }

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 1)]
    public void Menu_ProposesTheEditionsOfTheImage_ThePresetOneFirst(bool confirm, int entries)
    {
        var context = Deploy.Global(KitPreset(n =>
        {
            n.ConfirmBeforeWipe = confirm;
            n.ImageIndex = 2;
        }), TestContexts.IsoRequest(1, 2, 3));

        var menu = Plan(context).OutputFile(Share + @"\Scripts\menu.txt");

        Assert.Equal(TextFileEncoding.Ascii, menu.Encoding);
        var lines = menu.Content.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Where(l => l[0] != ';').ToList();
        Assert.Equal(entries, lines.Count);
        Assert.EndsWith(@"|Images\install.wim|2", lines[0], StringComparison.Ordinal);
        Assert.Equal(lines.Count, lines.Distinct().Count());
    }

    /// <summary>net.exe lit <c>\"</c> comme un guillemet du mot de passe : l'argument ne serait pas fermé.</summary>
    [Theory]
    [InlineData(@"fin\", @"set ""NTL_PASS=fin\\""", "%")]
    [InlineData(@"a\b%", @"set ""NTL_PASS=a\b%%""", "%")]
    [InlineData("pass\"&w%o^rd", @"set NTL_PASS=pass\^""^&w%%o^^rd", "!")]
    [InlineData("a\\\"\\", @"set NTL_PASS=a\\\^""\\", "!")]
    public void EmbeddedPassword_ReachesNetUseUnchanged(string password, string assignment, string mark)
    {
        var context = Deploy.Global(
            KitPreset(n =>
            {
                n.EmbedSharePassword = true;
                n.SharePassword = SecretValue.FromPlain(password);
            }),
            tools: FakeAdkTools.Full);

        var startnet = Plan(context).OutputFile(@"NetworkKit\WinPE\startnet.cmd").Content;

        Assert.Contains("\r\n" + assignment + "\r\n", startnet, StringComparison.Ordinal);
        Assert.Contains($"\r\nnet use {mark}NTL_DRIVE{mark} \"{mark}NTL_SHARE{mark}\" \"{mark}NTL_PASS{mark}\" /user:\"{mark}NTL_USER{mark}\" /persistent:no >nul\r\n", startnet, StringComparison.Ordinal);
        Assert.DoesNotContain("NTL-NET-006", context.Codes());
    }

    [Fact]
    public void EmbeddedPassword_WithAnAccent_IsRejected()
    {
        var context = Deploy.Global(KitPreset(n =>
        {
            n.EmbedSharePassword = true;
            n.SharePassword = SecretValue.FromPlain("été");
        }));

        Assert.Empty(Plan(context));
        Assert.Contains("NTL-NET-006", context.Codes(IssueSeverity.Error));
    }

    [Theory]
    [InlineData(@"C:\Deploy", "NTL-NET-001")]
    [InlineData(@"\\srv-deploy", "NTL-NET-001")]
    [InlineData(@"\\srv&deploy\share", "NTL-NET-001")]
    public void InvalidShare_StopsTheKit(string share, string code)
    {
        var context = Deploy.Global(KitPreset(n => n.SharePath = share));

        Assert.Empty(Plan(context));
        Assert.Contains(code, context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void InvalidShareUser_StopsTheKit()
    {
        var context = Deploy.Global(KitPreset(n => n.ShareUser = "svc\"deploy"));

        Assert.Empty(Plan(context));
        Assert.Contains("NTL-NET-006", context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void DiskLayoutNone_StopsTheKit()
    {
        var context = Deploy.Global(KitPreset(n => n.DiskLayout = DiskLayoutKind.None));

        Assert.Empty(Plan(context));
        Assert.Contains("NTL-NET-002", context.Codes(IssueSeverity.Error));
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 0)]
    public void NegativeDiskOrIndex_StopsTheKit(int disk, int index)
    {
        var context = Deploy.Global(KitPreset(n =>
        {
            n.DiskId = disk;
            n.ImageIndex = index;
        }));

        Assert.Empty(Plan(context));
        Assert.Contains("NTL-NET-007", context.Codes(IssueSeverity.Error));
    }

    [Theory]
    [InlineData(@"..\install.wim")]
    [InlineData(@"Images\install.vhdx")]
    [InlineData(@"Images\inst&all.wim")]
    [InlineData(@"Images\%PATH%.wim")]
    public void InvalidImageFileName_StopsTheKit(string fileName)
    {
        var context = Deploy.Global(KitPreset(n => n.ImageFileName = fileName));

        Assert.Empty(Plan(context));
        Assert.Contains("NTL-NET-016", context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void CustomImageFileName_IsUsedOnTheShare()
    {
        var context = Deploy.Global(KitPreset(n => n.ImageFileName = "Win11/Poste.wim"));

        var steps = Plan(context);

        Assert.Contains("set \"NTL_IMAGE=%NTL_SRC%\\Win11\\Poste.wim\"", steps.OutputFile(Share + @"\Scripts\deploy.cmd").Content, StringComparison.Ordinal);
        Assert.Equal(Deploy.Output + @"\" + Share + @"\Win11\Poste.wim", Assert.Single(Assert.Single(steps.Named("net-stage-image")).Actions.OfType<CopyAction>()).Destination);
    }

    /// <summary>Toutes les dispositions du modèle, avec et sans adaptation au micrologiciel.</summary>
    public static TheoryData<DiskLayoutKind, bool> DiskLayouts
    {
        get
        {
            var data = new TheoryData<DiskLayoutKind, bool>();
            foreach (var layout in Enum.GetValues<DiskLayoutKind>().Where(l => l != DiskLayoutKind.None))
            {
                data.Add(layout, false);
                data.Add(layout, true);
            }

            return data;
        }
    }

    /// <summary>Chaque disposition du modèle donne un kit complet : tout script diskpart appelé par deploy.cmd est sur le partage.</summary>
    [Theory]
    [MemberData(nameof(DiskLayouts))]
    public void EveryDiskLayout_HasTheDiskpartScriptsThatDeployCalls(DiskLayoutKind layout, bool autoDetect)
    {
        var context = Deploy.Global(KitPreset(n =>
        {
            n.DiskLayout = layout;
            n.AutoDetectFirmware = autoDetect;
        }));

        var steps = Plan(context);

        var deploy = steps.OutputFile(Share + @"\Scripts\deploy.cmd").Content;
        var bios = layout is DiskLayoutKind.BiosMbr or DiskLayoutKind.BiosMbrWithRecovery;
        foreach (var (file, expected) in new[] { ("diskpart-uefi.txt", !bios || autoDetect), ("diskpart-bios.txt", bios || autoDetect) })
        {
            Assert.Equal(expected, deploy.Contains(@"%NTL_SRC%\Scripts\" + file, StringComparison.Ordinal));
            Assert.Equal(expected, steps.WritesOutputFile(Share + @"\Scripts\" + file));
        }

        var recovery = layout is DiskLayoutKind.UefiGptWithRecovery or DiskLayoutKind.BiosMbrWithRecovery;
        var readme = steps.OutputFile(@"NetworkKit\README.md").Content;
        Assert.Contains(bios ? "disposition BIOS/MBR" : "disposition UEFI/GPT", readme, StringComparison.Ordinal);
        Assert.Equal(recovery, readme.Contains("avec partition de récupération", StringComparison.Ordinal));
        Assert.Equal(recovery, deploy.Contains("Reagentc.exe", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(DiskLayoutKind.BiosMbr)]
    [InlineData(DiskLayoutKind.BiosMbrWithRecovery)]
    public void Arm64_RejectsTheBiosLayout(DiskLayoutKind layout)
    {
        var context = Deploy.Global(KitPreset(n => n.DiskLayout = layout), Arm64Request());

        Assert.Empty(Plan(context));
        Assert.Contains("NTL-NET-019", context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void Arm64_Iso_IsUefiOnly()
    {
        var context = Deploy.Global(KitPreset(), Arm64Request(), tools: FakeAdkTools.Full);

        var steps = Plan(context);

        var media = Assert.Single(steps.Named("net-kit-media"));
        Assert.Contains(media.Actions.OfType<CopyAction>(), a => a.Source == FakeAdkTools.WinPERoot + @"\arm64\Media");
        var oscdimg = Assert.Single(Assert.Single(steps.Named("net-kit-iso")).Actions.OfType<RunProcessAction>());
        Assert.StartsWith("-bootdata:1#pEF,e,b\"" + FakeAdkTools.AdkRoot + "\\Deployment Tools\\arm64\\Oscdimg\\efisys.bin\"", oscdimg.Arguments, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("fr-FR")]
    [InlineData("040c")]
    public void InvalidKeyboardLayout_StopsTheKit(string layout)
    {
        var context = Deploy.Global(KitPreset(n => n.KeyboardLayout = layout));

        Assert.Empty(Plan(context));
        Assert.Contains("NTL-NET-012", context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void KeyboardLayout_IsOmittedWhenTheInputLocaleIsNotAnIdentifier()
    {
        var context = Deploy.Global(KitPreset(preset: p => p.Unattend.InputLocale = "fr-FR"));

        var steps = Plan(context);

        Assert.DoesNotContain("SetKeyboardLayout", steps.OutputFile(@"NetworkKit\WinPE\startnet.cmd").Content, StringComparison.Ordinal);
    }

    [Fact]
    public void OutOfRangeTimeout_IsClamped()
    {
        var context = Deploy.Global(KitPreset(n => n.NetworkTimeoutSeconds = 5));

        var steps = Plan(context);

        Assert.Contains("NTL-NET-018", context.Codes(IssueSeverity.Warning));
        Assert.Contains("set /a NTL_TIMEOUT=10\r\n", steps.OutputFile(@"NetworkKit\WinPE\startnet.cmd").Content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(DiskLayoutKind.UefiGptWithRecovery, false, "recovery", true)]
    [InlineData(DiskLayoutKind.BiosMbrWithRecovery, false, "recovery", true)]
    [InlineData(DiskLayoutKind.UefiGpt, false, "recovery", false)]
    [InlineData(DiskLayoutKind.UefiGpt, false, "efi", true)]
    [InlineData(DiskLayoutKind.BiosMbr, false, "efi", false)]
    [InlineData(DiskLayoutKind.BiosMbr, true, "efi", true)]
    [InlineData(DiskLayoutKind.BiosMbr, false, "system", true)]
    [InlineData(DiskLayoutKind.UefiGpt, false, "system", false)]
    [InlineData(DiskLayoutKind.UefiGpt, true, "system", true)]
    public void InvalidPartitionSizes_StopTheKitWhenTheyAreUsed(DiskLayoutKind layout, bool autoDetect, string partition, bool stops)
    {
        var context = Deploy.Global(KitPreset(
            n =>
            {
                n.DiskLayout = layout;
                n.AutoDetectFirmware = autoDetect;
            },
            p =>
            {
                p.Unattend.EfiPartitionSizeMb = partition == "efi" ? 50 : 300;
                p.Unattend.SystemPartitionSizeMb = partition == "system" ? 50 : 500;
                p.Unattend.RecoveryPartitionSizeMb = partition == "recovery" ? 4 : 1024;
            }));

        Assert.Equal(stops, Plan(context).Count == 0);
        Assert.Equal(stops, context.Codes(IssueSeverity.Error).Contains("NTL-NET-017"));
    }

    [Theory]
    [InlineData(2, false, null)]
    [InlineData(1, false, "n'est pas traitée par ce preset. Éditions traitées, par index dans l'image produite : 2 (Windows 11 Pro).")]
    [InlineData(3, false, "n'existe pas dans l'image produite")]
    [InlineData(1, true, null)]
    [InlineData(2, true, "n'existe pas dans l'image produite. Éditions traitées, par index dans l'image produite : 1 (Windows 11 Pro).")]
    public void ImageIndex_IsCheckedAgainstTheProducedImage(int index, bool removeOthers, string? problem)
    {
        var home = TestContexts.Windows11Pro(index: 1);
        home.Name = "Windows 11 Famille";
        var request = TestContexts.IsoRequest(2);
        request.KnownImages = [home, TestContexts.Windows11Pro(index: 2)];
        var context = Deploy.Global(KitPreset(n => n.ImageIndex = index, p => p.Output.RemoveOtherEditions = removeOthers), request);

        var steps = Plan(context);

        Assert.Contains("set \"NTL_INDEX=" + index + "\"", steps.OutputFile(Share + @"\Scripts\deploy.cmd").Content, StringComparison.Ordinal);
        if (problem is null)
        {
            Assert.DoesNotContain("NTL-NET-021", context.Codes());
            Assert.Contains("(index " + index + ", édition « Windows 11 Pro »)", steps.OutputFile(@"NetworkKit\README.md").Content, StringComparison.Ordinal);
        }
        else
        {
            var issue = Assert.Single(context.Issues, i => i.Code == "NTL-NET-021");
            Assert.Equal(IssueSeverity.Warning, issue.Severity);
            Assert.Contains(problem, issue.Message + " " + issue.Detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ImageIndex_IsNotCheckedWhenTheSourceIsUnknown()
    {
        var context = Deploy.Global(KitPreset(n => n.ImageIndex = 3), TestContexts.IsoRequest());

        _ = Plan(context);

        Assert.DoesNotContain("NTL-NET-021", context.Codes());
    }

    [Fact]
    public void Publish_CopiesTheShareTree_AfterTheOtherArtifacts()
    {
        var context = Deploy.Global(
            KitPreset(n => n.PublishToShare = true, p =>
            {
                p.Deployment.Fog.Enabled = true;
                p.Deployment.Fog.InstallClient = false;
            }),
            tools: FakeAdkTools.Full);

        var steps = Plan(context);

        var publish = Assert.Single(steps.Named("net-publish"));
        Assert.Equal(FailurePolicy.Continue, publish.OnFailure);
        var copy = Assert.Single(publish.Actions.OfType<CopyAction>());
        Assert.Equal(Deploy.Output + @"\" + Share, copy.Source);
        Assert.Equal(@"\\srv-deploy\NTLikeDeploy$", copy.Destination);
        var names = steps.Names();
        Assert.True(names.ToList().IndexOf("fog-capture-kit") < names.ToList().IndexOf("net-publish"));
        Assert.Contains("NTL-NET-026", context.Codes(IssueSeverity.Info));
    }

    [Fact]
    public void ApplyToBootImage_OnlyTouchesTheKitImage()
    {
        var preset = KitPreset();
        var winpe = TestContexts.Create(preset, kind: ImageTargetKind.BootWinPE);
        var setup = TestContexts.Create(preset, kind: ImageTargetKind.BootSetup);
        var kit = TestContexts.Create(preset, kind: ImageTargetKind.Kit);

        Assert.Empty(DeploymentPlanner.ApplyToBootImage(winpe));
        Assert.Empty(DeploymentPlanner.ApplyToBootImage(setup));
        var step = Assert.Single(DeploymentPlanner.ApplyToBootImage(kit));
        Assert.Equal(KitStartnet, Assert.Single(step.Actions.OfType<WriteTextFileAction>()).Path);
    }

    [Fact]
    public void ApplyToBootImage_WithoutKit_DoesNothing()
    {
        var kit = TestContexts.Create(Deploy.Preset(), kind: ImageTargetKind.Kit);

        Assert.Empty(DeploymentPlanner.ApplyToBootImage(kit));
    }
}
