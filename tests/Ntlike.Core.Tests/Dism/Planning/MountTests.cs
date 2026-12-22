using Ntlike.Core.Dism;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.Dism.Planning.DismPlanKit;

namespace Ntlike.Core.Tests.Dism.Planning;

public class MountTests
{
    [Fact]
    public void Install_MountChecksImageAndOpensScopeWithRollback()
    {
        var context = TestContexts.Create(kind: ImageTargetKind.Install, index: 6);

        var step = Assert.Single(ImagePlanner.Mount(context));

        Assert.StartsWith("install#6:mount:", step.Id, StringComparison.Ordinal);
        Assert.Equal("Montage de install.wim #6 — Windows 11 Pro", step.Title);
        Assert.Equal(PlanPhase.Mount, step.Phase);
        Assert.Equal("install.wim #6 — Windows 11 Pro", step.TargetLabel);
        Assert.True(step.IsLongRunning);
        Assert.Equal(FailurePolicy.Abort, step.OnFailure);
        Assert.Equal(@"C:\NTLike\Mount\Install", Assert.IsType<CreateDirectoryAction>(step.Actions[0]).Path);

        var check = Assert.IsType<PowerShellAction>(step.Actions[1]);
        Assert.Equal(@"'C:\NTLike\Media\sources\install.wim'", check.Variable("NtlImageFile"));
        Assert.Equal(@"'C:\NTLike\Mount\Install'", check.Variable("NtlMountDir"));
        Assert.Contains("Assert-NtlikeMountDirectory -Path $NtlMountDir", check.Body(), StringComparison.Ordinal);

        var mount = Assert.IsType<RunProcessAction>(step.Actions[2]);
        Assert.Equal(DismExe, mount.FileName);
        Assert.Equal($@"/Mount-Image /ImageFile:""C:\NTLike\Media\sources\install.wim"" /Index:6 /MountDir:""C:\NTLike\Mount\Install"" {Log}", mount.Arguments);
        Assert.Equal([0, 3010], mount.SuccessExitCodes);
        Assert.Equal(0, mount.Retries);

        var scope = step.OpensScope!;
        Assert.Equal("install#6", scope.ScopeId);
        Assert.Equal(
            [
                $@"/Unmount-Image /MountDir:""C:\NTLike\Mount\Install"" /Discard {Log}",
                $"/Cleanup-Mountpoints {Log}",
            ],
            scope.Rollback.OfType<RunProcessAction>().Select(a => a.Arguments));
        Assert.All(scope.Rollback.OfType<RunProcessAction>(), a => Assert.True(a.AllowFailure));
        Assert.Equal(2, ((RunProcessAction)scope.Rollback[0]).Retries);
    }

    [Fact]
    public void Install_UnmountCommitsWithRetriesAndClosesScope()
    {
        var context = TestContexts.Create(kind: ImageTargetKind.Install, index: 6);

        var step = Assert.Single(ImagePlanner.Unmount(context));

        Assert.StartsWith("install#6:unmount:", step.Id, StringComparison.Ordinal);
        Assert.Equal(PlanPhase.Unmount, step.Phase);
        Assert.True(step.IsLongRunning);
        Assert.Equal("install#6", step.ClosesScope?.ScopeId);
        var unmount = Assert.IsType<RunProcessAction>(Assert.Single(step.Actions));
        Assert.Equal($@"/Unmount-Image /MountDir:""C:\NTLike\Mount\Install"" /Commit {Log}", unmount.Arguments);
        Assert.Equal(2, unmount.Retries);
        Assert.Equal(15, unmount.RetryDelaySeconds);
        Assert.False(unmount.AllowFailure);
    }

    [Theory]
    [InlineData(ImageTargetKind.BootWinPE, 1, "boot#1", @"C:\NTLike\Media\sources\boot.wim", @"C:\NTLike\Mount\Boot")]
    [InlineData(ImageTargetKind.BootSetup, 2, "boot#2", @"C:\NTLike\Media\sources\boot.wim", @"C:\NTLike\Mount\Boot")]
    [InlineData(ImageTargetKind.Kit, 1, "kit#1", @"C:\NTLike\Output\Kit\boot.wim", @"C:\NTLike\Mount\Kit")]
    public void OtherImages_UseTheGenericMount(ImageTargetKind kind, int index, string scope, string image, string mountDir)
    {
        var context = TestContexts.Create(kind: kind, index: index);

        var steps = ImagePlanner.Mount(context).Concat(ImagePlanner.Unmount(context)).ToList();

        PlanAssert.WellFormed(steps);
        Assert.Equal(
            [
                $@"/Mount-Image /ImageFile:""{image}"" /Index:{index} /MountDir:""{mountDir}"" {Log}",
                $@"/Unmount-Image /MountDir:""{mountDir}"" /Commit {Log}",
            ],
            steps.DismArguments());
        Assert.Equal(scope, steps[0].OpensScope?.ScopeId);
        Assert.Equal(scope, steps[1].ClosesScope?.ScopeId);
    }

    [Fact]
    public void WinRE_IsCopiedOutMountedRebuiltAndPutBack()
    {
        var context = TestContexts.Create(kind: ImageTargetKind.WinRE);

        var mount = Assert.Single(ImagePlanner.Mount(context));
        var unmount = Assert.Single(ImagePlanner.Unmount(context));

        const string original = @"C:\NTLike\Mount\Install\Windows\System32\Recovery\Winre.wim";
        const string work = @"C:\NTLike\Temp\winre_1\winre";
        var copyOut = Assert.IsType<PowerShellAction>(mount.Actions[1]);
        Assert.Equal($"'{original}'", copyOut.Variable("NtlWinRe"));
        Assert.Equal($"'{work}'", copyOut.Variable("NtlWorkDir"));
        Assert.Equal($@"'{work}\winre.wim'", copyOut.Variable("NtlWorkCopy"));
        Assert.Equal(@"'C:\NTLike\Mount\WinRE'", copyOut.Variable("NtlMountDir"));
        Assert.Equal("$null", copyOut.Variable("NtlShared"));
        Assert.Contains("Copy-Item -LiteralPath $NtlWinRe -Destination $NtlWorkCopy", copyOut.Body(), StringComparison.Ordinal);
        Assert.Equal(
            $@"/Mount-Image /ImageFile:""{work}\winre.wim"" /Index:1 /MountDir:""C:\NTLike\Mount\WinRE"" {Log}",
            Assert.IsType<RunProcessAction>(mount.Actions[2]).Arguments);
        Assert.Equal("winre#1", mount.OpensScope?.ScopeId);
        Assert.Equal(work, Assert.IsType<DeletePathAction>(mount.OpensScope!.Rollback[^1]).Path);

        Assert.Equal(
            [
                $@"/Unmount-Image /MountDir:""C:\NTLike\Mount\WinRE"" /Commit {Log}",
                $@"/Export-Image /SourceImageFile:""{work}\winre.wim"" /SourceIndex:1 /DestinationImageFile:""{work}\winre-export.wim"" /Compress:max /CheckIntegrity {Log}",
            ],
            new[] { unmount }.DismArguments());
        Assert.Equal($@"{work}\winre-export.wim", Assert.IsType<DeletePathAction>(unmount.Actions[1]).Path);
        var copyBack = Assert.IsType<PowerShellAction>(unmount.Actions[3]);
        Assert.Equal($@"'{work}\winre-export.wim'", copyBack.Variable("NtlExport"));
        Assert.Equal($"'{original}'", copyBack.Variable("NtlWinRe"));
        Assert.Equal("$null", copyBack.Variable("NtlShared"));
        Assert.Contains("Copy-NtlikeKeepingAttributes -Source $NtlExport -Destination $NtlWinRe", copyBack.Body(), StringComparison.Ordinal);
        Assert.Contains("[System.IO.File]::SetAttributes($Destination, $attributes)", copyBack.Script, StringComparison.Ordinal);
        Assert.Equal("winre#1", unmount.ClosesScope?.ScopeId);
    }

    [Fact]
    public void WinRE_IsKeptThenCopiedIntoTheOtherEditionsOfItsGroup()
    {
        var request = TestContexts.IsoRequest(6, 4, 1);
        request.KnownImages = Editions();
        var context = TestContexts.Create(request: request, index: 6);
        var install = context.RequireTarget();
        var group = WinREGroup.For(request, 6);
        Assert.Equal((6, "4,1"), (group.ServicedIndex, string.Join(",", group.ReusedBy)));

        const string shared = @"C:\NTLike\Temp\global\winre-6\winre.wim";
        context.Target = PlanBuilder.WinRETarget(context, install, group);
        Assert.Equal(shared, context.Target.SharedImageFile);
        var serviced = ImagePlanner.Mount(context).Concat(ImagePlanner.Unmount(context)).ToList();
        Assert.All(serviced.Scripts(), s => Assert.Equal($"'{shared}'", s.Variable("NtlShared")));

        var copies = new List<PlanStep>();
        foreach (var index in new[] { 4, 1 })
        {
            context.BeginEdition(new ImageTarget { Kind = ImageTargetKind.Install, ImageFile = context.InstallImagePath, Index = index, MountDirectory = @"C:\NTLike\Mount\Install" });
            copies.Add(Assert.Single(ImagePlanner.ReuseWinRE(context, group)));
        }

        Assert.Equal(["install#4:winre.copy", "install#1:winre.copy"], copies.Select(s => s.Id[..s.Id.LastIndexOf(':')]));
        Assert.All(copies, s => Assert.Equal("Copie de Winre.wim déjà traité avec l'édition 6", s.Title));
        Assert.All(copies, s => Assert.Equal(FailurePolicy.Abort, s.OnFailure));
        Assert.All(copies, s => Assert.Null(s.OpensScope));
        var scripts = copies.Select(s => Assert.IsType<PowerShellAction>(Assert.Single(s.Actions))).ToList();
        Assert.All(scripts, s => Assert.Equal($"'{shared}'", s.Variable("NtlShared")));
        Assert.All(scripts, s => Assert.Equal(@"'C:\NTLike\Mount\Install\Windows\System32\Recovery\Winre.wim'", s.Variable("NtlWinRe")));
        Assert.All(scripts, s => Assert.Equal("6", s.Variable("NtlServicedEdition")));

        // Le fichier partagé est supprimé par la dernière édition qui l'utilise.
        Assert.Equal(["$false", "$true"], scripts.Select(s => s.Variable("NtlLastUse")));
        Assert.Single(context.IssuesOf("NTL-DISM-036"));
    }

    [Fact]
    public void WinRE_ScopeNestsInsideInstallScope()
    {
        var context = TestContexts.Create(kind: ImageTargetKind.Install, index: 6);
        var install = context.Target!;
        var steps = new List<PlanStep>();
        steps.AddRange(ImagePlanner.Mount(context));
        context.Target = new ImageTarget
        {
            Kind = ImageTargetKind.WinRE,
            ImageFile = @"C:\NTLike\Mount\Install\Windows\System32\Recovery\Winre.wim",
            Index = 1,
            MountDirectory = context.Layout.MountDirectoryFor(ImageTargetKind.WinRE),
        };
        steps.AddRange(ImagePlanner.Mount(context));
        steps.AddRange(ImagePlanner.Unmount(context));
        context.Target = install;
        steps.AddRange(ImagePlanner.Unmount(context));

        PlanAssert.WellFormed(steps);
        Assert.Equal(["install#6", "winre#1"], steps.Where(s => s.OpensScope is not null).Select(s => s.OpensScope!.ScopeId));
        Assert.Equal(["winre#1", "install#6"], steps.Where(s => s.ClosesScope is not null).Select(s => s.ClosesScope!.ScopeId));
    }

    [Fact]
    public void AlreadyMounted_IsVerifiedAndCommittedWithoutScope()
    {
        var context = TestContexts.Create(kind: null);
        context.BeginEdition(new ImageTarget
        {
            Kind = ImageTargetKind.Install,
            ImageFile = context.InstallImagePath,
            Index = 6,
            Name = "Windows 11 Pro",
            MountDirectory = @"D:\Mount",
            AlreadyMounted = true,
        });

        var check = Assert.Single(ImagePlanner.Mount(context));
        var commit = Assert.Single(ImagePlanner.Unmount(context));

        Assert.StartsWith("install#6:mount.check:", check.Id, StringComparison.Ordinal);
        Assert.Null(check.OpensScope);
        var script = Assert.IsType<PowerShellAction>(Assert.Single(check.Actions));
        Assert.Equal(@"'D:\Mount'", script.Variable("NtlMountDir"));
        Assert.Equal(@"'D:\Mount\Windows\System32\config\SOFTWARE'", script.Variable("NtlHive"));
        Assert.Contains("Invoke-NtlikeCheckMounted", script.Body(), StringComparison.Ordinal);
        Assert.Empty(check.Actions.OfType<RunProcessAction>());

        Assert.StartsWith("install#6:commit:", commit.Id, StringComparison.Ordinal);
        Assert.Null(commit.ClosesScope);
        Assert.Equal($@"/Commit-Image /MountDir:""D:\Mount"" {Log}", Assert.IsType<RunProcessAction>(Assert.Single(commit.Actions)).Arguments);
        PlanAssert.WellFormed([check, commit]);
    }

    [Fact]
    public void NoTarget_ProducesNoStep()
    {
        var context = TestContexts.Create(kind: null);

        Assert.Empty(ImagePlanner.Mount(context));
        Assert.Empty(ImagePlanner.Unmount(context));
        Assert.Empty(ImagePlanner.ApplySettings(context));
    }

    [Fact]
    public void ConfiguredDism_IsUsedForMountAndRollback()
    {
        var context = TestContexts.Create(kind: ImageTargetKind.Install, tools: new AdkTools());

        var step = Assert.Single(ImagePlanner.Mount(context));

        Assert.All(step.Actions.OfType<RunProcessAction>().Concat(step.OpensScope!.Rollback.OfType<RunProcessAction>()), a => Assert.Equal(AdkTools.AdkDism, a.FileName));
    }

    [Fact]
    public void Paths_WithSpacesAndApostrophes_AreQuoted()
    {
        var request = TestContexts.IsoRequest(1);
        request.WorkspaceRoot = @"D:\Constructions d'images\NTLike";
        var context = TestContexts.Create(request: request);

        var step = Assert.Single(ImagePlanner.Mount(context));

        Assert.Equal(
            $@"/Mount-Image /ImageFile:""D:\Constructions d'images\NTLike\Media\sources\install.wim"" /Index:1 /MountDir:""D:\Constructions d'images\NTLike\Mount\Install"" /English /LogPath:""D:\Constructions d'images\NTLike\Logs\dism.log""",
            step.Actions.OfType<RunProcessAction>().Single().Arguments);
        Assert.Equal(@"'D:\Constructions d''images\NTLike\Mount\Install'", Assert.IsType<PowerShellAction>(step.Actions[1]).Variable("NtlMountDir"));
    }
}
