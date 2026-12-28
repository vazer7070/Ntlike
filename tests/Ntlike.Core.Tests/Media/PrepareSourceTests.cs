using Ntlike.Core.Imaging;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Media;

public class PrepareSourceTests
{
    private static readonly string[] WorkspaceDirectories =
    [
        @"C:\NTLike\Media",
        @"C:\NTLike\Mount\Install",
        @"C:\NTLike\Mount\WinRE",
        @"C:\NTLike\Mount\Boot",
        @"C:\NTLike\Mount\Kit",
        @"C:\NTLike\Scratch",
        @"C:\NTLike\Temp",
        @"C:\NTLike\Logs",
        @"C:\NTLike\Output",
    ];

    private static BuildRequest FolderRequest(string path = @"D:\Sources\Win11", bool copy = true) => new()
    {
        SourcePath = path,
        SourceKind = SourceKind.MediaFolder,
        WorkspaceRoot = TestContexts.Workspace,
        CopySourceToWorkspace = copy,
        Timestamp = TestContexts.FixedTime,
    };

    private static (PlanContext Context, List<PlanStep> Steps) Prepare(BuildRequest request, IPlanInputs? inputs = null)
    {
        var context = TestContexts.Create(new Preset { Name = "Test" }, request, kind: null, inputs: inputs);
        var steps = MediaPlanner.PrepareSource(context).ToList();
        PlanAssert.WellFormed(steps, context.Issues);
        return (context, steps);
    }

    private static string ScriptOf(PlanStep step) => Assert.IsType<PowerShellAction>(Assert.Single(step.Actions)).Script;

    private static void AssertWorkspaceStep(PlanStep step)
    {
        Assert.Equal("global:workspace:001", step.Id);
        Assert.Equal(PlanPhase.Prepare, step.Phase);
        Assert.Equal(WorkspaceDirectories, step.Actions.Cast<CreateDirectoryAction>().Select(a => a.Path));
        Assert.All(step.Actions, a => Assert.False(string.IsNullOrWhiteSpace(a.Description)));
    }

    [Fact]
    public void Iso_CreatesWorkspaceThenExtractsTheIso()
    {
        var (context, steps) = Prepare(TestContexts.IsoRequest());

        Assert.Equal(2, steps.Count);
        AssertWorkspaceStep(steps[0]);
        var extract = steps[1];
        Assert.Equal("global:media.extract:002", extract.Id);
        Assert.Equal(PlanPhase.Prepare, extract.Phase);
        Assert.True(extract.IsLongRunning);
        Assert.Empty(extract.Finally);
        Assert.Null(extract.TargetLabel);
        Assert.Empty(context.Issues);

        var script = ScriptOf(extract);
        Assert.Equal(@"'D:\ISO\Win11_25H2_French_x64.iso'", MediaTestData.Variable(script, "NtlIsoPath"));
        Assert.Equal(@"'C:\NTLike\Media'", MediaTestData.Variable(script, "NtlMedia"));
        Assert.Equal(@"'C:\NTLike\Temp\global\source.iso'", MediaTestData.Variable(script, "NtlStagingIso"));
        Assert.Contains("Mount-DiskImage -ImagePath $NtlIso -PassThru", script, StringComparison.Ordinal);
        Assert.Contains("Dismount-DiskImage -ImagePath $NtlMountedImage", script, StringComparison.Ordinal);
        Assert.Contains("Copy-NtlikeMediaTree -Source $NtlSourceRoot -Destination $NtlMedia", script, StringComparison.Ordinal);
        Assert.Contains("Clear-NtlikeReadOnly -Path $NtlMedia", script, StringComparison.Ordinal);
        Assert.Contains("Test-NtlikeMedia -Path $NtlMedia", script, StringComparison.Ordinal);
        // Le démontage (bloc finally du script) suit la copie.
        Assert.True(script.IndexOf("Copy-NtlikeMediaTree -Source $NtlSourceRoot", StringComparison.Ordinal)
            < script.IndexOf("Dismount-DiskImage -ImagePath $NtlMountedImage", StringComparison.Ordinal));
        ScriptChecks.AssertPowerShell51(script);
    }

    [Fact]
    public void Iso_MissingFileIsAnErrorWhenInputsAreReadable()
    {
        var (context, steps) = Prepare(TestContexts.IsoRequest(), new InMemoryPlanInputs());

        var issue = Assert.Single(context.Issues);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal(MediaIssues.IsoSourceNotFound, issue.Code);
        Assert.Equal(2, steps.Count);
    }

    [Fact]
    public void Iso_PresentFileRaisesNoIssue()
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\ISO\Win11_25H2_French_x64.iso", [1, 2, 3]);

        var (context, _) = Prepare(TestContexts.IsoRequest(), inputs);

        Assert.Empty(context.Issues);
    }

    [Fact]
    public void IsoAliases_RefuseExtractionOverTheSource()
    {
        var request = TestContexts.IsoRequest();
        request.SourcePath = @"C:\NTLike\Temp\..\Media\win.iso";

        var (context, steps) = Prepare(request);

        Assert.Equal(MediaIssues.IsoInsideWorkspaceMedia, Assert.Single(context.Issues).Code);
        Assert.Single(steps);
    }

    [Theory]
    [InlineData(@"C:\NTLike\Output\..\Media\Source", MediaIssues.SourceOverlapsWorkspace)]
    [InlineData(@"C:\Temp\..\NTLike", MediaIssues.SourceOverlapsWorkspace)]
    [InlineData(@"C:\Temp\..\NTLike\Media", MediaIssues.SourceIsWorkspaceMedia)]
    public void IsoAliases_NeverCopyOverlappingMediaTrees(string source, string code)
    {
        var (context, steps) = Prepare(FolderRequest(source));

        Assert.Equal(code, Assert.Single(context.Issues).Code);
        Assert.DoesNotContain(steps, step => step.Id.Contains(":media.copy:", StringComparison.Ordinal));
    }

    [Fact]
    public void Iso_InsideWorkspaceMediaIsRefused()
    {
        var request = TestContexts.IsoRequest();
        request.SourcePath = @"C:\NTLike\Media\win.iso";

        var (context, steps) = Prepare(request);

        Assert.Equal(MediaIssues.IsoInsideWorkspaceMedia, Assert.Single(context.Issues).Code);
        Assert.Equal("global:workspace:001", Assert.Single(steps).Id);
    }

    [Theory]
    [InlineData(SourceKind.Iso, "win.iso")]
    [InlineData(SourceKind.MediaFolder, @"Sources\Win11")]
    public void RelativeSourcePathIsRefused(SourceKind kind, string path)
    {
        var request = FolderRequest(path);
        request.SourceKind = kind;

        var (context, steps) = Prepare(request);

        var issue = Assert.Single(context.Issues);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal(MediaIssues.SourcePathNotRooted, issue.Code);
        Assert.Single(steps);
    }

    [Fact]
    public void MediaFolder_IsMirroredIntoTheWorkspace()
    {
        var (context, steps) = Prepare(FolderRequest(@"D:\Sources\Win11\"));

        Assert.Equal(2, steps.Count);
        AssertWorkspaceStep(steps[0]);
        Assert.Equal("global:media.copy:002", steps[1].Id);
        Assert.True(steps[1].IsLongRunning);
        Assert.Empty(context.Issues);
        Assert.Equal(@"C:\NTLike\Media", context.MediaRoot);

        var script = ScriptOf(steps[1]);
        Assert.Equal(@"'D:\Sources\Win11'", MediaTestData.Variable(script, "NtlSource"));
        Assert.Equal(@"'C:\NTLike\Media'", MediaTestData.Variable(script, "NtlMedia"));
        Assert.Contains("Copy-NtlikeMediaTree -Source $NtlSource -Destination $NtlMedia", script, StringComparison.Ordinal);
        Assert.Contains("'/MIR', '/COPY:DT', '/DCOPY:T'", script, StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(script);
    }

    [Fact]
    public void MediaFolder_InPlaceIsVerifiedAndReported()
    {
        var (context, steps) = Prepare(FolderRequest(@"E:\", copy: false));

        Assert.Equal(2, steps.Count);
        Assert.Equal("global:media.verify:002", steps[1].Id);
        var issue = Assert.Single(context.Issues);
        Assert.Equal(IssueSeverity.Info, issue.Severity);
        Assert.Equal(MediaIssues.MediaFolderInPlace, issue.Code);

        var script = ScriptOf(steps[1]);
        Assert.Equal(@"'E:\'", MediaTestData.Variable(script, "NtlMedia"));
        Assert.Contains("Clear-NtlikeReadOnly -Path $NtlMedia", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Copy-NtlikeMediaTree -Source", script, StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(script);
    }

    [Fact]
    public void MediaFolder_AlreadyTheWorkspaceMediaIsUsedInPlace()
    {
        var (context, steps) = Prepare(FolderRequest(@"c:\ntlike\media"));

        Assert.Equal(MediaIssues.SourceIsWorkspaceMedia, Assert.Single(context.Issues).Code);
        Assert.Equal("global:media.verify:002", steps[1].Id);
    }

    [Theory]
    [InlineData(@"C:\NTLike\Media\Win11")]
    [InlineData(@"C:\NTLike")]
    [InlineData(@"C:\")]
    public void MediaFolder_OverlappingTheWorkspaceIsRefused(string source)
    {
        var (context, steps) = Prepare(FolderRequest(source));

        var issue = Assert.Single(context.Issues);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal(MediaIssues.SourceOverlapsWorkspace, issue.Code);
        Assert.Single(steps);
    }

    [Fact]
    public void MediaFolder_InputsAreChecked()
    {
        var (missing, _) = Prepare(FolderRequest(), new InMemoryPlanInputs());
        Assert.Equal(new[] { MediaIssues.MediaFolderNotFound }, missing.Issues.Select(i => i.Code));

        var noImage = new InMemoryPlanInputs().AddText(@"D:\Sources\Win11\setup.exe", "x").AddText(@"D:\Sources\Win11\sources\boot.wim", "x");
        var (noInstall, _) = Prepare(FolderRequest(), noImage);
        Assert.Equal(new[] { MediaIssues.InstallImageMissing }, noInstall.Issues.Select(i => i.Code));
        Assert.Equal(IssueSeverity.Error, noInstall.Issues[0].Severity);

        var several = new InMemoryPlanInputs()
            .AddText(@"D:\Sources\Win11\sources\install.wim", "x")
            .AddText(@"D:\Sources\Win11\sources\install.esd", "x");
        var (both, _) = Prepare(FolderRequest(), several);
        Assert.Equal(new[] { MediaIssues.SeveralInstallImages, MediaIssues.BootImageMissing }, both.Issues.Select(i => i.Code));
        Assert.All(both.Issues, i => Assert.Equal(IssueSeverity.Warning, i.Severity));

        var complete = new InMemoryPlanInputs()
            .AddText(@"D:\Sources\Win11\sources\install.swm", "x")
            .AddText(@"D:\Sources\Win11\sources\boot.wim", "x");
        var (ok, _) = Prepare(FolderRequest(), complete);
        Assert.Empty(ok.Issues);
    }

    [Theory]
    [InlineData(SourceKind.Wim, @"D:\Images\install.wim")]
    [InlineData(SourceKind.Esd, @"D:\Images\install.esd")]
    [InlineData(SourceKind.Swm, @"D:\Images\install.swm")]
    public void ImageFile_OnlyCreatesTheWorkspace(SourceKind kind, string path)
    {
        var request = TestContexts.WimRequest(path);
        request.SourceKind = kind;

        var (context, steps) = Prepare(request);

        AssertWorkspaceStep(Assert.Single(steps));
        Assert.Empty(context.Issues);
        Assert.Null(context.MediaRoot);
    }

    [Fact]
    public void MissingSourceIsAnError()
    {
        var request = TestContexts.IsoRequest();
        request.SourcePath = "  ";
        request.SourceKind = SourceKind.Auto;

        var (context, steps) = Prepare(request);

        Assert.Single(steps);
        var issue = Assert.Single(context.Issues);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal(MediaIssues.SourceMissing, issue.Code);
    }

    [Fact]
    public void ExistingMount_ReusesTheMediaWithoutCopy()
    {
        var request = TestContexts.IsoRequest(6);
        request.ExistingMountDirectory = @"C:\NTLike\Mount\Install";

        var (context, steps) = Prepare(request);

        AssertWorkspaceStep(Assert.Single(steps));
        var issue = Assert.Single(context.Issues);
        Assert.Equal(IssueSeverity.Info, issue.Severity);
        Assert.Equal(MediaIssues.MediaReused, issue.Code);
    }

    [Fact]
    public void ExistingMount_WithImageFileRaisesNoIssue()
    {
        var request = TestContexts.WimRequest();
        request.ExistingMountDirectory = @"C:\Mount";

        var (context, steps) = Prepare(request);

        Assert.Single(steps);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void NothingForAnImageTarget()
    {
        var context = TestContexts.Create(kind: ImageTargetKind.Install);

        Assert.Empty(MediaPlanner.PrepareSource(context));
    }

    [Fact]
    public void PlanBuilder_StartsWithTheWorkspaceAndTheExtraction()
    {
        var plan = new PlanBuilder().Build(new Preset { Name = "Test" }, TestContexts.IsoRequest());

        Assert.Equal("global:workspace:001", plan.Steps[0].Id);
        Assert.Equal("global:media.extract:002", plan.Steps[1].Id);
        Assert.DoesNotContain(plan.Issues, i => i.Code.StartsWith("NTL-MEDIA-", StringComparison.Ordinal) && i.Severity == IssueSeverity.Error);
    }
}
