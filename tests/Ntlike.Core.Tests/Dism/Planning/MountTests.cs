using Ntlike.Core.Dism;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.Dism.Planning.DismPlanKit;

namespace Ntlike.Core.Tests.Dism.Planning;

public class MountTests
{
    /// <summary>Étape de montage (la dernière : elle suit l'étape de vérification).</summary>
    private static PlanStep MountOf(PlanContext context) => ImagePlanner.Mount(context).Last();

    [Theory]
    [InlineData(ImageTargetKind.Install, "Assert-NtlikeImageFile -Path $NtlImageFile\r\nAssert-NtlikeMountDirectory -Path $NtlMountDir")]
    [InlineData(ImageTargetKind.BootSetup, "Assert-NtlikeImageFile -Path $NtlImageFile\r\nAssert-NtlikeMountDirectory -Path $NtlMountDir")]
    [InlineData(ImageTargetKind.WinRE, "Assert-NtlikeMountDirectory -Path $NtlMountDir")]
    public void Checks_RunBeforeTheScopeSoThatAnotherMountedImageIsNeverDiscarded(ImageTargetKind kind, string checks)
    {
        // Dossier de montage occupé (image montée par l'utilisateur, exécution interrompue ou en cours) : l'échec de la
        // vérification ne doit pas déclencher le retour arrière « /Unmount-Image /Discard » sur ce dossier.
        var context = TestContexts.Create(kind: kind);

        var steps = ImagePlanner.Mount(context).Concat(ImagePlanner.Unmount(context)).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Equal(["mount.verify", "mount", "commit", "unmount"], steps.Select(s => s.Id.Split(':')[1]));
        var verify = steps[0];
        Assert.Equal("Vérifications avant le montage de " + context.RequireTarget().Label, verify.Title);
        Assert.Null(verify.OpensScope);
        Assert.Equal(FailurePolicy.Abort, verify.OnFailure);
        Assert.Equal(context.RequireTarget().MountDirectory, Assert.IsType<CreateDirectoryAction>(verify.Actions[0]).Path);
        var script = Assert.IsType<PowerShellAction>(verify.Actions[1]);
        Assert.Equal($"'{context.RequireTarget().MountDirectory}'", script.Variable("NtlMountDir"));
        Assert.EndsWith(checks + "\r\n", script.Script, StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(script.Script);
        Assert.NotNull(steps[1].OpensScope);
        Assert.DoesNotContain(steps[1].Actions, a => a is PowerShellAction { Script: var s } && s.Contains("Assert-NtlikeMountDirectory -Path $NtlMountDir", StringComparison.Ordinal));
    }

    [Fact]
    public void Install_MountOpensScopeWithRollback()
    {
        var context = TestContexts.Create(kind: ImageTargetKind.Install, index: 6);

        var steps = ImagePlanner.Mount(context).ToList();

        var check = Assert.IsType<PowerShellAction>(steps[0].Actions[1]);
        Assert.Equal(@"'C:\NTLike\Media\sources\install.wim'", check.Variable("NtlImageFile"));
        Assert.Equal(@"'C:\NTLike\Mount\Install'", check.Variable("NtlMountDir"));

        var step = steps[1];
        Assert.StartsWith("install#6:mount:", step.Id, StringComparison.Ordinal);
        Assert.Equal("Montage de install.wim #6 — Windows 11 Pro", step.Title);
        Assert.Equal(PlanPhase.Mount, step.Phase);
        Assert.Equal("install.wim #6 — Windows 11 Pro", step.TargetLabel);
        Assert.True(step.IsLongRunning);
        Assert.Equal(FailurePolicy.Abort, step.OnFailure);

        var mount = Assert.IsType<RunProcessAction>(Assert.Single(step.Actions));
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

        // Une étape peut échouer alors que l'image est déjà démontée.
        Assert.Contains(DismErrors.NothingMounted, ((RunProcessAction)scope.Rollback[0]).SuccessExitCodes);
    }

    [Fact]
    public void Install_IsSavedThenUnmountedWithRetriesAndClosesScope()
    {
        // Jamais « /Unmount-Image /Commit » : arrêtée par un fichier resté ouvert, DISM la refuse aux essais suivants.
        var context = TestContexts.Create(kind: ImageTargetKind.Install, index: 6);

        var steps = ImagePlanner.Unmount(context).ToList();

        Assert.Equal(["install#6:commit", "install#6:unmount"], steps.Select(s => s.Id[..s.Id.LastIndexOf(':')]));
        Assert.Equal(["Enregistrement de install.wim #6 — Windows 11 Pro", "Démontage de install.wim #6 — Windows 11 Pro"], steps.Select(s => s.Title));
        Assert.All(steps, s => Assert.Equal((PlanPhase.Unmount, true, FailurePolicy.Abort), (s.Phase, s.IsLongRunning, s.OnFailure)));
        Assert.Equal([new ScopeCommit("install#6"), null], steps.Select(s => s.Commits));
        Assert.Equal([null, "install#6"], steps.Select(s => s.ClosesScope?.ScopeId));
        var actions = steps.Select(s => Assert.IsType<RunProcessAction>(Assert.Single(s.Actions))).ToList();
        Assert.Equal(
            [
                $@"/Commit-Image /MountDir:""C:\NTLike\Mount\Install"" {Log}",
                $@"/Unmount-Image /MountDir:""C:\NTLike\Mount\Install"" /Discard {Log}",
            ],
            actions.Select(a => a.Arguments));
        Assert.Equal([(2, 15, false), (4, 15, false)], actions.Select(a => (a.Retries, a.RetryDelaySeconds, a.AllowFailure)));
    }

    [Theory]
    [InlineData(ImageTargetKind.BootWinPE, 1, "boot#1", @"C:\NTLike\Media\sources\boot.wim", @"C:\NTLike\Mount\Boot")]
    [InlineData(ImageTargetKind.BootSetup, 2, "boot#2", @"C:\NTLike\Media\sources\boot.wim", @"C:\NTLike\Mount\Boot")]
    [InlineData(ImageTargetKind.Kit, 1, "kit#1", @"C:\NTLike\Output\Kit\boot.wim", @"C:\NTLike\Mount\Kit")]
    public void OtherImages_UseTheGenericMount(ImageTargetKind kind, int index, string scope, string image, string mountDir)
    {
        var context = TestContexts.Create(kind: kind, index: index);

        var steps = ImagePlanner.Mount(context).Concat(ImagePlanner.Unmount(context)).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Equal(
            [
                $@"/Mount-Image /ImageFile:""{image}"" /Index:{index} /MountDir:""{mountDir}"" {Log}",
                $@"/Commit-Image /MountDir:""{mountDir}"" {Log}",
                $@"/Unmount-Image /MountDir:""{mountDir}"" /Discard {Log}",
            ],
            steps.DismArguments());
        Assert.Equal([null, scope, null, null], steps.Select(s => s.OpensScope?.ScopeId));
        Assert.Equal([null, null, scope, null], steps.Select(s => s.Commits?.ScopeId));
        Assert.Equal([null, null, null, scope], steps.Select(s => s.ClosesScope?.ScopeId));
    }

    [Fact]
    public void WinRE_IsCopiedOutMountedRebuiltAndPutBack()
    {
        var context = TestContexts.Create(kind: ImageTargetKind.WinRE);

        var mount = MountOf(context);
        var closing = ImagePlanner.Unmount(context).ToList();
        var unmount = closing[1];

        // La copie de travail est refaite par une reprise : l'enregistrer n'est pas un point de reprise.
        Assert.Equal(["commit", "unmount"], closing.Select(s => s.Id.Split(':')[1]));
        Assert.Null(closing[0].Commits);
        const string original = @"C:\NTLike\Mount\Install\Windows\System32\Recovery\Winre.wim";
        const string work = @"C:\NTLike\Temp\winre_1\winre";
        var copyOut = Assert.IsType<PowerShellAction>(mount.Actions[0]);
        Assert.Equal($"'{original}'", copyOut.Variable("NtlWinRe"));
        Assert.Equal($"'{work}'", copyOut.Variable("NtlWorkDir"));
        Assert.Equal($@"'{work}\winre.wim'", copyOut.Variable("NtlWorkCopy"));
        Assert.Equal("$null", copyOut.Variable("NtlShared"));
        Assert.Contains("Copy-Item -LiteralPath $NtlWinRe -Destination $NtlWorkCopy", copyOut.Body(), StringComparison.Ordinal);
        Assert.Equal(
            $@"/Mount-Image /ImageFile:""{work}\winre.wim"" /Index:1 /MountDir:""C:\NTLike\Mount\WinRE"" {Log}",
            Assert.IsType<RunProcessAction>(mount.Actions[1]).Arguments);
        Assert.Equal("winre#1", mount.OpensScope?.ScopeId);
        Assert.Equal(original, mount.OpensScope!.RequiredFile);
        Assert.Equal(work, Assert.IsType<DeletePathAction>(mount.OpensScope!.Rollback[^1]).Path);

        Assert.Equal(
            [
                $@"/Commit-Image /MountDir:""C:\NTLike\Mount\WinRE"" {Log}",
                $@"/Unmount-Image /MountDir:""C:\NTLike\Mount\WinRE"" /Discard {Log}",
                $@"/Export-Image /SourceImageFile:""{work}\winre.wim"" /SourceIndex:1 /DestinationImageFile:""{work}\winre-export.wim"" /Compress:max /CheckIntegrity {Log}",
            ],
            closing.DismArguments());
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
        var serviced = new[] { MountOf(context) }.Concat(ImagePlanner.Unmount(context)).ToList();
        Assert.Equal([$"'{shared}'", $"'{shared}'"], serviced.Scripts().Select(s => s.Variable("NtlShared")));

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

        PlanAssert.WellFormed(steps, context.Issues);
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
        Assert.Equal((null, null), (commit.ClosesScope, commit.Commits));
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

        var step = MountOf(context);

        Assert.All(step.Actions.OfType<RunProcessAction>().Concat(step.OpensScope!.Rollback.OfType<RunProcessAction>()), a => Assert.Equal(AdkTools.AdkDism, a.FileName));
    }

    [Fact]
    public void Paths_WithSpacesAndApostrophes_AreQuoted()
    {
        var request = TestContexts.IsoRequest(1);
        request.WorkspaceRoot = @"D:\Constructions d'images\NTLike";
        var context = TestContexts.Create(request: request);

        var steps = ImagePlanner.Mount(context).ToList();

        Assert.Equal(
            $@"/Mount-Image /ImageFile:""D:\Constructions d'images\NTLike\Media\sources\install.wim"" /Index:1 /MountDir:""D:\Constructions d'images\NTLike\Mount\Install"" /English /LogPath:""D:\Constructions d'images\NTLike\Logs\dism.log""",
            steps[1].Actions.OfType<RunProcessAction>().Single().Arguments);
        Assert.Equal(@"'D:\Constructions d''images\NTLike\Mount\Install'", Assert.IsType<PowerShellAction>(steps[0].Actions[1]).Variable("NtlMountDir"));
    }
}
