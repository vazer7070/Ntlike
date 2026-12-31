using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Linux;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Planning;

/// <summary>Ce qu'un plan fait hors de l'image et de l'espace de travail est dit, quelle que soit la phase de l'étape.</summary>
public sealed class OutsideEffectsTests
{
    [Fact]
    public void EveryServerAShareAndAFolder_AreNamed()
    {
        var preset = new Preset { Name = "Poste" };
        var deployment = preset.Deployment;
        (deployment.Fog.Enabled, deployment.Fog.ServerUrl, deployment.Fog.ApiToken) = (true, "https://fog.exemple.test/fog", SecretValue.FromPlain("jeton"));
        (deployment.Fog.Publish.Enabled, deployment.Fog.Capture.Enabled) = (true, true);
        (deployment.Fog.Ssh.Enabled, deployment.Fog.Ssh.Host, deployment.Fog.Ssh.UserName, deployment.Fog.Ssh.Password) = (true, "ssh.exemple.test", "fog", SecretValue.FromPlain("mot-secret"));
        deployment.Fog.Capture.Method = FogCaptureMethod.Machine;
        (deployment.Wds.Enabled, deployment.Wds.RunImport, deployment.Wds.Server) = (true, true, "srv-wds");
        (deployment.Network.Enabled, deployment.Network.PublishToShare, deployment.Network.SharePath) = (true, true, @"\\srv-partage\images$");

        Assert.Equal(
            [@"\\srv-partage\images$", "WDS sur srv-wds (les images du même nom sont remplacées)", "https://fog.exemple.test/fog", "Hyper-V de cet ordinateur"],
            Destinations(preset, TestContexts.IsoRequest(1)));

        deployment.Fog.Capture.Method = FogCaptureMethod.Direct;
        Assert.Contains("ssh.exemple.test", Destinations(preset, TestContexts.IsoRequest(1)));
    }

    [Fact]
    public void ANewLocalFile_IsNotOutside_ButAShareIs()
    {
        var preset = new Preset { Name = "Poste" };
        preset.Output.CreateIso = true;
        (preset.Output.VirtualDisk.Enabled, preset.Output.VirtualDisk.Path) = (true, @"E:\Disques\poste.vhdx");
        Assert.Empty(Destinations(preset, TestContexts.IsoRequest(1)));

        preset.Output.IsoPath = @"\\srv\iso\poste.iso";
        Assert.Equal([@"\\srv\iso\poste.iso"], Destinations(preset, TestContexts.IsoRequest(1)));
    }

    [Fact]
    public void ALinuxScript_IsAnEffect_WhenTheBuildRunsIt()
    {
        var plan = LinuxStepTrial.Plan(l => l.Scripts.Items.AddRange(Enum.GetValues<LinuxScriptMoment>().Select(m => new LinuxScriptItem { Name = m.ToString(), Moment = m, Content = "echo " + m })));

        Assert.Equal(["Build", "Image", "ImageStart"], OutsideEffects.Of(plan).OfType<UserProgramEffect>().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.All(OutsideEffects.Of(plan).OfType<UserProgramEffect>(), p => Assert.Equal("echo " + p.Name, p.Text));
    }

    [Fact]
    public void LinuxNetworkFiles_InAChosenFolder_AreAnEffect()
    {
        Assert.DoesNotContain(OutsideEffects.Of(Plan(null)), e => e is DestinationEffect);
        Assert.Equal([new DestinationEffect(@"D:\Web\ntlike")], OutsideEffects.Of(Plan(@"D:\Web\ntlike")));

        static BuildPlan Plan(string? folder)
        {
            var preset = new Preset { Name = "Serveur", System = PresetSystem.Linux };
            (preset.Deployment.Pxe.Linux.Enabled, preset.Deployment.Pxe.Linux.Url, preset.Deployment.Pxe.Linux.Folder) = (true, "http://10.0.0.1/x", folder);
            return new PlanBuilder().Build(preset, new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/essai", LinuxImage = LinuxStepTrial.Image });
        }
    }

    /// <summary>Une nouvelle opération doit dire si elle sort de l'espace de travail.</summary>
    [Fact]
    public void EveryHostedAction_IsKnown()
    {
        string[] inside =
        [
            "CheckCompositionAction", "CloseLinuxSessionAction", "CollectIpxeProgramsAction", "DownloadSoftwareAction", "FogSnapinPackAction", "ImageSnapshotAction", "LinuxDownloadAction", "LinuxPictureAction",
            "LinuxScriptAction", "OpenLinuxSessionAction", "PlaceCompositionAction", "ProvisionComponentAction", "Restore2011LoaderAction", "SaveFogWindowsImageAction", "SwitchBootLoaderAction", "SwitchMediaLoaderAction", "UpdateDefenderAction",
            "VerifyBootFilesAction", "VerifyDriversAction", "VerifyLanguagesAction", "VerifyProtectionsAction", "VerifyUpdatesAction", "WriteLinuxNetworkAction",
        ];
        var silent = typeof(HostedAction).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(HostedAction)) && !t.IsAbstract && t.GetProperty(nameof(PlanAction.Effect))!.DeclaringType != t)
            .Select(t => t.Name);

        Assert.Equal(inside, silent.Order(StringComparer.Ordinal));
    }

    private static IEnumerable<string> Destinations(Preset preset, BuildRequest request) =>
        OutsideEffects.Of(new PlanBuilder().Build(preset, request)).OfType<DestinationEffect>().Select(d => d.Where);
}
