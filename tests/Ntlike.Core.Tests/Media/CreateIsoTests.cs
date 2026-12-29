using Ntlike.Core.Imaging;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Media;

public class CreateIsoTests
{
    private const string BootWimMount =
        """dism.exe /Mount-Image /ImageFile:"C:\NTLike\Media\sources\boot.wim" /Index:1 /MountDir:"C:\NTLike\Mount\Boot" /ReadOnly /English /LogPath:"C:\NTLike\Logs\dism.log" """;

    private const string BootWimUnmount =
        """dism.exe /Unmount-Image /MountDir:"C:\NTLike\Mount\Boot" /Discard /English /LogPath:"C:\NTLike\Logs\dism.log" """;

    private static Preset IsoPreset(Action<OutputOptions>? configure = null)
    {
        var preset = new Preset { Name = "Poste Bureau" };
        preset.Output.CreateIso = true;
        configure?.Invoke(preset.Output);
        return preset;
    }

    private static (PlanContext Context, List<PlanStep> Steps) Plan(
        Preset preset,
        BuildRequest? request = null,
        IToolLocator? tools = null,
        IPlanInputs? inputs = null)
    {
        var context = TestContexts.Create(preset, request ?? TestContexts.IsoRequest(), kind: null, tools: tools ?? FakeTools.WithAdk, inputs: inputs);
        var steps = MediaPlanner.CreateIso(context).ToList();
        PlanAssert.WellFormed(steps, context.Issues);
        return (context, steps);
    }

    private static string CreateScript(IEnumerable<PlanStep> steps) =>
        steps.Single(s => s.Id.Contains(":iso.create:", StringComparison.Ordinal)).Actions.OfType<PowerShellAction>().Single().Script;

    private static List<string> CandidateLines(string script) =>
        script.Split("\r\n").Where(l => l.StartsWith("    [pscustomobject]@{ Certificate = ", StringComparison.Ordinal)).ToList();

    [Fact]
    public void NotRequested_ProducesNothing()
    {
        var (context, steps) = Plan(new Preset { Name = "Test" });

        Assert.Empty(steps);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Default_UpdatesBootFilesThenRunsOscdimg()
    {
        var (context, steps) = Plan(IsoPreset());

        Assert.Equal(new[] { "global:iso.bootfiles.verify:001", "global:iso.bootfiles:002", "global:iso.create:003", "global:iso.secureboot:004" }, steps.Select(s => s.Id));
        Assert.All(steps, s => Assert.Equal(PlanPhase.Iso, s.Phase));
        Assert.Equal(new[] { false, true, true, false }, steps.Select(s => s.IsLongRunning));
        Assert.Equal(new[] { MediaIssues.Uefi2023Auto }, context.Issues.Select(i => i.Code));
        Assert.Equal(IssueSeverity.Info, context.Issues[0].Severity);

        // La vérification est dans une étape à part : son échec ne déclenche pas le démontage sans enregistrement de la suivante.
        Assert.Empty(steps[0].Finally);
        var verify = Assert.IsType<PowerShellAction>(Assert.Single(steps[0].Actions));
        Assert.False(verify.AllowFailure);
        Assert.Equal(@"'C:\NTLike\Mount\Boot'", MediaTestData.Variable(verify.Script, "NtlBootMount"));
        ScriptChecks.AssertPowerShell51(verify.Script);

        var bootFiles = steps[1];
        var mount = Assert.Single(bootFiles.Actions.OfType<RunProcessAction>());
        Assert.Equal(BootWimMount.TrimEnd(), mount.FileName + " " + mount.Arguments);
        Assert.True(mount.AllowFailure);
        var unmount = Assert.IsType<RunProcessAction>(Assert.Single(bootFiles.Finally));
        Assert.Equal(BootWimUnmount.TrimEnd(), unmount.FileName + " " + unmount.Arguments);
        Assert.True(unmount.AllowFailure);
        var update = Assert.Single(bootFiles.Actions.OfType<PowerShellAction>()).Script;
        Assert.Equal("'Auto'", MediaTestData.Variable(update, "NtlChoice"));
        Assert.Equal("'bootx64.efi'", MediaTestData.Variable(update, "NtlLoaderName"));
        Assert.Equal(@"'C:\NTLike\Mount\Boot'", MediaTestData.Variable(update, "NtlBootMount"));
        Assert.Equal(@"'C:\NTLike\Media'", MediaTestData.Variable(update, "NtlMedia"));
        ScriptChecks.AssertPowerShell51(update);

        var script = CreateScript(steps);
        Assert.Equal("'" + FakeTools.AdkOscdimg + "'", MediaTestData.Variable(script, "NtlOscdimg"));
        Assert.Equal(@"'C:\NTLike\Output\Poste Bureau.iso'", MediaTestData.Variable(script, "NtlIsoPath"));
        Assert.Equal("'NTLIKE_WIN'", MediaTestData.Variable(script, "NtlLabel"));
        Assert.Equal("'NTLIKE_WIN'", MediaTestData.Variable(script, "NtlImapiLabel"));
        Assert.Equal("$false", MediaTestData.Variable(script, "NtlSplitImage"));
        Assert.Equal("@(", MediaTestData.Variable(script, "NtlCandidates"));
        var candidates = CandidateLines(script);
        Assert.Equal(4, candidates.Count);
        Assert.Equal(
            """    [pscustomobject]@{ Certificate = 'UefiCa2023'; BootMode = 'BiosAndUefi'; BiosBootFile = 'C:\NTLike\Media\boot\etfsboot.com'; UefiBootFile = 'C:\NTLike\Media\efi\microsoft\boot\efisys_EX.bin'; Arguments = '-m -o -u2 -udfver102 -lNTLIKE_WIN -bootdata:2#p0,e,b"C:\NTLike\Media\boot\etfsboot.com"#pEF,e,b"C:\NTLike\Media\efi\microsoft\boot\efisys_EX.bin" "C:\NTLike\Media"'; Notes = @() },""",
            candidates[0]);
        Assert.StartsWith("""    [pscustomobject]@{ Certificate = 'Pca2011'; BootMode = 'BiosAndUefi'; BiosBootFile = 'C:\NTLike\Media\boot\etfsboot.com'; UefiBootFile = 'C:\NTLike\Media\efi\microsoft\boot\efisys.bin'; """, candidates[2], StringComparison.Ordinal);
        Assert.StartsWith("""    [pscustomobject]@{ Certificate = 'Pca2011'; BootMode = 'UefiOnly'; BiosBootFile = $null; """, candidates[3], StringComparison.Ordinal);
        Assert.Contains("$NtlCandidate.Arguments + ' ' + (ConvertTo-NtlikeArgument $NtlPartialIso)", script, StringComparison.Ordinal);
        Assert.Contains("Invoke-NtlikeProcess -FilePath $NtlOscdimg -Arguments $NtlArguments", script, StringComparison.Ordinal);
        Assert.Contains("New-NtlikeImapiIso -MediaRoot $NtlMedia -IsoPath $NtlPartialIso", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Remove-Item -LiteralPath $NtlIsoPath", script, StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(script);

        var directory = Assert.IsType<CreateDirectoryAction>(steps[2].Actions[0]);
        Assert.Equal(@"C:\NTLike\Output", directory.Path);
    }

    [Fact]
    public void Pca2011_TakesTheUpdated2011LoaderFromBootWim()
    {
        var (context, steps) = Plan(IsoPreset(o =>
        {
            o.IsoBootCertificate = IsoBootCertificate.Pca2011;
            o.IsoNoPrompt = true;
        }));

        var step = steps[2];
        Assert.Equal("global:iso.create:003", step.Id);
        Assert.Equal("'Pca2011'", MediaTestData.Variable(steps[1].Actions.OfType<PowerShellAction>().Single().Script, "NtlChoice"));
        Assert.True(steps[1].Actions.OfType<RunProcessAction>().Single().AllowFailure);
        Assert.EndsWith(".iso.partial.iso", Assert.IsType<DeletePathAction>(Assert.Single(step.Finally)).Path, StringComparison.Ordinal);
        Assert.Empty(context.Issues);
        Assert.Empty(step.Actions.OfType<RunProcessAction>());
        var candidates = CandidateLines(CreateScript(steps));
        Assert.Equal(4, candidates.Count);
        Assert.Contains(@"efisys_noprompt.bin""", candidates[0], StringComparison.Ordinal);
        Assert.All(candidates, c => Assert.Contains("Certificate = 'Pca2011'", c, StringComparison.Ordinal));
    }

    [Fact]
    public void UefiCa2023_IsRequired()
    {
        var (context, steps) = Plan(IsoPreset(o => o.IsoBootCertificate = IsoBootCertificate.UefiCa2023));

        var issue = Assert.Single(context.Issues);
        Assert.Equal(MediaIssues.Uefi2023Forced, issue.Code);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.False(steps[1].Actions.OfType<RunProcessAction>().Single().AllowFailure);
        Assert.Equal("'UefiCa2023'", MediaTestData.Variable(steps[1].Actions.OfType<PowerShellAction>().Single().Script, "NtlChoice"));
        Assert.All(CandidateLines(CreateScript(steps)), c => Assert.Contains("Certificate = 'UefiCa2023'", c, StringComparison.Ordinal));
    }

    [Fact]
    public void WithoutAdk_FallsBackToImapi()
    {
        var (context, steps) = Plan(IsoPreset(o =>
        {
            o.IsoLabel = "NTLIKE-WIN11-PRO-X64";
            o.IsoBootCertificate = IsoBootCertificate.Pca2011;
        }), tools: FakeTools.WithoutAdk);

        Assert.Equal(new[] { MediaIssues.ImapiFallback, MediaIssues.ImapiLabelAdjusted }, context.Issues.Select(i => i.Code));
        var script = CreateScript(steps);
        Assert.Equal("''", MediaTestData.Variable(script, "NtlOscdimg"));
        Assert.Equal("'NTLIKE-WIN11-PRO-X64'", MediaTestData.Variable(script, "NtlLabel"));
        Assert.Equal("'NTLIKE_WIN11_PR'", MediaTestData.Variable(script, "NtlImapiLabel"));
        Assert.Contains("IMAPI2FS.MsftFileSystemImage", script, StringComparison.Ordinal);
        Assert.Contains("[Ntlike.Media.IsoStreamWriter]::Write($IsoPath, [ref]$result.ImageStream", script, StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(script);
    }

    [Fact]
    public void InvalidLabel_IsSanitized()
    {
        var (context, steps) = Plan(IsoPreset(o =>
        {
            o.IsoLabel = "Windows 11 Pro (FR)";
            o.IsoBootCertificate = IsoBootCertificate.Pca2011;
        }));

        var issue = Assert.Single(context.Issues);
        Assert.Equal(MediaIssues.InvalidLabel, issue.Code);
        Assert.Equal("output.isoLabel", issue.Path);
        var script = CreateScript(steps);
        Assert.Equal("'Windows_11_Pro_FR'", MediaTestData.Variable(script, "NtlLabel"));
        Assert.Contains("-lWindows_11_Pro_FR -bootdata:2#p0", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Arm64_IsUefiOnly()
    {
        var request = TestContexts.IsoRequest();
        request.KnownImages = [MediaTestData.Edition(ImageArchitecture.Arm64)];

        var (context, steps) = Plan(IsoPreset(), request);

        Assert.Equal(new[] { MediaIssues.Arm64UefiOnly, MediaIssues.Uefi2023Auto }, context.Issues.Select(i => i.Code));
        Assert.Equal("'bootaa64.efi'", MediaTestData.Variable(steps[1].Actions.OfType<PowerShellAction>().Single().Script, "NtlLoaderName"));
        var candidates = CandidateLines(CreateScript(steps));
        Assert.Equal(2, candidates.Count);
        Assert.All(candidates, c => Assert.Contains("BiosBootFile = $null", c, StringComparison.Ordinal));
        Assert.All(candidates, c => Assert.Contains("-bootdata:1#pEF,e,b", c, StringComparison.Ordinal));
    }

    [Fact]
    public void IsoOutputPathOfTheRequest_TriggersCreation()
    {
        var request = TestContexts.IsoRequest();
        request.IsoOutputPath = @"E:\Sortie\Windows.iso";

        var (_, steps) = Plan(new Preset { Name = "Test" }, request);

        Assert.Equal(@"'E:\Sortie\Windows.iso'", MediaTestData.Variable(CreateScript(steps), "NtlIsoPath"));
        Assert.Equal(@"E:\Sortie", steps.SelectMany(s => s.Actions).OfType<CreateDirectoryAction>().Last().Path);
    }

    [Theory]
    [InlineData(false, IssueSeverity.Warning)]
    [InlineData(true, IssueSeverity.Error)]
    public void ImageFileSource_CannotProduceAnIso(bool requested, IssueSeverity expected)
    {
        var request = TestContexts.WimRequest();
        if (requested)
        {
            request.IsoOutputPath = @"E:\x.iso";
        }

        var (context, steps) = Plan(IsoPreset(), request);

        Assert.Empty(steps);
        var issue = Assert.Single(context.Issues);
        Assert.Equal(MediaIssues.IsoWithoutMedia, issue.Code);
        Assert.Equal(expected, issue.Severity);
    }

    [Fact]
    public void ExistingMount_SkipsTheIso()
    {
        var request = TestContexts.IsoRequest(6);
        request.ExistingMountDirectory = @"C:\NTLike\Mount\Install";

        var (context, steps) = Plan(IsoPreset(), request);

        Assert.Empty(steps);
        var issue = Assert.Single(context.Issues);
        Assert.Equal(MediaIssues.IsoWithMountedImage, issue.Code);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
    }

    [Theory]
    [InlineData(@"C:\NTLike\Media\out.iso", MediaIssues.OutputInsideMedia)]
    [InlineData(@"d:\iso\WIN11_25H2_French_x64.iso", MediaIssues.OutputIsSource)]
    [InlineData(@"E:\Sortie\a|b.iso", MediaIssues.InvalidOutputPath)]
    public void OutputPath_IsValidated(string output, string code)
    {
        var request = TestContexts.IsoRequest();
        request.IsoOutputPath = output;

        var (context, steps) = Plan(IsoPreset(), request);

        Assert.Empty(steps);
        var issue = Assert.Single(context.Issues);
        Assert.Equal(code, issue.Code);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
    }

    [Theory]
    [InlineData(@"D:\ISO\win.iso", @"D:\ISO\build\..\WIN.iso", MediaIssues.OutputIsSource)]
    [InlineData(@"D:/ISO/./win.iso", @"d:\ISO\win", MediaIssues.OutputIsSource)]
    [InlineData(@"\\nas\images\win.iso", @"\\NAS\Images\..\win.iso", MediaIssues.OutputIsSource)]
    [InlineData(@"\\?\D:\ISO\win.iso", @"D:\ISO\win.iso", MediaIssues.OutputIsSource)]
    [InlineData(@"\\?\UNC\nas\images\win.iso", @"\\NAS\Images\win.iso", MediaIssues.OutputIsSource)]
    [InlineData(@"\\.\D:\ISO\win.iso", @"D:\ISO\win.iso", MediaIssues.OutputIsSource)]
    [InlineData(@"D:\ISO\win.iso.", @"D:\ISO\win.iso", MediaIssues.OutputIsSource)]
    [InlineData(@"D:\ISO\win.iso", @"..\media\sources\out.iso", MediaIssues.OutputInsideMedia)]
    [InlineData(@"D:\ISO\win.iso", @"C:\..\NTLike\Media\out.iso", MediaIssues.OutputInsideMedia)]
    public void IsoAliases_CannotReplaceTheSourceOrWriteIntoTheMedia(string source, string output, string code)
    {
        var request = TestContexts.IsoRequest();
        request.SourcePath = source;
        request.IsoOutputPath = output;

        var (context, steps) = Plan(IsoPreset(), request);

        Assert.Empty(steps);
        Assert.Equal(code, Assert.Single(context.Issues).Code);
    }

    [Fact]
    public void IsoAliases_AllowADifferentFolderOutsideTheMedia()
    {
        var request = TestContexts.IsoRequest();
        request.IsoOutputPath = @"C:\NTLike\Media\..\Media-archive\win.iso";

        var (context, steps) = Plan(IsoPreset(), request);

        Assert.DoesNotContain(context.Issues, issue => issue.Severity == IssueSeverity.Error);
        var script = CreateScript(steps);
        Assert.Equal(@"'D:\ISO\Win11_25H2_French_x64.iso'", MediaTestData.Variable(script, "NtlSourceIso"));
        Assert.Contains("Test-NtlikePathUnder -Path $NtlIsoPath -Root $NtlMedia", script, StringComparison.Ordinal);
    }

    [Fact]
    public void InPlaceDriveRoot_RefusesAnIsoOnTheSameDrive()
    {
        var request = new BuildRequest
        {
            SourcePath = @"E:\",
            SourceKind = SourceKind.MediaFolder,
            CopySourceToWorkspace = false,
            WorkspaceRoot = TestContexts.Workspace,
            IsoOutputPath = @"E:\out.iso",
        };

        var (context, steps) = Plan(IsoPreset(), request);

        Assert.Empty(steps);
        Assert.Equal(MediaIssues.OutputInsideMedia, Assert.Single(context.Issues).Code);
    }

    [Theory]
    [InlineData(false, CompressionKind.Maximum, true)]
    [InlineData(true, CompressionKind.Maximum, false)]
    [InlineData(false, CompressionKind.Recovery, false)]
    public void LargeInstallWim_WarnsAboutFat32(bool split, CompressionKind compression, bool expected)
    {
        var request = new BuildRequest
        {
            SourcePath = @"D:\Sources\Win11",
            SourceKind = SourceKind.MediaFolder,
            WorkspaceRoot = TestContexts.Workspace,
        };
        var inputs = new SizedPlanInputs()
            .Add(@"D:\Sources\Win11\sources\install.wim", 5L * 1024 * 1024 * 1024)
            .Add(@"D:\Sources\Win11\sources\boot.wim", 700L * 1024 * 1024);

        var (context, _) = Plan(IsoPreset(o =>
        {
            o.SplitImage = split;
            o.Compression = compression;
            o.IsoBootCertificate = IsoBootCertificate.Pca2011;
        }), request, inputs: inputs);

        Assert.Equal(expected, context.Issues.Any(i => i.Code == MediaIssues.Fat32Limit && i.Severity == IssueSeverity.Warning));
    }

    [Fact]
    public void SmallInstallWim_DoesNotWarn()
    {
        var request = new BuildRequest { SourcePath = @"D:\Sources\Win11", SourceKind = SourceKind.MediaFolder, WorkspaceRoot = TestContexts.Workspace };
        var inputs = new SizedPlanInputs().Add(@"D:\Sources\Win11\sources\install.wim", MediaPlanner.Fat32MaxFileSize);

        var (context, _) = Plan(IsoPreset(o => o.IsoBootCertificate = IsoBootCertificate.Pca2011), request, inputs: inputs);

        Assert.Empty(context.Issues);
    }

    [Fact]
    public void SplitImage_IsPassedToTheScript()
    {
        var (_, steps) = Plan(IsoPreset(o => o.SplitImage = true));

        Assert.Equal("$true", MediaTestData.Variable(CreateScript(steps), "NtlSplitImage"));
    }

    [Fact]
    public void NothingForAnImageTarget()
    {
        var context = TestContexts.Create(IsoPreset(), kind: ImageTargetKind.Install, tools: FakeTools.WithAdk);

        Assert.Empty(MediaPlanner.CreateIso(context));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void PlanBuilder_PutsTheIsoAfterTheSourcePreparation()
    {
        var plan = new PlanBuilder(FakeTools.WithAdk).Build(IsoPreset(), TestContexts.IsoRequest());

        var ids = plan.Steps.Select(s => s.Id).ToList();
        var extract = ids.FindIndex(id => id.Contains(":media.extract:", StringComparison.Ordinal));
        var bootFiles = ids.FindIndex(id => id.Contains(":iso.bootfiles:", StringComparison.Ordinal));
        var create = ids.FindIndex(id => id.Contains(":iso.create:", StringComparison.Ordinal));
        Assert.True(extract >= 0 && extract < bootFiles && bootFiles < create, string.Join(", ", ids));
        Assert.DoesNotContain(plan.Issues, i => i.Code.StartsWith("NTL-ISO-", StringComparison.Ordinal) && i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void BuildIsoPlan_CreatesAnIsoFromAPreparedFolder()
    {
        var preset = new Preset { Name = "Poste Bureau" };

        var plan = MediaPlanner.BuildIsoPlan(preset, @"D:\Support\Win11", tools: FakeTools.WithAdk);

        Assert.Equal(
            new[] { "global:workspace:001", "global:media.verify:002", "global:iso.bootfiles.verify:003", "global:iso.bootfiles:004", "global:iso.create:005", "global:iso.secureboot:006" },
            plan.Steps.Select(s => s.Id));
        Assert.Contains(plan.Issues, i => i.Code == MediaIssues.MediaFolderInPlace);
        Assert.False(plan.HasErrors);
        Assert.Equal(@"'C:\NTLike\Output\Poste Bureau.iso'", MediaTestData.Variable(CreateScript(plan.Steps), "NtlIsoPath"));
        Assert.Equal(@"'D:\Support\Win11'", MediaTestData.Variable(CreateScript(plan.Steps), "NtlMedia"));
    }

    [Fact]
    public void BuildIsoPlan_UsesTheGivenOutputPath()
    {
        var plan = MediaPlanner.BuildIsoPlan(new Preset { Name = "x" }, @"D:\Support\Win11", @"{workspace}\ISO\x.iso", @"E:\Travail");

        Assert.Equal(@"'E:\Travail\ISO\x.iso'", MediaTestData.Variable(CreateScript(plan.Steps), "NtlIsoPath"));
        Assert.Contains(plan.Issues, i => i.Code == MediaIssues.ImapiFallback);
    }
}
