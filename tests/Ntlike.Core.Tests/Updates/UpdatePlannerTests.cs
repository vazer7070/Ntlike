using Ntlike.Core.Components;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Components;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Updates;
using Ntlike.Core.Validation;
using TestTools = Ntlike.Core.Tests.TestSupport.TestTools;

namespace Ntlike.Core.Tests.Updates;

public class UpdatePlannerTests
{
    private const string Target = "windows11.0-kb5048667-x64_d0ef2f1b9f68a4dc4b5c8b1ce7dd1dfdc7b2d9e8.msu";
    private const string Checkpoint = "windows11.0-kb5043080-x64_953449672073f8fb99badb4cc6d5d7849b9c83e8.msu";
    private const string DotNet = "windows11.0-kb5049624-x64-ndp481_8b0e1b5b6c0c4c1d2a1f6e6f0b9d0a3c2c1e7a4b.msu";
    private const string Ssu = "SSU-26100.2592-x64.cab";
    private const string LanguagePack = "Microsoft-Windows-Client-Language-Pack_x64_fr-fr.cab";
    private const string FeatureOnDemand = "Microsoft-Windows-LanguageFeatures-Basic-fr-fr-Package~31bf3856ad364e35~amd64~~.cab";

    private static string AddPackage(string path, string mount = "Install") => $@"/Image:""C:\NTLike\Mount\{mount}"" /Add-Package /PackagePath:""{path}""";

    private static Preset Updates(params UpdatePackage[] packages)
    {
        var preset = new Preset();
        preset.Updates.Packages = packages.ToList();
        return preset;
    }

    private static InMemoryPlanInputs Files(params string[] paths)
    {
        var inputs = new InMemoryPlanInputs();
        foreach (var path in paths)
        {
            inputs.AddFile(path, 500L << 20);
        }

        return inputs;
    }

    [Theory]
    [InlineData("windows11.0-kb5054156-x64_b.msu", null)]
    [InlineData("windows11.0-kb5054156-x64_b.msu", 170_000L)]
    [InlineData("windows11.0-kb5099999-x64_b.msu", 170_000L)]
    public void Enablement_package_is_added_on_its_own_after_the_cumulative_update(string name, long? size)
    {
        const string folder = @"D:\Updates\LCU\";
        var inputs = size is { } bytes ? Files(folder + Checkpoint, folder + Target).AddFile(folder + name, bytes) : null;
        var preset = inputs is null
            ? Updates(new UpdatePackage { Path = folder + name }, new UpdatePackage { Path = folder + Checkpoint }, new UpdatePackage { Path = folder + Target })
            : Updates(new UpdatePackage { Path = folder });
        var context = Context(preset, inputs);

        var steps = UpdatePlanner.IntegrateUpdates(context).ToList();

        var target = @"C:\NTLike\Temp\Updates\CU-KB5048667-x64\" + Target;
        Assert.Equal([AddPackage(target), AddPackage(folder + name)], steps.DismArguments());
        Assert.Contains("avec 1 point de contrôle", steps[0].Title);
        Assert.StartsWith("Paquet d'activation : KB", steps[^1].Title);
        Assert.DoesNotContain(name, steps[0].Actions.OfType<PowerShellAction>().Single().Script);
        Assert.DoesNotContain(context.Issues, i => i.Severity >= IssueSeverity.Warning);
    }

    [Fact]
    public void Msu_too_small_to_be_a_checkpoint_is_added_on_its_own_with_a_warning()
    {
        const string small = @"D:\Updates\windows11.0-kb5099999-x64_c.msu";
        var context = Context(Updates(new UpdatePackage { Path = @"D:\Updates" }), Files(@"D:\Updates\" + Target).AddFile(small, 20L << 20));

        var steps = UpdatePlanner.IntegrateUpdates(context).ToList();

        Assert.EndsWith(small + "\"", steps.DismArguments().Last());
        Assert.Equal(2, steps.DismArguments().Count());
        Assert.Single(context.Issues, i => i.Code == UpdateIssueCodes.UnknownKind && i.Severity == IssueSeverity.Warning && i.Message.Contains("kb5099999"));
    }

    [Theory]
    [InlineData(22631)]
    [InlineData(26100)]
    public void Small_msu_alone_stays_a_cumulative_update(int build)
    {
        var context = Context(Updates(new UpdatePackage { Path = @"D:\Updates" }), new InMemoryPlanInputs().AddFile(@"D:\Updates\" + Target, 20L << 20), build: build);

        var steps = UpdatePlanner.IntegrateUpdates(context).ToList();

        Assert.Single(steps.DismArguments());
        Assert.StartsWith("Mise à jour cumulative", steps[0].Title);
        Assert.DoesNotContain(context.Issues, i => i.Severity >= IssueSeverity.Warning);
    }

    /// <summary>
    /// Contexte de test : l'édition est connue (architecture x64, <paramref name="build"/>) sauf si <paramref name="build"/>
    /// est null ; boot.wim n'a pas de build propre, comme dans <see cref="PlanBuilder"/>.
    /// </summary>
    private static PlanContext Context(
        Preset preset,
        IPlanInputs? inputs,
        ImageTargetKind kind = ImageTargetKind.Install,
        int? build = 26100,
        BuildRequest? request = null,
        int index = 1)
    {
        request ??= TestContexts.IsoRequest(index);
        if (build is { } known && request.KnownImages.Count == 0)
        {
            request.KnownImages = [TestContexts.Windows11Pro(index, known)];
        }

        var ownBuild = kind is ImageTargetKind.Install or ImageTargetKind.WinRE ? build : null;
        return TestContexts.Create(preset, request, kind, index: index, build: ownBuild, inputs: inputs);
    }

    private static string Name(PlanStep step) => step.Id.Split(':')[1];

    [Fact]
    public void Install_24H2_CheckpointAndTargetAloneInTheirFolder_AddsTheTargetInPlace()
    {
        var context = Context(
            Updates(new UpdatePackage { Path = @"D:\Updates\LCU" }),
            Files(@"D:\Updates\LCU\" + Checkpoint, @"D:\Updates\LCU\" + Target));

        var step = Assert.Single(UpdatePlanner.IntegrateUpdates(context));

        Assert.Equal("updates-cu", Name(step));
        Assert.Equal(PlanPhase.Updates, step.Phase);
        Assert.True(step.IsLongRunning);
        Assert.Contains("avec 1 point de contrôle", step.Title, StringComparison.Ordinal);
        Assert.Equal([AddPackage(@"D:\Updates\LCU\" + Target)], new[] { step }.DismArguments());
        Assert.DoesNotContain(context.Issues, i => i.Severity != IssueSeverity.Info);
    }

    [Fact]
    public void Install_24H2_CumulativeGroupMixedWithOtherPackages_IsStagedInADedicatedFolder()
    {
        var context = Context(
            Updates(new UpdatePackage { Path = @"D:\Updates" }),
            Files(@"D:\Updates\" + Target, @"D:\Updates\" + Checkpoint, @"D:\Updates\" + DotNet, @"D:\Updates\WSUSSCAN.cab"));

        var steps = UpdatePlanner.IntegrateUpdates(context).ToList();

        Assert.Equal(["updates-cu", "updates-dotnet"], steps.Select(Name));
        var staging = Assert.IsType<PowerShellAction>(steps[0].Actions[0]);
        Assert.Contains(@"$destination = 'C:\NTLike\Temp\Updates\CU-KB5048667-x64'", staging.Script, StringComparison.Ordinal);
        var checkpointLine = staging.Script.IndexOf(Checkpoint, StringComparison.Ordinal);
        var targetLine = staging.Script.IndexOf(Target, StringComparison.Ordinal);
        Assert.True(checkpointLine > 0 && checkpointLine < targetLine, "Le point de contrôle doit précéder la cible.");
        Assert.DoesNotContain("WSUSSCAN", staging.Script, StringComparison.OrdinalIgnoreCase);
        ScriptChecks.AssertPowerShell51(staging.Script);
        Assert.Equal(
            [AddPackage(@"C:\NTLike\Temp\Updates\CU-KB5048667-x64\" + Target), AddPackage(@"D:\Updates\" + DotNet)],
            steps.DismArguments());
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.CheckpointStaging && i.Severity == IssueSeverity.Info);
    }

    [Fact]
    public void Install_Pre24H2_SeveralCumulatives_AreAddedInAscendingOrderWithAWarning()
    {
        var older = "windows11.0-kb5046633-x64_aaaa.msu";
        var newer = "windows11.0-kb5048685-x64_bbbb.msu";
        var context = Context(
            Updates(new UpdatePackage { Path = @"D:\Updates\" + newer }, new UpdatePackage { Path = @"D:\Updates\" + older }),
            Files(@"D:\Updates\" + newer, @"D:\Updates\" + older),
            build: 22631);

        var step = Assert.Single(UpdatePlanner.IntegrateUpdates(context));

        Assert.Equal([AddPackage(@"D:\Updates\" + older), AddPackage(@"D:\Updates\" + newer)], new[] { step }.DismArguments());
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.MultipleCumulative && i.Severity == IssueSeverity.Warning);
        Assert.DoesNotContain(step.Actions, a => a is PowerShellAction);
    }

    [Fact]
    public void Install_FullSequence_FollowsTheMicrosoftOrder()
    {
        var preset = Updates(
            new UpdatePackage { Path = @"D:\Updates\" + Ssu },
            new UpdatePackage { Path = @"D:\LOF\" + LanguagePack },
            new UpdatePackage { Path = @"D:\LOF\" + FeatureOnDemand },
            new UpdatePackage { Path = @"D:\Updates\" + Target },
            new UpdatePackage { Path = @"D:\Updates\contoso-hotfix.cab" },
            new UpdatePackage { Path = @"D:\Updates\" + DotNet });
        preset.Features.AddCapabilities = ["Language.Basic~~~fr-FR~0.0.1.0"];
        preset.Features.CapabilitySource = @"D:\LOF";
        preset.Updates.StartComponentCleanup = true;
        var context = Context(
            preset,
            Files(@"D:\Updates\" + Ssu, @"D:\LOF\" + LanguagePack, @"D:\LOF\" + FeatureOnDemand, @"D:\Updates\" + Target, @"D:\Updates\contoso-hotfix.cab", @"D:\Updates\" + DotNet));

        var steps = UpdatePlanner.IntegrateUpdates(context).ToList();
        var features = ComponentPlanner.EnableFeatures(context).ToList();
        var cleanup = UpdatePlanner.Cleanup(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Equal(["updates-ssu", "updates-cu-ssu", "updates-lp", "updates-fod", "capabilities-add", "updates-cu", "updates-other", "updates-dotnet"], steps.Select(Name));
        Assert.All(steps, s => Assert.Equal(PlanPhase.Updates, s.Phase));
        var staged = AddPackage(@"C:\NTLike\Temp\Updates\CU-KB5048667-x64\" + Target);
        Assert.Equal([staged], new[] { steps[1] }.DismArguments());
        Assert.Equal([staged], new[] { steps[5] }.DismArguments());
        Assert.Equal(
            [AddPackage(@"D:\Updates\" + Ssu), AddPackage(@"D:\LOF\" + LanguagePack), AddPackage(@"D:\LOF\" + FeatureOnDemand)],
            steps.Where(s => Name(s) is "updates-ssu" or "updates-lp" or "updates-fod").DismArguments());
        Assert.Contains(@"/Add-Capability /CapabilityName:""Language.Basic~~~fr-FR~0.0.1.0""", steps[4].CommandLines().Single(), StringComparison.Ordinal);
        Assert.Empty(features);
        var cleanupStep = Assert.Single(cleanup);
        Assert.Equal(PlanPhase.Cleanup, cleanupStep.Phase);
        var cleanupAction = Assert.IsType<RunProcessAction>(Assert.Single(cleanupStep.Actions));
        Assert.True(cleanupAction.AllowFailure);
        Assert.Equal(@"/Image:""C:\NTLike\Mount\Install"" /Cleanup-Image /StartComponentCleanup", new[] { cleanupStep }.DismArguments().Single());
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.UnknownKind && i.Path == "updates.packages[4]");
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.CapabilitiesBeforeCumulative);
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Install_NetFx3Enabled_DefersDotNetAfterTheFeatureAndCleansUpBeforeIt()
    {
        var preset = Updates(new UpdatePackage { Path = @"D:\Updates\LCU\" + Target }, new UpdatePackage { Path = @"D:\Updates\NET\" + DotNet });
        preset.Features.EnableFeatures = ["NetFx3"];
        preset.Updates.StartComponentCleanup = true;
        preset.Updates.ResetBase = true;
        var context = Context(preset, Files(@"D:\Updates\LCU\" + Target, @"D:\Updates\NET\" + DotNet));

        var steps = UpdatePlanner.IntegrateUpdates(context).ToList();
        var features = ComponentPlanner.EnableFeatures(context).ToList();

        Assert.Equal(["updates-cu", "updates-cleanup"], steps.Select(Name));
        Assert.Equal(@"/Image:""C:\NTLike\Mount\Install"" /Cleanup-Image /StartComponentCleanup /ResetBase", new[] { steps[1] }.DismArguments().Single());
        Assert.Equal(["feature-enable", "updates-cu-netfx3", "updates-dotnet"], features.Select(Name));
        Assert.Equal(
            [AddPackage(@"D:\Updates\LCU\" + Target), AddPackage(@"D:\Updates\NET\" + DotNet)],
            features.Skip(1).DismArguments());
        Assert.All(features.Skip(1), s => Assert.Equal(PlanPhase.Updates, s.Phase));
        Assert.Empty(UpdatePlanner.Cleanup(context));
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.DotNetDeferred);
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.CumulativeReapplied && i.Message.Contains("KB5048667", StringComparison.Ordinal));
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.EarlyCleanup);
        Assert.Single(context.Issues, i => i.Code == UpdateIssueCodes.ResetBase && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void Install_CleanupWithoutUpdates_StillRunsLate()
    {
        var preset = new Preset();
        preset.Updates.StartComponentCleanup = true;
        var context = Context(preset, inputs: null);

        Assert.Empty(UpdatePlanner.IntegrateUpdates(context));
        Assert.Equal("updates-cleanup", Name(Assert.Single(UpdatePlanner.Cleanup(context))));
    }

    [Fact]
    public void WinRE_GetsOnlyTheServicingStackOfTheTargetCumulative_ThenSafeOS()
    {
        var preset = Updates(
            new UpdatePackage { Path = @"D:\Updates\LCU", Targets = ImageTargets.Install | ImageTargets.WinRE },
            new UpdatePackage { Path = @"D:\Updates\SafeOS\windows11.0-kb5050575-x64_aaaa.cab", Targets = ImageTargets.WinRE },
            new UpdatePackage { Path = @"D:\Updates\NET\" + DotNet, Targets = ImageTargets.All });
        preset.Updates.StartComponentCleanup = true;
        var inputs = Files(@"D:\Updates\LCU\" + Checkpoint, @"D:\Updates\LCU\" + Target, @"D:\Updates\SafeOS\windows11.0-kb5050575-x64_aaaa.cab", @"D:\Updates\NET\" + DotNet);
        var context = Context(preset, inputs, ImageTargetKind.WinRE);

        var steps = UpdatePlanner.IntegrateUpdates(context).ToList();

        Assert.Equal(["updates-cu-ssu", "updates-safeos", "updates-cleanup", "updates-verify"], steps.Select(Name));

        // Un point de contrôle est à côté du paquet : DISM l'y trouverait, alors qu'il ne s'applique pas à WinRE.
        const string isolated = @"C:\NTLike\Temp\Updates\CU-KB5048667-x64-WinRE";
        Assert.Equal(2, steps[0].Actions.Count);
        var staging = Assert.IsType<PowerShellAction>(steps[0].Actions[0]);
        Assert.Contains($"$destination = '{isolated}'", staging.Script, StringComparison.Ordinal);
        Assert.Contains(Target, staging.Script, StringComparison.Ordinal);
        Assert.DoesNotContain(Checkpoint, staging.Script, StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(staging.Script);
        var cumulative = Assert.IsType<RunProcessAction>(steps[0].Actions[1]);
        Assert.Equal(AddPackage(isolated + @"\" + Target, "WinRE"), new[] { steps[0] }.DismArguments().Single());
        Assert.DoesNotContain("points de contrôle présents", cumulative.Description, StringComparison.Ordinal);
        Assert.Contains(UpdatePlanner.CombinedPackageModuleNotFound, cumulative.SuccessExitCodes);
        Assert.Contains(UpdatePlanner.CombinedPackageModuleNotFoundWin32, cumulative.SuccessExitCodes);
        Assert.Equal(-2147024770, UpdatePlanner.CombinedPackageModuleNotFound);
        Assert.Equal(FailurePolicy.Continue, steps[0].OnFailure);
        Assert.Equal([AddPackage(@"D:\Updates\SafeOS\windows11.0-kb5050575-x64_aaaa.cab", "WinRE")], new[] { steps[1] }.DismArguments());
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.WinRECumulative && i.Detail!.Contains(Checkpoint, StringComparison.Ordinal));
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.NotApplicable && i.Severity == IssueSeverity.Info && i.Message.StartsWith("WinRE", StringComparison.Ordinal));
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.WinRECumulative && i.Detail!.Contains(isolated, StringComparison.Ordinal));
        Assert.Empty(UpdatePlanner.Cleanup(context));
    }

    private static PlanStep WinRECumulativeStep(Preset preset, IPlanInputs? inputs, int? build = 26100) =>
        Assert.Single(Integrate(Context(preset, inputs, ImageTargetKind.WinRE, build)));

    /// <summary>Étapes d'intégration, sans la relecture qui les suit dans WinRE et boot.wim.</summary>
    private static IEnumerable<PlanStep> Integrate(PlanContext context) => UpdatePlanner.IntegrateUpdates(context).Where(s => Name(s) != "updates-verify");

    [Fact]
    public void WinRE_AddsTheCumulativeInPlaceWhenItIsAloneInItsFolder()
    {
        var preset = Updates(new UpdatePackage { Path = @"D:\Updates\LCU", Targets = ImageTargets.WinRE });

        var step = WinRECumulativeStep(preset, Files(@"D:\Updates\LCU\" + Target));

        Assert.Single(step.Actions);
        Assert.Equal([AddPackage(@"D:\Updates\LCU\" + Target, "WinRE")], new[] { step }.DismArguments());
    }

    [Fact]
    public void WinRE_BeforeCheckpoints_AddsTheCumulativeInPlace()
    {
        const string cumulative = @"D:\Updates\windows11.0-kb5046633-x64.msu";
        var preset = Updates(new UpdatePackage { Path = cumulative, Targets = ImageTargets.WinRE });

        var step = WinRECumulativeStep(preset, Files(cumulative, @"D:\Updates\windows11.0-kb5043080-x64.msu"), build: 22631);

        Assert.Single(step.Actions);
        Assert.Equal([AddPackage(cumulative, "WinRE")], new[] { step }.DismArguments());
    }

    [Fact]
    public void WinRE_SharesTheFolderPreparedForInstallWhenOnlyTheTargetIsKnown()
    {
        var preset = Updates(new UpdatePackage { Path = @"D:\Updates\" + Target, Targets = ImageTargets.Install | ImageTargets.WinRE });

        // Entrées illisibles : un point de contrôle pourrait être à côté du paquet.
        var step = WinRECumulativeStep(preset, inputs: null);
        var install = Assert.Single(UpdatePlanner.IntegrateUpdates(Context(preset, inputs: null)));

        const string shared = @"C:\NTLike\Temp\Updates\CU-KB5048667-x64\" + Target;
        Assert.Equal(AddPackage(shared, "WinRE"), new[] { step }.DismArguments().Single());
        Assert.Equal(AddPackage(shared), new[] { install }.DismArguments().Single());
        Assert.Equal(((PowerShellAction)install.Actions[0]).Script, ((PowerShellAction)step.Actions[0]).Script);
    }

    [Fact]
    public void WinRE_ManualOrder_IsolatesTheCumulativeToo()
    {
        var preset = Updates(
            new UpdatePackage { Path = @"D:\Updates\LCU\" + Checkpoint, Targets = ImageTargets.Install | ImageTargets.WinRE, Order = 1 },
            new UpdatePackage { Path = @"D:\Updates\LCU\" + Target, Targets = ImageTargets.Install | ImageTargets.WinRE, Order = 2 });

        var step = WinRECumulativeStep(preset, Files(@"D:\Updates\LCU\" + Checkpoint, @"D:\Updates\LCU\" + Target));

        Assert.Equal("updates-manual", Name(step));
        Assert.Equal(FailurePolicy.Continue, step.OnFailure);
        Assert.Equal(AddPackage(@"C:\NTLike\Temp\Updates\CU-KB5048667-x64-WinRE\" + Target, "WinRE"), new[] { step }.DismArguments().Single());
        Assert.Contains(UpdatePlanner.CombinedPackageModuleNotFound, Assert.IsType<RunProcessAction>(step.Actions[1]).SuccessExitCodes);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void RepeatedPath_IsScheduledOncePerRequestedImage(bool reverse, bool folder)
    {
        const string directory = @"D:\Updates\LCU";
        const string path = directory + @"\" + Target;
        var install = new UpdatePackage { Path = folder ? directory : path, Targets = ImageTargets.Install };
        var boot = new UpdatePackage { Path = path, Targets = ImageTargets.BootWinPE };
        var preset = reverse ? Updates(boot, install) : Updates(install, boot);
        var inputs = Files(path);

        Assert.DoesNotContain(PresetValidator.Validate(preset), i => i.Code == "NTL-UPD-105");
        preset.Updates.Packages.Add(new UpdatePackage { Path = path, Targets = ImageTargets.BootWinPE });
        Assert.Contains(PresetValidator.Validate(preset), i => i.Code == "NTL-UPD-105");
        foreach (var kind in new[] { ImageTargetKind.Install, ImageTargetKind.BootWinPE })
        {
            Assert.Single(UpdatePlanner.IntegrateUpdates(Context(preset, inputs, kind)), step => Name(step) == "updates-cu");
        }

        Assert.Empty(UpdatePlanner.IntegrateUpdates(Context(preset, inputs, ImageTargetKind.BootSetup)));
    }

    [Fact]
    public void BootSetup_CopiesTheUpdatedSetupFilesToTheMedia()
    {
        var preset = Updates(new UpdatePackage { Path = @"D:\Updates\" + Target, Targets = ImageTargets.Boot });
        preset.Updates.StartComponentCleanup = true;

        var setup = UpdatePlanner.IntegrateUpdates(Context(preset, Files(@"D:\Updates\" + Target), ImageTargetKind.BootSetup)).ToList();
        var winPE = UpdatePlanner.IntegrateUpdates(Context(preset, Files(@"D:\Updates\" + Target), ImageTargetKind.BootWinPE)).ToList();

        Assert.Equal(["updates-cu-ssu", "updates-cu", "updates-cleanup", "setup-files", "updates-verify"], setup.Select(Name));
        Assert.DoesNotContain("setup-files", winPE.Select(Name));
        var copy = setup[^2];
        Assert.Equal(PlanPhase.Media, copy.Phase);
        Assert.Equal(FailurePolicy.Abort, copy.OnFailure);
        var script = Assert.IsType<PowerShellAction>(Assert.Single(copy.Actions));
        Assert.Contains(@"$image = 'C:\NTLike\Mount\Boot\sources'", script.Script, StringComparison.Ordinal);
        Assert.Contains(@"$media = 'C:\NTLike\Media\sources'", script.Script, StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(script.Script);

        // Sans mise à jour cumulative ni mise à jour dynamique, les fichiers du support correspondent déjà à ceux de boot.wim.
        var components = Updates(new UpdatePackage { Path = @"D:\OC\WinPE-WMI.cab", Targets = ImageTargets.Boot });
        Assert.DoesNotContain("setup-files", UpdatePlanner.IntegrateUpdates(Context(components, Files(@"D:\OC\WinPE-WMI.cab"), ImageTargetKind.BootSetup)).Select(Name));
    }

    [Fact]
    public void BootSetup_TakesTheSetupFilesBackAfterASetupDynamicUpdate()
    {
        const string cab = @"D:\Updates\SetupDU\windows11.0-kb5050576-x64_bbbb.cab";
        const string other = @"D:\Updates\SetupDU\windows11.0-kb5050576-arm64_cccc.cab";
        var preset = Updates(new UpdatePackage { Path = cab });

        // Même sans aucun paquet pour boot.wim : la mise à jour dynamique a pu remplacer setup.exe et setuphost.exe du support.
        var setup = Assert.Single(UpdatePlanner.IntegrateUpdates(Context(preset, Files(cab), ImageTargetKind.BootSetup)));

        Assert.Equal("setup-files", Name(setup));
        Assert.Empty(UpdatePlanner.IntegrateUpdates(Context(preset, Files(cab), ImageTargetKind.BootWinPE)));
        Assert.Empty(UpdatePlanner.IntegrateUpdates(Context(Updates(new UpdatePackage { Path = other }), Files(other), ImageTargetKind.BootSetup)));
    }

    [Fact]
    public void PlanBuilder_TakesTheSetupFilesFromBootWimAfterTheSetupDynamicUpdate()
    {
        const string cab = @"D:\Updates\SetupDU\windows11.0-kb5050576-x64_bbbb.cab";
        var preset = Updates(new UpdatePackage { Path = cab });
        preset.BootImage.Enabled = true;
        var request = TestContexts.IsoRequest(6);
        request.KnownImages = [TestContexts.Windows11Pro(6, 26100)];

        var plan = new PlanBuilder().Build(preset, request);

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        var ids = plan.Steps.Select(s => s.Id[..s.Id.LastIndexOf(':')]).ToList();
        Assert.InRange(ids.IndexOf("install#6:setup-du"), 0, ids.IndexOf("boot#2:mount") - 1);
        Assert.InRange(ids.IndexOf("boot#2:setup-files"), ids.IndexOf("boot#2:mount") + 1, ids.IndexOf("boot#2:unmount") - 1);
        Assert.DoesNotContain(plan.Issues, i => i.Code == UpdateIssueCodes.SetupUpdateWithoutBootImage);
    }

    [Fact]
    public void SetupFilesScript_ReplacesReadOnlyFilesAndKeepsTheOthers()
    {
        if (!Dism.Planning.PowerShellHarness.Available)
        {
            return;
        }

        var preset = Updates(new UpdatePackage { Path = @"D:\Updates\" + Target, Targets = ImageTargets.Boot });
        var step = Integrate(Context(preset, Files(@"D:\Updates\" + Target), ImageTargetKind.BootSetup)).Last();
        using var ps = new Dism.Planning.PowerShellHarness();
        ps.CreateFile("nouveau", "boot", "sources", "setup.exe");
        var setup = ps.CreateFile("ancien", "media", "sources", "setup.exe");
        var host = ps.CreateFile("d'origine", "media", "sources", "setuphost.exe");
        File.SetAttributes(setup, FileAttributes.ReadOnly);
        var script = Assert.IsType<PowerShellAction>(Assert.Single(step.Actions)).Script
            .Replace(@"'C:\NTLike\Mount\Boot\sources'", $"'{ps.PathOf("boot", "sources")}'", StringComparison.Ordinal)
            .Replace(@"'C:\NTLike\Media\sources'", $"'{ps.PathOf("media", "sources")}'", StringComparison.Ordinal);

        var run = ps.RunScript(script);

        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Equal("nouveau", File.ReadAllText(setup));
        Assert.Equal("d'origine", File.ReadAllText(host));
        Assert.Contains("setuphost.exe : absent de boot.wim, fichier du support conservé.", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void BootImage_AddsTheCumulativeTwiceAroundOrderedWinPEComponents()
    {
        var preset = Updates(
            new UpdatePackage { Path = @"D:\Updates\LCU", Targets = ImageTargets.Boot },
            new UpdatePackage { Path = @"D:\WinPE_OCs", Targets = ImageTargets.Boot });
        preset.Updates.StartComponentCleanup = true;
        var inputs = Files(
            @"D:\Updates\LCU\" + Checkpoint,
            @"D:\Updates\LCU\" + Target,
            @"D:\WinPE_OCs\WinPE-PowerShell.cab",
            @"D:\WinPE_OCs\WinPE-Scripting.cab",
            @"D:\WinPE_OCs\WinPE-WMI.cab",
            @"D:\WinPE_OCs\WinPE-NetFx.cab",
            @"D:\WinPE_OCs\fr-fr\lp.cab",
            @"D:\WinPE_OCs\fr-fr\WinPE-WMI_fr-fr.cab");
        var context = Context(preset, inputs, ImageTargetKind.BootWinPE);

        var steps = UpdatePlanner.IntegrateUpdates(context).ToList();

        Assert.Equal(["updates-cu-ssu", "updates-winpe", "updates-cu", "updates-cleanup", "updates-verify"], steps.Select(Name));
        var firstPass = Assert.IsType<RunProcessAction>(Assert.Single(steps[0].Actions));
        Assert.Contains(UpdatePlanner.CombinedPackageModuleNotFound, firstPass.SuccessExitCodes);
        Assert.Equal(FailurePolicy.Continue, steps[0].OnFailure);
        var secondPass = Assert.IsType<RunProcessAction>(Assert.Single(steps[2].Actions));
        Assert.DoesNotContain(UpdatePlanner.CombinedPackageModuleNotFound, secondPass.SuccessExitCodes);
        Assert.Equal(FailurePolicy.Abort, steps[2].OnFailure);
        Assert.Equal(AddPackage(@"D:\Updates\LCU\" + Target, "Boot"), new[] { steps[2] }.DismArguments().Single());
        Assert.Equal(
            [
                AddPackage(@"D:\WinPE_OCs\WinPE-WMI.cab", "Boot"),
                AddPackage(@"D:\WinPE_OCs\WinPE-NetFx.cab", "Boot"),
                AddPackage(@"D:\WinPE_OCs\WinPE-Scripting.cab", "Boot"),
                AddPackage(@"D:\WinPE_OCs\WinPE-PowerShell.cab", "Boot"),
                AddPackage(@"D:\WinPE_OCs\fr-fr\lp.cab", "Boot"),
                AddPackage(@"D:\WinPE_OCs\fr-fr\WinPE-WMI_fr-fr.cab", "Boot"),
            ],
            new[] { steps[1] }.DismArguments());
    }

    [Fact]
    public void BootImage_IgnoresInstallOnlyPackages()
    {
        var preset = Updates(new UpdatePackage { Path = @"D:\Updates\" + DotNet, Targets = ImageTargets.All });
        var context = Context(preset, Files(@"D:\Updates\" + DotNet), ImageTargetKind.BootSetup);

        Assert.Empty(UpdatePlanner.IntegrateUpdates(context));
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.NotApplicable && i.Severity == IssueSeverity.Info);
    }

    [Fact]
    public void SetupDynamicUpdate_IsExpandedIntoTheMediaOnce()
    {
        const string cab = @"D:\Updates\SetupDU\windows11.0-kb5050576-x64_bbbb.cab";
        var preset = Updates(new UpdatePackage { Path = cab });
        var request = TestContexts.IsoRequest(6, 1);
        request.KnownImages = [TestContexts.Windows11Pro(6, 26100), TestContexts.Windows11Pro(1, 26100)];
        var first = Context(preset, Files(cab), request: request, index: 6);
        var second = Context(preset, Files(cab), request: request, index: 1);

        var step = Assert.Single(UpdatePlanner.IntegrateUpdates(first));

        Assert.Equal("setup-du", Name(step));
        Assert.Equal(PlanPhase.Media, step.Phase);
        var expand = Assert.IsType<RunProcessAction>(Assert.Single(step.Actions));
        Assert.Equal("expand.exe", expand.FileName);
        Assert.Equal($@"""{cab}"" -F:* ""C:\NTLike\Media\sources""", expand.Arguments);
        Assert.Empty(UpdatePlanner.IntegrateUpdates(second));
    }

    [Fact]
    public void SetupDynamicUpdate_UsesTheLocatedExpandTool()
    {
        const string cab = @"D:\Updates\SetupDU\windows11.0-kb5050576-x64_bbbb.cab";
        var request = TestContexts.IsoRequest(1);
        request.KnownImages = [TestContexts.Windows11Pro(1, 26100)];
        var context = TestContexts.Create(
            Updates(new UpdatePackage { Path = cab }), request, build: 26100, tools: TestTools.System32(), inputs: Files(cab));

        var step = Assert.Single(UpdatePlanner.IntegrateUpdates(context));

        Assert.Equal(@"C:\Windows\System32\expand.exe", Assert.IsType<RunProcessAction>(Assert.Single(step.Actions)).FileName);
    }

    [Theory]
    [InlineData(false, true, "bootImage.enabled")]
    [InlineData(true, false, "bootImage.processSetup")]
    [InlineData(true, true, null)]
    public void SetupDynamicUpdate_WithoutBootWim_WarnsAboutDifferentSetupFiles(bool enabled, bool processSetup, string? path)
    {
        const string cab = @"D:\Updates\SetupDU\windows11.0-kb5050576-x64_bbbb.cab";
        var preset = Updates(new UpdatePackage { Path = cab });
        preset.BootImage.Enabled = enabled;
        preset.BootImage.ProcessSetup = processSetup;
        var context = Context(preset, Files(cab));

        Assert.Equal("setup-du", Name(Assert.Single(UpdatePlanner.IntegrateUpdates(context))));

        var warnings = context.Issues.Where(i => i.Code == UpdateIssueCodes.SetupUpdateWithoutBootImage).ToList();
        Assert.Equal(path is null ? [] : [path], warnings.Select(w => w.Path));
        Assert.All(warnings, w => Assert.Equal(IssueSeverity.Warning, w.Severity));
    }

    [Fact]
    public void SetupDynamicUpdate_OfAnotherArchitecture_IsNotExpandedIntoTheMedia()
    {
        const string cab = @"D:\Updates\SetupDU\windows11.0-kb5050576-arm64_bbbb.cab";
        var context = Context(Updates(new UpdatePackage { Path = cab }), Files(cab));

        Assert.Empty(UpdatePlanner.IntegrateUpdates(context));
        var warning = Assert.Single(context.Issues, i => i.Severity == IssueSeverity.Warning);
        Assert.Equal(UpdateIssueCodes.ArchitectureMismatch, warning.Code);
        Assert.Contains("ignoré pour le support (x64)", warning.Message, StringComparison.Ordinal);

        // Plusieurs architectures dans install.wim : celle du programme d'installation n'est pas connue.
        var request = TestContexts.IsoRequest(1);
        request.KnownImages =
        [
            TestContexts.Windows11Pro(1, 26100),
            new WimImageInfo { Index = 2, Name = "Windows 11 Professionnel ARM64", Architecture = ImageArchitecture.Arm64, Build = 26100 },
        ];
        Assert.Equal("setup-du", Name(Assert.Single(UpdatePlanner.IntegrateUpdates(Context(Updates(new UpdatePackage { Path = cab }), Files(cab), request: request)))));
    }

    [Fact]
    public void SetupDynamicUpdate_WithoutMedia_IsSkippedWithAWarning()
    {
        const string cab = @"D:\Updates\setupdu.cab";
        var context = Context(Updates(new UpdatePackage { Path = cab }), Files(cab), request: TestContexts.WimRequest());

        Assert.Empty(UpdatePlanner.IntegrateUpdates(context));
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.SetupUpdateWithoutMedia && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void ManualOrder_AddsEachFileIndividuallyInTheGivenOrder()
    {
        var preset = Updates(new UpdatePackage { Path = @"D:\Updates\LCU" }, new UpdatePackage { Path = @"D:\Updates\NET\" + DotNet, Order = 1 });
        var context = Context(preset, Files(@"D:\Updates\LCU\" + Target, @"D:\Updates\LCU\" + Checkpoint, @"D:\Updates\NET\" + DotNet));

        var steps = UpdatePlanner.IntegrateUpdates(context).ToList();

        Assert.All(steps, s => Assert.Equal("updates-manual", Name(s)));
        Assert.Equal(
            [AddPackage(@"D:\Updates\NET\" + DotNet), AddPackage(@"D:\Updates\LCU\" + Checkpoint), AddPackage(@"D:\Updates\LCU\" + Target)],
            steps.DismArguments());
        Assert.DoesNotContain(steps.Actions(), a => a is PowerShellAction script && script.Script.Contains("$destination", StringComparison.Ordinal));
    }

    [Fact]
    public void ManualOrder_WithNetFx3_ReappliesTheLatestCumulativeAfterTheFeature()
    {
        var preset = Updates(
            new UpdatePackage { Path = @"D:\Updates\LCU\" + Checkpoint, Order = 1 },
            new UpdatePackage { Path = @"D:\Updates\LCU\" + Target, Order = 2 },
            new UpdatePackage { Path = @"D:\Updates\NET\" + DotNet, Order = 3 });
        preset.Features.EnableFeatures = ["NetFx3"];
        var context = Context(preset, Files(@"D:\Updates\LCU\" + Checkpoint, @"D:\Updates\LCU\" + Target, @"D:\Updates\NET\" + DotNet));

        var integrated = UpdatePlanner.IntegrateUpdates(context).ToList();
        var features = ComponentPlanner.EnableFeatures(context).ToList();

        Assert.Equal([AddPackage(@"D:\Updates\LCU\" + Checkpoint), AddPackage(@"D:\Updates\LCU\" + Target)], integrated.DismArguments());
        Assert.Equal(["feature-enable", "updates-cu-netfx3", "updates-dotnet"], features.Select(Name));
        Assert.Equal([AddPackage(@"D:\Updates\LCU\" + Target), AddPackage(@"D:\Updates\NET\" + DotNet)], features.Skip(1).DismArguments());
    }

    [Fact]
    public void CheckpointProcedure_StagesWhenTheFolderHoldsOtherPackagesInSubfolders()
    {
        var context = Context(
            Updates(new UpdatePackage { Path = @"D:\Updates\LCU\" + Checkpoint }, new UpdatePackage { Path = @"D:\Updates\LCU\" + Target }),
            Files(@"D:\Updates\LCU\" + Checkpoint, @"D:\Updates\LCU\" + Target, @"D:\Updates\LCU\Extras\contoso-hotfix.cab"));

        var step = Assert.Single(UpdatePlanner.IntegrateUpdates(context));

        Assert.IsType<PowerShellAction>(step.Actions[0]);
        Assert.Equal([AddPackage(@"C:\NTLike\Temp\Updates\CU-KB5048667-x64\" + Target)], new[] { step }.DismArguments());
    }

    [Fact]
    public void ManualOrder_WithoutAutoOrder_KeepsThePresetOrder()
    {
        var preset = Updates(new UpdatePackage { Path = @"D:\Updates\" + DotNet }, new UpdatePackage { Path = @"D:\Updates\" + Ssu });
        preset.Updates.AutoOrder = false;
        var context = Context(preset, Files(@"D:\Updates\" + DotNet, @"D:\Updates\" + Ssu));

        Assert.Equal(
            [AddPackage(@"D:\Updates\" + DotNet), AddPackage(@"D:\Updates\" + Ssu)],
            UpdatePlanner.IntegrateUpdates(context).DismArguments());
    }

    [Fact]
    public void WithoutInputs_FoldersArePassedAsIs_AndFilesAreClassifiedByName()
    {
        var preset = Updates(new UpdatePackage { Path = @"D:\Updates" }, new UpdatePackage { Path = @"D:\Single\" + Target });
        var context = Context(preset, inputs: null, build: null);

        var steps = UpdatePlanner.IntegrateUpdates(context).ToList();

        Assert.Equal(["updates-cu", "updates-folder"], steps.Select(Name));
        Assert.Equal([AddPackage(@"D:\Single\" + Target), AddPackage(@"D:\Updates")], steps.DismArguments());
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.FolderAddedAsIs && i.Path == "updates.packages[0].path");
    }

    [Fact]
    public void WithoutInputs_A24H2CumulativeIsStaged()
    {
        var context = Context(Updates(new UpdatePackage { Path = @"D:\Updates\" + Target }), inputs: null, build: 26100);

        var step = Assert.Single(UpdatePlanner.IntegrateUpdates(context));

        Assert.IsType<PowerShellAction>(step.Actions[0]);
        Assert.Equal(AddPackage(@"C:\NTLike\Temp\Updates\CU-KB5048667-x64\" + Target), new[] { step }.DismArguments().Single());
    }

    [Fact]
    public void ResolutionErrors_AreReportedWithTheirPresetPath()
    {
        var preset = Updates(
            new UpdatePackage { Path = " " },
            new UpdatePackage { Path = @"D:\Missing\" + Target },
            new UpdatePackage { Path = @"D:\Tools\setup.exe" },
            new UpdatePackage { Path = @"D:\Empty" },
            new UpdatePackage { Path = @"{media}\Updates\" + Target },
            new UpdatePackage { Path = @"D:\Tools\" + Target, Kind = UpdateKind.SetupDynamicUpdate },
            new UpdatePackage { Path = @"D:\Disabled\" + Target, Enabled = false });
        var context = Context(preset, Files(@"D:\Tools\setup.exe", @"D:\Empty\readme.txt", @"D:\Tools\" + Target), request: TestContexts.WimRequest());

        Assert.Empty(UpdatePlanner.IntegrateUpdates(context));
        Assert.Contains(context.Issues, i => i is { Code: UpdateIssueCodes.PathEmpty, Severity: IssueSeverity.Error, Path: "updates.packages[0].path" });
        Assert.Contains(context.Issues, i => i is { Code: UpdateIssueCodes.NotFound, Severity: IssueSeverity.Error, Path: "updates.packages[1].path" });
        Assert.Contains(context.Issues, i => i is { Code: UpdateIssueCodes.UnsupportedExtension, Severity: IssueSeverity.Error, Path: "updates.packages[2].path" });
        Assert.Contains(context.Issues, i => i is { Code: UpdateIssueCodes.EmptyFolder, Severity: IssueSeverity.Warning, Path: "updates.packages[3].path" });
        Assert.Contains(context.Issues, i => i is { Code: UpdateIssueCodes.NotFound, Path: "updates.packages[4].path" } && i.Detail!.Contains("{media}", StringComparison.Ordinal));
        Assert.Contains(context.Issues, i => i is { Code: UpdateIssueCodes.UnsupportedExtension, Path: "updates.packages[5]" });
        Assert.DoesNotContain(context.Issues, i => i.Path is not null && i.Path.StartsWith("updates.packages[6]", StringComparison.Ordinal));
    }

    [Fact]
    public void ArchitectureMismatch_SkipsThePackage()
    {
        const string arm = @"D:\Updates\windows11.0-kb5048667-arm64_aaaa.msu";
        var context = Context(Updates(new UpdatePackage { Path = arm }), Files(arm));

        Assert.Empty(UpdatePlanner.IntegrateUpdates(context));
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.ArchitectureMismatch && i.Severity == IssueSeverity.Warning);
    }

    [Theory]
    [InlineData("30 0", 0, false)]
    [InlineData("0 30", 0, false)]
    [InlineData("3010 30", 0, false)]
    [InlineData("30 30", 0, true)]
    [InlineData("30 87", 87, false)]
    public void GroupedDotNet_ToleratesTheFileOfAnAbsentVersion(string codes, int expected, bool warns)
    {
        const string net48 = @"D:\Updates\KB5066746\windows10.0-kb5066130-x64-ndp48.msu";
        const string net481 = @"D:\Updates\KB5066746\windows10.0-kb5066131-x64-ndp481.msu";
        var step = Assert.Single(UpdatePlanner.IntegrateUpdates(Context(
            Updates(new UpdatePackage { Path = net48, Kind = UpdateKind.DotNet }, new UpdatePackage { Path = net481, Kind = UpdateKind.DotNet }), Files(net48, net481), build: 19045)));
        var action = Assert.IsType<PowerShellAction>(Assert.Single(step.Actions));
        Assert.Equal([AddPackage(net48), AddPackage(net481)], new[] { step }.DismArguments());
        Assert.Equal(ProcessOutputKind.Dism, action.OutputKind);
        Assert.Equal(FailurePolicy.Abort, step.OnFailure);
        Assert.Contains("$notApplicable = -2146498530", action.Script);
        ScriptChecks.AssertPowerShell51(action.Script);
        if (OperatingSystem.IsWindows() || !ScriptRuntime.Available())
        {
            return;
        }

        // DISM factice : un code par appel. Un code de sortie ne dépasse pas 255 ici : 30 tient lieu de 0x800F081E, 194 de 3010.
        using var directory = new TempDirectory();
        var dism = directory.Combine("dism.sh");
        File.WriteAllText(directory.Combine("codes"), codes.Replace(' ', '\n') + "\n");
        File.WriteAllText(dism, $"#!/bin/sh\ncode=$(head -n 1 '{directory.Combine("codes")}')\nsed -i 1d '{directory.Combine("codes")}'\nexit $((code % 256))\n");
        File.SetUnixFileMode(dism, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var script = action.Script
            .Replace("$dism = 'dism.exe'", $"$dism = '{dism}'", StringComparison.Ordinal)
            .Replace("-2146498530", "30", StringComparison.Ordinal)
            .Replace("@(0, 3010)", "@(0, 194)", StringComparison.Ordinal);
        var run = ScriptRuntime.Run(script, directory, []);
        Assert.Equal(expected, run.ExitCode);
        Assert.Equal(warns, run.Output.Contains("AVERTISSEMENT : Aucun paquet applicable à l'image : KB5066130, KB5066131.", StringComparison.Ordinal));
        Assert.Equal(codes.Split(' ').Count(c => c == "30"), run.Output.Split("Paquet non applicable").Length - 1);
    }

    [Theory]
    [InlineData(UpdateKind.ServicingStack, ImageTargetKind.Install)]
    [InlineData(UpdateKind.SafeOS, ImageTargetKind.WinRE)]
    public void ServicingStackAndSafeOS_AlreadyReplaced_DoNotStopTheBuild(UpdateKind kind, ImageTargetKind image)
    {
        const string cab = @"D:\Updates\KB5001111\windows10.0-kb5001111-x64.cab";
        var step = Assert.Single(Integrate(Context(Updates(new UpdatePackage { Path = cab, Kind = kind, Targets = ImageTargets.All }), Files(cab), image)));
        Assert.Contains("$notApplicable", Assert.IsType<PowerShellAction>(Assert.Single(step.Actions)).Script);
    }

    [Fact]
    public void PackageThatAppliesToNoTargetedImage_IsReported()
    {
        const string safeOs = @"D:\Updates\safeos.cab";
        var context = Context(Updates(new UpdatePackage { Path = safeOs }), Files(safeOs));

        Assert.Empty(UpdatePlanner.IntegrateUpdates(context));
        var warning = Assert.Single(context.Issues, i => i.Code == UpdateIssueCodes.NotApplicable && i.Severity == IssueSeverity.Warning);
        Assert.Contains("WinRE", warning.Detail, StringComparison.Ordinal);
        Assert.Equal("updates.packages[0].targets", warning.Path);
    }

    [Fact]
    public void PackagesTargetingOtherImages_AreSilentlyIgnored()
    {
        var context = Context(Updates(new UpdatePackage { Path = @"D:\Updates\" + Target, Targets = ImageTargets.Boot }), Files(@"D:\Updates\" + Target));

        Assert.Empty(UpdatePlanner.IntegrateUpdates(context));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void AmbiguousCumulativeTarget_IsReported()
    {
        var context = Context(
            Updates(new UpdatePackage { Path = @"D:\Updates\LCU" }),
            Files(@"D:\Updates\LCU\cumulative-a.msu", @"D:\Updates\LCU\cumulative-b.msu"));

        var step = Assert.Single(UpdatePlanner.IntegrateUpdates(context));

        Assert.Equal([AddPackage(@"D:\Updates\LCU\cumulative-b.msu")], new[] { step }.DismArguments());
        Assert.Contains(context.Issues, i => i.Code == UpdateIssueCodes.AmbiguousTarget && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void Planner_ReturnsNothingWithoutTarget()
    {
        var context = TestContexts.Create(Updates(new UpdatePackage { Path = @"D:\Updates\" + Target }), kind: null);

        Assert.Empty(UpdatePlanner.IntegrateUpdates(context));
        Assert.Empty(UpdatePlanner.Cleanup(context));
    }

    [Fact]
    public void PlanBuilder_ServicesInstallWinREAndBootImagesWithUniqueSteps()
    {
        var preset = Updates(new UpdatePackage { Path = @"D:\Updates\" + Target, Targets = ImageTargets.All });
        preset.BootImage.Enabled = true;
        preset.BootImage.ServiceWinRE = true;
        var request = TestContexts.IsoRequest(1);
        request.KnownImages = [TestContexts.Windows11Pro(1, 26100)];

        var plan = new PlanBuilder().Build(preset, request);

        var updateSteps = plan.Steps.Where(s => s.Id.Contains(":updates-", StringComparison.Ordinal) && Name(s) != "updates-verify").ToList();
        Assert.Equal(
            ["install#1:updates-cu", "winre#1:updates-cu-ssu", "boot#1:updates-cu-ssu", "boot#1:updates-cu", "boot#2:updates-cu-ssu", "boot#2:updates-cu"],
            updateSteps.Select(s => s.Id[..s.Id.LastIndexOf(':')]));
        Assert.Equal(updateSteps.Count, updateSteps.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(
            [
                @"/Image:""C:\NTLike\Mount\Install"" /Add-Package /PackagePath:""C:\NTLike\Temp\Updates\CU-KB5048667-x64\" + Target + @"""",
                AddPackage(@"C:\NTLike\Temp\Updates\CU-KB5048667-x64\" + Target, "WinRE"),
            ],
            updateSteps.Take(2).DismArguments());

        // setup.exe et setuphost.exe : repris dans le support pendant que boot.wim #2 est monté, une seule fois.
        var ids = plan.Steps.Select(s => s.Id[..s.Id.LastIndexOf(':')]).ToList();
        Assert.Single(ids, i => i.EndsWith(":setup-files", StringComparison.Ordinal));
        Assert.InRange(ids.IndexOf("boot#2:setup-files"), ids.IndexOf("boot#2:updates-cu") + 1, ids.IndexOf("boot#2:unmount") - 1);
    }

    /// <summary>Une copie de plusieurs gigaoctets par mois resterait sinon dans l'espace de travail.</summary>
    [Fact]
    public void PlanBuilder_DeletesTheIsolatedCopiesOnceEveryImageIsServiced()
    {
        const string copies = @"C:\NTLike\Temp\Updates";
        var preset = Updates(new UpdatePackage { Path = @"D:\Updates\" + Target, Targets = ImageTargets.All });
        preset.BootImage.Enabled = true;
        preset.BootImage.ServiceWinRE = true;
        preset.Output.CreateIso = true;
        var request = TestContexts.IsoRequest(1, 6);
        request.KnownImages = [TestContexts.Windows11Pro(1, 26100), TestContexts.Windows11Pro(6, 26100)];

        var steps = new PlanBuilder().Build(preset, request).Steps;
        var release = Assert.Single(steps, s => Name(s) == "updates.release");
        var delete = Assert.IsType<DeletePathAction>(Assert.Single(release.Actions));
        Assert.Equal((copies, true), (delete.Path, delete.AllowFailure));
        var uses = Enumerable.Range(0, steps.Count).Where(i => steps[i] != release && steps[i].Actions.Exists(a => a.ToString().Contains(copies, StringComparison.Ordinal))).ToList();
        Assert.Contains(uses, i => steps[i].Id.StartsWith("boot#2", StringComparison.Ordinal));
        Assert.InRange(steps.IndexOf(release), uses[^1] + 1, steps.FindIndex(s => Name(s).StartsWith("iso.", StringComparison.Ordinal)) - 1);

        // Aucune copie avant Windows 11 24H2 : rien à supprimer.
        request.KnownImages = [TestContexts.Windows11Pro(1, 22631), TestContexts.Windows11Pro(6, 22631)];
        Assert.DoesNotContain(new PlanBuilder().Build(preset, request).Steps, s => Name(s) == "updates.release");
    }

    [Fact]
    public void PlanBuilder_FiltersWinREPackagesOnTheArchitectureOfItsEdition()
    {
        // Fichier de plusieurs architectures : la première édition connue est x86, celle qui est traitée est x64.
        const string safeOS = @"D:\Updates\windows10.0-kb5042320-x64.cab";
        var preset = Updates(new UpdatePackage { Path = safeOS, Kind = UpdateKind.SafeOS, Targets = ImageTargets.WinRE });
        preset.BootImage.ServiceWinRE = true;
        var x86 = TestContexts.Windows11Pro(1, 19045);
        x86.Architecture = ImageArchitecture.X86;
        var request = TestContexts.WimRequest(indexes: [2]);
        request.KnownImages = [x86, TestContexts.Windows11Pro(2, 19045)];

        var plan = new PlanBuilder(inputs: Files(safeOS)).Build(preset, request);

        Assert.Equal([AddPackage(safeOS, "WinRE")], plan.Steps.Where(s => s.Id.Contains(":updates-", StringComparison.Ordinal)).DismArguments());
        Assert.DoesNotContain(plan.Issues, i => i.Code == UpdateIssueCodes.ArchitectureMismatch);
    }
}
