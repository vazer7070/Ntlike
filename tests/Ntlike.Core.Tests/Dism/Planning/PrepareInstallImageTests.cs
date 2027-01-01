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
    public void Serviced_winre_of_an_interrupted_build_is_deleted()
    {
        var request = TestContexts.IsoRequest(6, 4);
        request.KnownImages = Editions();
        var context = Global(request);
        context.Preset.BootImage.ServiceWinRE = true;

        var workspace = ImagePlanner.PrepareInstallImage(context).ToList().Step("dism.workspace");

        Assert.Equal([@"C:\NTLike\Temp\global\winre-6", @"C:\NTLike\Temp\global\recovery-size.txt"], workspace.Actions.OfType<DeletePathAction>().Select(a => a.Path));
    }

    [Fact]
    public void Iso_PreparesWorkspaceAndConvertsMediaImageAtRuntime()
    {
        var request = TestContexts.IsoRequest(6);
        request.KnownImages = Editions();
        var context = Global(request);

        var steps = ImagePlanner.PrepareInstallImage(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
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

        // Signalé une seule fois, par MediaPlanner (NTL-MEDIA-004).
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void MediaFolder_WithoutCopy_IsReportedOnceInTheWholePlan()
    {
        var request = Request(SourceKind.MediaFolder, @"D:\Media\Win11", 1);
        request.CopySourceToWorkspace = false;

        var plan = new PlanBuilder().Build(new Preset { Name = "Test" }, request);

        var issue = Assert.Single(plan.Issues, i => i.Message.Contains("modifié sur place", StringComparison.Ordinal));
        Assert.Equal("NTL-MEDIA-004", issue.Code);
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

        PlanAssert.WellFormed(steps, context.Issues);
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

    /// <summary>La demande nomme une copie de travail : un .wim y est copié, un .esd converti, et l'image finale reste à côté d'elle.</summary>
    [Theory]
    [InlineData(@"D:\Images\install.wim", "install.copy")]
    [InlineData(@"D:\Images\install.esd", "install.convert")]
    [InlineData(@"E:\USB\sources\install.swm", "install.convert")]
    public void A_named_working_copy_keeps_the_source_and_the_output_folder_untouched(string source, string step)
    {
        const string working = @"C:\NTLike\Temp\composition\install.wim";
        var request = Request(SourceKind.Auto, source, 3);
        request.WorkingImagePath = working;
        var preset = new Preset();
        preset.Output.Compression = CompressionKind.Recovery;
        var context = Global(request, preset);

        var steps = ImagePlanner.PrepareInstallImage(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Equal(["dism.workspace", "dism.cleanup", step], steps.Select(s => s.Id.Split(':')[1]));
        var prepared = steps.Step(step);
        Assert.True(prepared.IsLongRunning);
        Assert.Equal(@"C:\NTLike\Temp\composition", Assert.IsType<CreateDirectoryAction>(prepared.Actions[0]).Path);
        if (step == "install.copy")
        {
            var copy = Assert.IsType<CopyAction>(prepared.Actions[1]);
            Assert.Equal((source, working, "Copie de install.wim dans l'espace de travail"), (copy.Source, copy.Destination, prepared.Title));
        }
        else
        {
            Assert.Equal($"'{working}'", Assert.IsType<PowerShellAction>(prepared.Actions[1]).Variable("NtlDestination"));
        }

        Assert.Equal(working, context.InstallImagePath);
        Assert.Equal(working, ImagePlanner.WorkingInstallImage(context));
        Assert.Empty(context.IssuesOf("NTL-DISM-006"));
        var told = Assert.Single(context.IssuesOf("NTL-DISM-005"));
        Assert.True(told.Severity == IssueSeverity.Info && told.Message.Length <= 120 && told.Message.Contains("la source n'est pas modifiée", StringComparison.Ordinal), told.Message);

        // Comprimée en ESD, l'image finale n'est pas écrite dans Output sous le nom de la source.
        Assert.Equal(@"C:\NTLike\Temp\composition\install.esd", ImagePlanner.DescribeFinalInstallImage(context).Path);
        Assert.True(ImagePlanner.CopiesSource(context));
    }

    /// <summary>Sans copie nommée, ou si c'est la source elle-même, rien ne change : un .wim est modifié sur place, un .esd converti dans Output.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData(@"d:\images\INSTALL.wim")]
    public void Without_a_named_working_copy_a_wim_is_still_serviced_in_place(string? named)
    {
        var request = TestContexts.WimRequest(@"D:\Images\install.wim", 3);
        request.WorkingImagePath = named;
        var context = Global(request);

        var steps = ImagePlanner.PrepareInstallImage(context).ToList();

        Assert.Equal(["dism.workspace", "dism.cleanup"], steps.Select(s => s.Id.Split(':')[1]));
        Assert.Equal(@"D:\Images\install.wim", context.InstallImagePath);
        Assert.Single(context.IssuesOf("NTL-DISM-006"));
        Assert.False(ImagePlanner.CopiesSource(context));
        Assert.Equal(@"D:\Images\install.wim", ImagePlanner.DescribeFinalInstallImage(context).Path);

        var converted = Global(Request(SourceKind.Esd, @"D:\Images\install.esd", 6));
        Assert.Equal(@"C:\NTLike\Output\install.wim", ImagePlanner.WorkingInstallImage(converted));
        Assert.Equal(@"C:\NTLike\Output\install.wim", ImagePlanner.DescribeFinalInstallImage(converted).Path);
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
        Assert.Equal("L'édition 9 n'existe pas dans l'image source.", missing.Message);
        Assert.Equal("Éditions disponibles : 1, 2, 3, 4, 5, 6, 7.", missing.Detail);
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
    public void ScriptsRunningDism_ReportItsProgress()
    {
        var media = ImagePlanner.PrepareInstallImage(Global(TestContexts.IsoRequest(1))).ToList();
        var esd = ImagePlanner.PrepareInstallImage(Global(Request(SourceKind.Esd, @"D:\Images\install.esd", 1))).ToList();

        Assert.Equal(ProcessOutputKind.Dism, Assert.Single(media.Scripts()).OutputKind);
        Assert.Equal(ProcessOutputKind.Dism, Assert.Single(esd.Scripts()).OutputKind);
    }

    [Theory]
    [InlineData("10.0.26100.1", 26200)]
    [InlineData("10.0.26100.1", 26100)]
    [InlineData("10.0.22621.2792", 22631)]
    [InlineData("10.0.19041.3636", 19045)]
    [InlineData("10.0.26100.1", 19045)]
    [InlineData(null, 26200)]
    public void SupportedImages_ProduceNoDismVersionWarning(string? dismVersion, int build)
    {
        var request = TestContexts.IsoRequest(6);
        request.KnownImages = [TestContexts.Windows11Pro(6, build)];
        var context = Global(request, tools: TestTools.System32(dismVersion));

        ImagePlanner.PrepareInstallImage(context).ToList();

        Assert.Empty(context.Issues);
    }

    [Fact]
    public void ImageNewerThanDism_WarnsOnceAndAdvisesANewerAdk()
    {
        var request = TestContexts.IsoRequest(6, 1);
        request.KnownImages = [TestContexts.Windows11Pro(1, 26200), TestContexts.Windows11Pro(6, 26200)];
        var context = Global(request, tools: TestTools.System32("10.0.22621.2792"));

        ImagePlanner.PrepareInstallImage(context).ToList();

        var issue = Assert.Single(context.Issues);
        Assert.Equal("NTL-DISM-035", issue.Code);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Equal("DISM 10.0.22621.2792 est plus ancien que l'image (build 26200).", issue.Message);
        Assert.Contains("ADK de la build 26100 ou plus récent", issue.Detail, StringComparison.Ordinal);
        Assert.Contains(@"C:\Windows\System32\dism.exe", issue.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ImageNewerThanDism_OnlyProcessedEditionsCount()
    {
        var request = TestContexts.IsoRequest(1);
        request.KnownImages = [TestContexts.Windows11Pro(1, 22631), TestContexts.Windows11Pro(6, 28000)];

        var supported = Global(request, tools: TestTools.System32("10.0.26100.1"));
        ImagePlanner.PrepareInstallImage(supported).ToList();
        Assert.Empty(supported.IssuesOf("NTL-DISM-035"));

        request.Indexes = [1, 6];
        var unsupported = Global(request, tools: TestTools.System32("10.0.26100.1"));
        ImagePlanner.PrepareInstallImage(unsupported).ToList();
        var issue = Assert.Single(unsupported.IssuesOf("NTL-DISM-035"));
        Assert.Contains("ADK de la build 28000 ou plus récent", issue.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ImageNewerThanDism_IsAlsoReportedForAnExistingMount()
    {
        var request = TestContexts.WimRequest(@"D:\Images\install.wim", 1);
        request.KnownImages = [TestContexts.Windows11Pro(1, 26100)];
        request.ExistingMountDirectory = @"D:\Mount";
        var context = Global(request, tools: TestTools.System32("10.0.19041.3636"));

        ImagePlanner.PrepareInstallImage(context).ToList();

        Assert.Single(context.IssuesOf("NTL-DISM-035"));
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
