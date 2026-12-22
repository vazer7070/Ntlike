using Ntlike.Core.Dism;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Dism.Planning;

public class FinalizeBootImageTests
{
    private static Preset Preset(Action<Preset> configure)
    {
        var preset = new Preset { Name = "Test" };
        preset.BootImage.Enabled = true;
        configure(preset);
        return preset;
    }

    [Fact]
    public void ProcessedBootImage_IsRebuiltOptionally()
    {
        var context = TestContexts.Create(Preset(_ => { }), kind: null);

        var step = Assert.Single(ImagePlanner.FinalizeBootImage(context));

        Assert.StartsWith("global:boot.rebuild:", step.Id, StringComparison.Ordinal);
        Assert.Equal(PlanPhase.BootImage, step.Phase);
        Assert.Equal(FailurePolicy.Continue, step.OnFailure);
        Assert.True(step.IsLongRunning);
        var script = Assert.IsType<PowerShellAction>(Assert.Single(step.Actions));
        Assert.Equal(@"'C:\NTLike\Media\sources\boot.wim'", script.Variable("NtlBootWim"));
        Assert.Equal(@"'C:\NTLike\Temp\global\boot-export.wim'", script.Variable("NtlWorkFile"));
        Assert.Equal(ProcessOutputKind.Dism, script.OutputKind);
        Assert.Contains("WIM Bootable", script.Body(), StringComparison.Ordinal);
        Assert.Contains("/Bootable", script.Body(), StringComparison.Ordinal);
        Assert.Equal(@"C:\NTLike\Temp\global\boot-export.wim", Assert.IsType<DeletePathAction>(Assert.Single(step.Finally)).Path);
    }

    [Fact]
    public void MediaFolderInPlace_RebuildsItsBootImage()
    {
        var request = DismPlanKit.Request(SourceKind.MediaFolder, @"E:\Support", 1);
        request.CopySourceToWorkspace = false;
        var context = TestContexts.Create(Preset(_ => { }), request, kind: null);

        var step = Assert.Single(ImagePlanner.FinalizeBootImage(context));

        Assert.Equal(@"'E:\Support\sources\boot.wim'", Assert.IsType<PowerShellAction>(step.Actions[0]).Variable("NtlBootWim"));
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("noRebuild")]
    [InlineData("noIndex")]
    [InlineData("noMedia")]
    public void NothingToRebuild_ProducesNoStep(string scenario)
    {
        var preset = Preset(p =>
        {
            switch (scenario)
            {
                case "disabled":
                    p.BootImage.Enabled = false;
                    break;
                case "noRebuild":
                    p.Output.RebuildImage = false;
                    break;
                case "noIndex":
                    p.BootImage.ProcessWinPE = false;
                    p.BootImage.ProcessSetup = false;
                    break;
            }
        });
        var request = scenario == "noMedia" ? TestContexts.WimRequest(@"D:\Images\install.wim", 1) : TestContexts.IsoRequest(1);
        var context = TestContexts.Create(preset, request, kind: null);

        Assert.Empty(ImagePlanner.FinalizeBootImage(context));
    }
}
