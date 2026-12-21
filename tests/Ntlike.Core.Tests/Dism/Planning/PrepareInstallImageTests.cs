using Ntlike.Core.Dism;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.Dism.Planning.DismPlanKit;

namespace Ntlike.Core.Tests.Dism.Planning;

public class PrepareInstallImageTests
{
    private static PlanContext Global(BuildRequest request, Preset? preset = null, IToolLocator? tools = null) =>
        TestContexts.Create(preset, request, kind: null, tools: tools);

    [Fact]
    public void Iso_PreparesWorkspaceAndConvertsMediaImageAtRuntime()
    {
        var request = TestContexts.IsoRequest(6);
        request.KnownImages = Editions();
        var context = Global(request);

        var steps = ImagePlanner.PrepareInstallImage(context).ToList();

        PlanAssert.WellFormed(steps);
        Assert.Equal(["global:dism.workspace:001", "global:dism.cleanup:002", "global:install.prepare:003"], steps.Select(s => s.Id));
        var workspace = steps.Step("dism.workspace");
        Assert.Equal(PlanPhase.Prepare, workspace.Phase);
        Assert.Equal(FailurePolicy.Abort, workspace.OnFailure);
        Assert.Equal(
            [@"C:\NTLike\Logs", @"C:\NTLike\Scratch", @"C:\NTLike\Temp", @"C:\NTLike\Mount"],
            workspace.Actions.Select(a => Assert.IsType<CreateDirectoryAction>(a).Path));

        var cleanupStep = steps.Step("dism.cleanup");
        Assert.Equal(FailurePolicy.Continue, cleanupStep.OnFailure);
        var cleanup = Assert.IsType<RunProcessAction>(Assert.Single(cleanupStep.Actions));
        Assert.Equal($"/Cleanup-Mountpoints {Log}", cleanup.Arguments);
        Assert.True(cleanup.AllowFailure);
        Assert.Equal(ProcessOutputKind.Dism, cleanup.OutputKind);

        var prepare = steps.Step("install.prepare");
        Assert.True(prepare.IsLongRunning);
        var script = Assert.IsType<PowerShellAction>(Assert.Single(prepare.Actions));
        Assert.Equal(@"'C:\NTLike\Media\sources'", script.Variable("NtlSources"));
        Assert.Equal(@"'C:\NTLike\Media\sources\install.wim'", script.Variable("NtlWim"));
        Assert.Equal(@"'C:\NTLike\Media\sources\install.esd'", script.Variable("NtlEsd"));
        Assert.Equal(@"'C:\NTLike\Media\sources\install.swm'", script.Variable("NtlSwm"));
        Assert.Equal(@"'C:\NTLike\Media\sources\install*.swm'", script.Variable("NtlSwmPattern"));
        Assert.Equal(@"'C:\NTLike\Temp\global\install-convert.wim'", script.Variable("NtlWorkFile"));
        Assert.Contains("Invoke-NtlikePrepareMedia", script.Body(), StringComparison.Ordinal);
        Assert.Equal(@"C:\NTLike\Temp\global\install-convert.wim", Assert.IsType<DeletePathAction>(Assert.Single(prepare.Finally)).Path);

        Assert.Equal(@"C:\NTLike\Media\sources\install.wim", context.InstallImagePath);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void MediaFolder_WithoutCopy_IsServicedInPlace()
    {
        var request = Request(SourceKind.MediaFolder, @"D:\Media\Win11");
        request.CopySourceToWorkspace = false;
        request.Indexes = [1];
        var context = Global(request);

        var steps = ImagePlanner.PrepareInstallImage(context).ToList();

        var script = Assert.IsType<PowerShellAction>(steps.Step("install.prepare").Actions.Single());
        Assert.Equal(@"'D:\Media\Win11\sources'", script.Variable("NtlSources"));
        Assert.Equal(@"D:\Media\Win11\sources\install.wim", context.InstallImagePath);
        var issue = Assert.Single(context.IssuesOf("NTL-DISM-006"));
        Assert.Equal(IssueSeverity.Info, issue.Severity);
        Assert.Contains(@"D:\Media\Win11", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MediaFolder_WithCopy_UsesWorkspaceMedia()
    {
        var request = Request(SourceKind.MediaFolder, @"D:\Media\Win11", 1);
        var context = Global(request);

        var steps = ImagePlanner.PrepareInstallImage(context).ToList();

        Assert.Equal(@"'C:\NTLike\Media\sources'", Assert.IsType<PowerShellAction>(steps.Step("install.prepare").Actions.Single()).Variable("NtlSources"));
        Assert.Empty(context.IssuesOf("NTL-DISM-006"));
    }

    [Fact]
    public void Wim_IsServicedInPlace()
    {
        var context = Global(TestContexts.WimRequest(@"D:\Images\install.wim", 3));

        var steps = ImagePlanner.PrepareInstallImage(context).ToList();

        Assert.Equal(["dism.workspace", "dism.cleanup"], steps.Select(s => s.Id.Split(':')[1]));
        Assert.Equal(@"D:\Images\install.wim", context.InstallImagePath);
        Assert.Contains(@"D:\Images\install.wim", Assert.Single(context.IssuesOf("NTL-DISM-006")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Esd_IsConvertedToWorkspaceOutputWim()
    {
        var context = Global(Request(SourceKind.Esd, @"D:\Images\install.esd", 6));

        var steps = ImagePlanner.PrepareInstallImage(context).ToList();

        PlanAssert.WellFormed(steps);
        var convert = steps.Step("install.convert");
        Assert.Equal("Conversion de install.esd en install.wim", convert.Title);
        Assert.True(convert.IsLongRunning);
        Assert.Equal(@"C:\NTLike\Output", Assert.IsType<CreateDirectoryAction>(convert.Actions[0]).Path);
        var script = Assert.IsType<PowerShellAction>(convert.Actions[1]);
        Assert.Equal(@"'D:\Images\install.esd'", script.Variable("NtlSource"));
        Assert.Equal("$null", script.Variable("NtlSwmPattern"));
        Assert.Equal(@"'C:\NTLike\Output\install.wim'", script.Variable("NtlDestination"));
        Assert.Contains("Convert-NtlikeInstallImage -Source $NtlSource", script.Body(), StringComparison.Ordinal);
        Assert.Equal(@"C:\NTLike\Output\install.wim", context.InstallImagePath);
        Assert.Equal(IssueSeverity.Info, Assert.Single(context.IssuesOf("NTL-DISM-005")).Severity);
    }

    [Fact]
    public void Swm_ExportsFromAllParts()
    {
        var context = Global(Request(SourceKind.Auto, @"E:\USB\sources\install.swm", 2));

        var steps = ImagePlanner.PrepareInstallImage(context).ToList();

        var script = Assert.IsType<PowerShellAction>(steps.Step("install.convert").Actions[1]);
        Assert.Equal(@"'E:\USB\sources\install.swm'", script.Variable("NtlSource"));
        Assert.Equal(@"'E:\USB\sources\install*.swm'", script.Variable("NtlSwmPattern"));
        Assert.Equal(@"C:\NTLike\Output\install.wim", context.InstallImagePath);
    }

    [Fact]
    public void ExistingMount_OnlyPreparesWorkspace()
    {
        var request = TestContexts.IsoRequest(6);
        request.ExistingMountDirectory = @"D:\Mount";
        var context = Global(request);
        var before = context.InstallImagePath;

        var step = Assert.Single(ImagePlanner.PrepareInstallImage(context));

        Assert.All(step.Actions, a => Assert.IsType<CreateDirectoryAction>(a));
        Assert.Equal(before, context.InstallImagePath);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Editions_AreValidatedAgainstKnownImages()
    {
        var request = TestContexts.IsoRequest(6, 9, 0);
        request.KnownImages = Editions();
        var context = Global(request);

        ImagePlanner.PrepareInstallImage(context).ToList();

        var missing = Assert.Single(context.IssuesOf("NTL-DISM-001"));
        Assert.Equal(IssueSeverity.Error, missing.Severity);
        Assert.Equal("L'édition 9 n'existe pas dans l'image source (éditions disponibles : 1, 2, 3, 4, 5, 6, 7).", missing.Message);
        Assert.Equal(IssueSeverity.Error, Assert.Single(context.IssuesOf("NTL-DISM-003")).Severity);
    }

    [Fact]
    public void UnknownEditions_AreReported()
    {
        var context = Global(TestContexts.IsoRequest());

        ImagePlanner.PrepareInstallImage(context).ToList();

        Assert.Equal(IssueSeverity.Info, Assert.Single(context.IssuesOf("NTL-DISM-002")).Severity);
    }

    [Fact]
    public void ExistingMount_WithSeveralEditions_Warns()
    {
        var request = TestContexts.IsoRequest(6, 4);
        request.ExistingMountDirectory = @"D:\Mount";
        var context = Global(request);

        ImagePlanner.PrepareInstallImage(context).ToList();

        var issue = Assert.Single(context.IssuesOf("NTL-DISM-004"));
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Contains("édition 6", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfiguredDism_IsUsedByCommandsAndScripts()
    {
        var context = Global(TestContexts.IsoRequest(1), tools: new AdkTools());

        var steps = ImagePlanner.PrepareInstallImage(context).ToList();

        Assert.Equal(AdkTools.AdkDism, steps.SelectMany(s => s.Actions).OfType<RunProcessAction>().Single().FileName);
        Assert.Equal(ImagePlanner.PowerShellLiteral(AdkTools.AdkDism), steps.Scripts().Single().Variable("NtlDism"));
        Assert.Equal(@"'C:\NTLike\Logs\dism.log'", steps.Scripts().Single().Variable("NtlDismLog"));
    }
}
