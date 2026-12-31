using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.System;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Components;

public class ComponentPlannerTests
{
    internal const string Tail = @" /English /LogPath:""C:\NTLike\Logs\dism.log"" /ScratchDir:""C:\NTLike\Scratch""";

    internal const string Image = @"/Image:""C:\NTLike\Mount\Install""";

    [Fact]
    public void RemoveComponents_EmitsDynamicActionsInOrder()
    {
        var preset = new Preset();
        preset.Components.RemoveAppx = ["Microsoft.BingWeather*", " microsoft.bingweather* ", "", "Clipchamp.Clipchamp"];
        preset.Components.RemoveCapabilities = ["App.StepsRecorder~~~~*"];
        preset.Components.DisableFeatures = ["SMB1Protocol*"];
        preset.Components.RemoveFeaturePayload = true;
        preset.Components.RemovePackages = ["*Windows-MediaPlayer*"];
        var context = TestContexts.Create(preset);

        var steps = ComponentPlanner.RemoveComponents(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.All(steps, s => Assert.Equal(PlanPhase.RemoveComponents, s.Phase));
        Assert.Equal(
            ["appx-remove", "capabilities-remove", "features-disable", "packages-unhide", "packages-remove"],
            steps.Select(s => s.Id.Split(':')[1]));
        var appx = Assert.IsType<RemoveProvisionedAppxAction>(Assert.Single(steps[0].Actions));
        Assert.Equal(@"C:\NTLike\Mount\Install", appx.ImagePath);
        Assert.Equal(["Microsoft.BingWeather*", "Clipchamp.Clipchamp"], appx.Patterns);
        Assert.Equal(["App.StepsRecorder~~~~*"], Assert.IsType<RemoveCapabilitiesAction>(Assert.Single(steps[1].Actions)).Patterns);
        var features = Assert.IsType<DisableFeaturesAction>(Assert.Single(steps[2].Actions));
        Assert.True(features.RemovePayload);
        Assert.Equal(["*Windows-MediaPlayer*"], Assert.IsType<RemovePackagesAction>(Assert.Single(steps[4].Actions)).Patterns);
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    /// <summary>Server Core n'a pas d'applications, Windows 8.1 pas de capacités : la liste refusée n'arrête pas la construction.</summary>
    [Theory]
    [InlineData("Client", 26100, false, false)]
    [InlineData("Server", 20348, false, false)]
    [InlineData("Server Core", 20348, true, false)]
    [InlineData("Server", 9600, false, true)]
    public void RemoveComponents_KnowsTheListsAWindowsMayNotHave(string installation, int build, bool appx, bool capabilities)
    {
        var preset = new Preset();
        preset.Components.RemoveAppx = ["*Xbox*"];
        preset.Components.RemoveCapabilities = ["App.StepsRecorder~*"];
        var info = TestContexts.Windows11Pro(build: build);
        info.InstallationType = installation;
        var context = TestContexts.Create(preset, info: info);

        var actions = ComponentPlanner.RemoveComponents(context).SelectMany(s => s.Actions).OfType<DismPatternAction>().ToList();

        Assert.Equal([appx, capabilities], actions.Select(a => a.MayBeUnsupported));
    }

    /// <summary>Ce que les ajouts ramènent est retiré après le dernier paquet ; ce que le preset ajoute lui-même est gardé.</summary>
    [Fact]
    public void ReturnedComponents_AreRemovedAgainAfterTheLastPackage()
    {
        const string language = @"D:\Updates\Microsoft-Windows-LanguageFeatures-Basic-fr-fr-Package~31bf3856ad364e35~amd64~~.cab";
        const string cumulative = @"D:\Updates\windows11.0-kb5055523-x64_aaaa.msu";
        var preset = new Preset();
        preset.Components.RemoveAppx = ["*Xbox*"];
        preset.Components.RemoveCapabilities = ["Language.*", "OpenSSH*"];
        preset.Components.DisableFeatures = ["*Fx*"];
        preset.Components.RemovePackages = ["*LanguageFeatures*"];
        preset.Features.EnableFeatures = ["NetFx3"];
        preset.Features.AddCapabilities = ["OpenSSH.Server~~~~0.0.1.0", "Language.OCR~~~fr-FR~0.0.1.0"];
        preset.Updates.Packages = [new UpdatePackage { Path = @"D:\Updates" }];
        var inputs = new InMemoryPlanInputs().AddFile(cumulative, 900L << 20).AddFile(language, 1L << 20);

        var plan = new PlanBuilder(inputs: inputs).Build(preset, TestContexts.IsoRequest(6));

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        var names = plan.Steps.Select(s => s.Id.Split(':')[1]).ToList();
        Assert.InRange(names.IndexOf("features-returned"), names.IndexOf("updates-cu") + 1, names.IndexOf("feature-enable") - 1);
        Assert.True(names.IndexOf("returned-remove") > names.FindLastIndex(n => n.StartsWith("updates-cu", StringComparison.Ordinal)));
        var again = plan.Steps.Single(s => s.Id.Contains(":returned-remove:", StringComparison.Ordinal)).Actions.Cast<DismPatternAction>().ToList();
        Assert.All(again, a => Assert.True(a.Returned));
        Assert.Equal(["*Xbox*"], again.OfType<RemoveProvisionedAppxAction>().Single().Patterns);
        var capabilities = RemovalPatterns.Parse(again.OfType<RemoveCapabilitiesAction>().Single().Patterns);
        Assert.All(new[] { "Language.Basic~~~fr-FR~0.0.1.0", "Language.OCR~~~fr-FR~0.0.1.0", "OpenSSH.Server~~~~0.0.1.0" }, c => Assert.Null(capabilities.Match(c)));
        Assert.All(new[] { "Language.Basic~~~en-US~0.0.1.0", "OpenSSH.Client~~~~0.0.1.0" }, c => Assert.NotNull(capabilities.Match(c)));
        var packages = RemovalPatterns.Parse(again.OfType<RemovePackagesAction>().Single().Patterns);
        Assert.Null(packages.Match("Microsoft-Windows-LanguageFeatures-Basic-fr-fr-Package~31bf3856ad364e35~amd64~~10.0.26100.1"));
        Assert.Null(packages.Match("Microsoft-Windows-LanguageFeatures-OCR-fr-fr-Package~31bf3856ad364e35~amd64~~10.0.26100.1"));
        Assert.NotNull(packages.Match("Microsoft-Windows-LanguageFeatures-Basic-en-us-Package~31bf3856ad364e35~amd64~~10.0.26100.1"));

        // Les paquets revenus sont masqués de nouveau : rendus supprimables juste avant, sauf ceux que le preset ajoute.
        Assert.Equal(names.IndexOf("returned-remove") - 1, names.IndexOf("returned-unhide"));
        var script = Unhide(plan).Actions.OfType<PowerShellAction>().Single().Script;
        Assert.Contains("$patterns = @('*LanguageFeatures*', '!", script, StringComparison.Ordinal);
        Assert.Contains("'!Microsoft-Windows-LanguageFeatures-Basic-fr-fr-Package~*'", script, StringComparison.Ordinal);

        preset.Components.UnhidePackages = true;
        preset.Components.RemovePackages = [];
        plan = new PlanBuilder(inputs: inputs).Build(preset, TestContexts.IsoRequest(6));
        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        Assert.Single(Unhide(plan).Actions.OfType<UnhidePackagesAction>());

        static PlanStep Unhide(BuildPlan plan) => Assert.Single(plan.Steps, s => s.Id.Contains(":returned-unhide:", StringComparison.Ordinal));
    }

    [Fact]
    public void ReturnedComponents_AreNotSoughtWhenNothingWasAdded()
    {
        var preset = new Preset { Components = { RemoveAppx = ["*Xbox*"], DisableFeatures = ["SMB1Protocol*"] } };

        var plan = new PlanBuilder().Build(preset, TestContexts.IsoRequest(6));

        Assert.DoesNotContain(plan.Steps, s => s.Id.Contains("returned", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ImageTargetKind.WinRE)]
    [InlineData(ImageTargetKind.BootWinPE)]
    [InlineData(ImageTargetKind.BootSetup)]
    public void ComponentPlanner_OnlyServicesInstallImages(ImageTargetKind kind)
    {
        var preset = new Preset();
        preset.Components.RemoveAppx = ["Microsoft.BingWeather*"];
        preset.Features.EnableFeatures = ["NetFx3"];
        var context = TestContexts.Create(preset, kind: kind);

        Assert.Empty(ComponentPlanner.RemoveComponents(context));
        Assert.Empty(ComponentPlanner.EnableFeatures(context));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void RemoveComponents_WithoutTarget_ReturnsNothing()
    {
        var preset = new Preset();
        preset.Components.RemoveAppx = ["Microsoft.BingWeather*"];

        Assert.Empty(ComponentPlanner.RemoveComponents(TestContexts.Create(preset, kind: null)));
    }

    [Theory]
    [InlineData("Microsoft.WindowsStore*")]
    [InlineData("*VCLibs*")]
    [InlineData("Microsoft.*")]
    [InlineData("*_8wekyb3d8bbwe")]
    public void ProtectedAppxPatterns_AreRemovedWithAWarning(string pattern)
    {
        var preset = new Preset();
        preset.Components.RemoveAppx = ["Microsoft.BingWeather*", pattern];
        var context = TestContexts.Create(preset);

        var steps = ComponentPlanner.RemoveComponents(context).ToList();

        var issue = Assert.Single(context.Issues, i => i.Code == ComponentIssueCodes.ProtectedComponent);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Equal("components.removeAppx[1]", issue.Path);
        Assert.Equal(["Microsoft.BingWeather*", pattern], Assert.IsType<RemoveProvisionedAppxAction>(Assert.Single(Assert.Single(steps).Actions)).Patterns);
    }

    [Fact]
    public void ProtectedPackages_AreRemovedWithAWarning()
    {
        var preset = new Preset();
        preset.Components.RemovePackages = ["Package_for_ServicingStack*"];
        var context = TestContexts.Create(preset);

        Assert.Equal(["packages-unhide", "packages-remove"], ComponentPlanner.RemoveComponents(context).Select(s => s.Id.Split(':')[1]));
        Assert.Contains(context.Issues, i => i.Code == ComponentIssueCodes.ProtectedComponent && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void TooBroadPatterns_AreAppliedWithAWarning()
    {
        var preset = new Preset();
        preset.Components.DisableFeatures = ["*"];
        var context = TestContexts.Create(preset);

        var step = Assert.Single(ComponentPlanner.RemoveComponents(context));
        Assert.Equal(["*"], Assert.IsType<DisableFeaturesAction>(Assert.Single(step.Actions)).Patterns);
        var issue = Assert.Single(context.Issues);
        Assert.Equal(ComponentIssueCodes.PatternTooBroad, issue.Code);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
    }

    [Fact]
    public void KeptPatterns_SilenceTheWarningAndReachTheAction()
    {
        var preset = new Preset();
        preset.Components.RemoveAppx = ["Microsoft.WindowsSto*", "!Microsoft.WindowsStore"];
        var context = TestContexts.Create(preset);

        var step = Assert.Single(ComponentPlanner.RemoveComponents(context));
        Assert.Equal(["Microsoft.WindowsSto*", "!Microsoft.WindowsStore"], Assert.IsType<RemoveProvisionedAppxAction>(Assert.Single(step.Actions)).Patterns);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void KeptPatternsAlone_RemoveNothing()
    {
        var preset = new Preset();
        preset.Components.RemoveAppx = ["!Microsoft.WindowsStore*"];
        preset.Components.RemovePackages = ["!*"];
        preset.Components.RemovePaths = [@"!Windows\Web"];

        var context = TestContexts.Create(preset);
        Assert.Empty(ComponentPlanner.RemoveComponents(context).Concat(ComponentPlanner.RemovePaths(context)));
    }

    [Fact]
    public void RiskyComponents_AreKeptWithAWarning()
    {
        var preset = new Preset();
        preset.Components.RemoveAppx = ["Microsoft.MicrosoftEdge.Stable"];
        preset.Components.DisableFeatures = ["NetFx4-AdvSrvs"];
        var context = TestContexts.Create(preset);

        var steps = ComponentPlanner.RemoveComponents(context).ToList();

        Assert.Equal(2, steps.Count);
        var warnings = context.Issues.Where(i => i.Code == ComponentIssueCodes.RiskyComponent).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, w => Assert.Equal(IssueSeverity.Warning, w.Severity));
        Assert.Contains(warnings, w => w.Message.Contains("risque", StringComparison.Ordinal));
    }

    [Fact]
    public void RiskWarnings_IgnoreEntriesOfOtherBuilds()
    {
        var preset = new Preset();
        preset.Components.RemoveAppx = ["Microsoft.Winget.Platform.Source"];
        var context = TestContexts.Create(preset, build: 19045);

        Assert.Single(ComponentPlanner.RemoveComponents(context));
        Assert.DoesNotContain(context.Issues, i => i.Code == ComponentIssueCodes.RiskyComponent);
    }

    [Theory]
    [InlineData(false, "components.removeAppx[0]")]
    [InlineData(true, "components.removeBundles")]
    public void WingetDependencies_AreRemovedWithAWarningWhenWingetSoftwareIsInstalled(bool fromBundle, string path)
    {
        var preset = new Preset();
        preset.PostSetup.Software = [new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Winget, PackageId = "7zip.7zip" }];
        if (fromBundle)
        {
            preset.Components.RemoveBundles = ["app-installer"];
        }
        else
        {
            preset.Components.RemoveAppx = ["Microsoft.Winget.Platform.Source*"];
        }

        var context = TestContexts.Create(BundleExpansion.Apply(preset));

        Assert.Single(ComponentPlanner.RemoveComponents(context));
        Assert.All(context.Issues, i => Assert.Equal((ComponentIssueCodes.RequiredByWinget, IssueSeverity.Warning, path), (i.Code, i.Severity, i.Path)));
        Assert.NotEmpty(context.Issues);
    }

    [Fact]
    public void RemovePaths_LiteralPathsTakeOwnershipAndWildcardsUseAScript()
    {
        var preset = new Preset();
        preset.Components.RemovePaths = [@"Windows\System32\OneDriveSetup.exe", @"\Windows\Web\Screen\img10?.jpg", @"!Windows\Web\Screen\img100.jpg"];
        var context = TestContexts.Create(preset);

        var step = Assert.Single(ComponentPlanner.RemovePaths(context));

        var delete = Assert.IsType<DeletePathAction>(step.Actions[1]);
        Assert.Equal(@"C:\NTLike\Mount\Install\Windows\System32\OneDriveSetup.exe", delete.Path);
        Assert.True(delete.TakeOwnership);
        Assert.True(delete.IgnoreMissing);
        var script = Assert.IsType<PowerShellAction>(step.Actions[0]).Script;
        Assert.Contains(@"$mount = 'C:\NTLike\Mount\Install'", script, StringComparison.Ordinal);
        Assert.Contains(@"$patterns = @('Windows\Web\Screen\img10?.jpg', '!Windows\Web\Screen\img100.jpg')", script, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", script.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(script);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void RemovePaths_FolderWithAKeptFileIsResolvedAtRunTime()
    {
        var preset = new Preset();
        preset.Components.RemovePaths = [@"Windows\Web", @"Windows\Help", @"!Windows\Web\Wallpaper\Windows"];

        var step = Assert.Single(ComponentPlanner.RemovePaths(TestContexts.Create(preset)));

        // Les motifs d'abord : un chemin complet ne leur retire pas ce qu'ils désignent.
        Assert.Contains(@"@('Windows\Web', '!Windows\Web\Wallpaper\Windows')", Assert.IsType<PowerShellAction>(step.Actions[0]).Script, StringComparison.Ordinal);
        Assert.Equal(@"C:\NTLike\Mount\Install\Windows\Help", Assert.IsType<DeletePathAction>(step.Actions[1]).Path);
    }

    [Fact]
    public void RemovePaths_WildcardScriptRemovesLinksWithoutTouchingTheirTarget()
    {
        if (!Dism.Planning.PowerShellHarness.Available || OperatingSystem.IsWindows())
        {
            return;
        }

        using var ps = new Dism.Planning.PowerShellHarness();

        // Dossier de l'ordinateur (hors de l'image), visé par une jonction de l'image et par un lien vers un fichier.
        var outside = ps.CreateFile("à conserver", "host", "données.txt");
        ps.CreateFile("x", "image", "Docs", "Contoso", "a.txt");
        ps.CreateFile("x", "image", "Docs", "Contoso.txt");
        var other = ps.CreateFile("x", "image", "Docs", "autre.txt");
        var kept = ps.CreateFile("x", "image", "Docs", "Contoso", "b", "garde.txt");
        Directory.CreateSymbolicLink(ps.PathOf("image", "Docs", "Con-dossier"), ps.PathOf("host"));
        File.CreateSymbolicLink(ps.PathOf("image", "Docs", "Con-fichier"), outside);

        var preset = new Preset();
        preset.Components.RemovePaths = [@"Do*\Con*", @"Docs\Contoso\*.txt", @"Docs\absent*", @"!Docs\Contoso\*\garde.txt"];
        var context = TestContexts.Create(preset);
        var step = Assert.Single(ComponentPlanner.RemovePaths(context));

        var run = ps.RunScript(Assert.IsType<PowerShellAction>(Assert.Single(step.Actions)).Script
            .Replace(@"$mount = 'C:\NTLike\Mount\Install'", $"$mount = '{ps.PathOf("image")}'", StringComparison.Ordinal));

        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Equal(
            new[] { other, kept }.Order(StringComparer.Ordinal),
            Directory.EnumerateFiles(ps.PathOf("image"), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        Assert.Equal("à conserver", File.ReadAllText(outside));
        Assert.Contains("4 éléments retirés.", run.Output, StringComparison.Ordinal);
        Assert.Contains(@"Motifs sans correspondance : Docs\absent*.", run.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"..\Windows\Temp")]
    [InlineData(@"C:\Windows\Temp")]
    [InlineData(@"Users\All Users\Contoso")]
    public void RemovePaths_RefusesOnlyMalformedPaths(string path)
    {
        var preset = new Preset();
        preset.Components.RemovePaths = [path];
        var context = TestContexts.Create(preset);

        Assert.Empty(ComponentPlanner.RemovePaths(context));
        var issue = Assert.Single(context.Issues);
        Assert.Equal((ComponentIssueCodes.InvalidRemovePath, IssueSeverity.Error, "components.removePaths[0]"), (issue.Code, issue.Severity, issue.Path));
    }

    [Theory]
    [InlineData(@"Windows\System32")]
    [InlineData(@"Windows\WinSxS\*")]
    public void RemovePaths_RemovesCriticalPathsWithAWarning(string path)
    {
        var preset = new Preset();
        preset.Components.RemovePaths = [path];
        var context = TestContexts.Create(preset);

        Assert.Single(Assert.Single(ComponentPlanner.RemovePaths(context)).Actions);
        var issue = Assert.Single(context.Issues);
        Assert.Equal((ComponentIssueCodes.CriticalRemovePath, IssueSeverity.Warning, "components.removePaths[0]"), (issue.Code, issue.Severity, issue.Path));
    }

    [Fact]
    public void RemovePaths_RemovesWinREAfterItsServicing()
    {
        var preset = new Preset();
        preset.BootImage.ServiceWinRE = true;
        preset.Components.RemovePaths = [@"Windows\System32\Recovery\Winre.wim", @"Windows\Web"];
        var context = TestContexts.Create(preset);

        Assert.Equal("Windows\\Web", Path(Assert.Single(ComponentPlanner.RemovePaths(context))));
        var late = Assert.Single(SystemContentPlanner.Finish(context));
        Assert.Equal(PlanPhase.Cleanup, late.Phase);
        Assert.Equal("Windows\\System32\\Recovery\\Winre.wim", Path(late));
        Assert.Contains(context.Issues, i => i.Code == ComponentIssueCodes.WinREPathRemoved && i.Severity == IssueSeverity.Warning);

        static string Path(PlanStep step) => Assert.IsType<DeletePathAction>(Assert.Single(step.Actions)).Path[@"C:\NTLike\Mount\Install\".Length..];
    }

    [Fact]
    public void EnableFeatures_NetFx3_UsesTheMediaSourceOffline()
    {
        var preset = new Preset();
        preset.Features.EnableFeatures = ["NetFx3", "netfx3", "Microsoft-Windows-Subsystem-Linux"];
        var context = TestContexts.Create(preset);

        var steps = ComponentPlanner.EnableFeatures(context).ToList();

        Assert.Equal(
            [
                @"dism.exe " + Image + @" /Enable-Feature /FeatureName:""NetFx3"" /All /Source:""C:\NTLike\Media\sources\sxs"" /LimitAccess" + Tail,
                @"dism.exe " + Image + @" /Enable-Feature /FeatureName:""Microsoft-Windows-Subsystem-Linux"" /All /Source:""C:\NTLike\Media\sources\sxs"" /LimitAccess" + Tail,
            ],
            steps.CommandLines());
        Assert.All(steps, s => Assert.Equal(PlanPhase.EnableFeatures, s.Phase));
        Assert.All(steps, s => Assert.Equal(FailurePolicy.Abort, s.OnFailure));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void EnableFeatures_NetFx3WithoutMedia_IsAnError()
    {
        var preset = new Preset();
        preset.Features.EnableFeatures = ["NetFx3"];
        var context = TestContexts.Create(preset, TestContexts.WimRequest());

        Assert.Empty(ComponentPlanner.EnableFeatures(context));
        var issue = Assert.Single(context.Issues);
        Assert.Equal(ComponentIssueCodes.SourceWithoutMedia, issue.Code);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal("features.enableFeatures[0]", issue.Path);
    }

    [Fact]
    public void EnableFeatures_NetFx3OnRecentBuilds_ContinuesOnFailure()
    {
        var preset = new Preset();
        preset.Features.EnableFeatures = ["NetFx3"];
        var context = TestContexts.Create(preset, build: ComponentPlanner.NetFx3LastFeatureBuild + 1);

        var step = Assert.Single(ComponentPlanner.EnableFeatures(context));

        Assert.Equal(FailurePolicy.Continue, step.OnFailure);
        Assert.Contains(context.Issues, i => i.Code == ComponentIssueCodes.NetFx3NotAFeature && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void EnableFeatures_RelativeSourceIsResolvedAgainstThePresetFolder()
    {
        var preset = new Preset();
        preset.Features.EnableFeatures = ["NetFx3"];
        preset.Features.FeatureSource = @"sxs";
        preset.Features.LimitAccess = false;
        var request = TestContexts.IsoRequest(1);
        request.PresetDirectory = @"D:\Presets";
        var context = TestContexts.Create(preset, request, inputs: new InMemoryPlanInputs().AddText(@"D:\Presets\sxs\microsoft-windows-netfx3-ondemand-package.cab", "x"));

        var step = Assert.Single(ComponentPlanner.EnableFeatures(context));

        Assert.Equal(@"dism.exe " + Image + @" /Enable-Feature /FeatureName:""NetFx3"" /All /Source:""D:\Presets\sxs""" + Tail, step.CommandLines().Single());
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void EnableFeatures_ReportsAMissingSourceFolder()
    {
        var preset = new Preset();
        preset.Features.EnableFeatures = ["NetFx3"];
        preset.Features.FeatureSource = @"E:\sources\sxs";
        var context = TestContexts.Create(preset, inputs: new InMemoryPlanInputs());

        Assert.Single(ComponentPlanner.EnableFeatures(context));
        Assert.Contains(context.Issues, i => i.Code == ComponentIssueCodes.SourceNotFound && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void EnableFeatures_RefusesWildcards()
    {
        var preset = new Preset();
        preset.Features.EnableFeatures = ["Microsoft-Hyper-V*"];
        var context = TestContexts.Create(preset);

        Assert.Empty(ComponentPlanner.EnableFeatures(context));
        Assert.Equal(ComponentIssueCodes.FeatureNameWildcard, Assert.Single(context.Issues).Code);
    }

    [Fact]
    public void AddCapabilities_CompletesIdentitiesFromTheCatalog()
    {
        var preset = new Preset();
        preset.Features.AddCapabilities = ["OpenSSH.Server", "Language.Basic~~~fr-FR~0.0.1.0", "OpenSSH.Server~~~~0.0.1.0"];
        preset.Features.CapabilitySource = @"E:\LanguagesAndOptionalFeatures";
        var context = TestContexts.Create(preset);

        var step = Assert.Single(ComponentPlanner.EnableFeatures(context));

        Assert.Equal(PlanPhase.EnableFeatures, step.Phase);
        Assert.Equal(
            [
                @"dism.exe " + Image + @" /Add-Capability /CapabilityName:""OpenSSH.Server~~~~0.0.1.0"" /Source:""E:\LanguagesAndOptionalFeatures"" /LimitAccess" + Tail,
                @"dism.exe " + Image + @" /Add-Capability /CapabilityName:""Language.Basic~~~fr-FR~0.0.1.0"" /Source:""E:\LanguagesAndOptionalFeatures"" /LimitAccess" + Tail,
            ],
            step.CommandLines());
        Assert.Contains(context.Issues, i => i.Code == ComponentIssueCodes.CapabilityIdentityCompleted && i.Severity == IssueSeverity.Info);
    }

    [Fact]
    public void AddCapabilities_RefusesIncompleteOrWildcardIdentities_AndWarnsWithoutSource()
    {
        var preset = new Preset();
        preset.Features.AddCapabilities = ["Contoso.Unknown", "OpenSSH.*", "Rsat.ActiveDirectory.DS-LDS.Tools~~~~0.0.1.0"];
        var context = TestContexts.Create(preset);

        var step = Assert.Single(ComponentPlanner.EnableFeatures(context));

        // Le Gestionnaire de serveur, dont ces outils dépendent, passe avant eux.
        Assert.Collection(
            new[] { step }.CommandLines(),
            a => Assert.Contains("Rsat.ServerManager.Tools~~~~0.0.1.0", a, StringComparison.Ordinal),
            a => Assert.Contains("Rsat.ActiveDirectory.DS-LDS.Tools~~~~0.0.1.0", a, StringComparison.Ordinal));
        Assert.Contains(context.Issues, i => i.Code == ComponentIssueCodes.CapabilityIdentityIncomplete && i.Path == "features.addCapabilities[0]");
        Assert.Contains(context.Issues, i => i.Code == ComponentIssueCodes.CapabilityNameWildcard && i.Path == "features.addCapabilities[1]");
        Assert.Contains(context.Issues, i => i.Code == ComponentIssueCodes.CapabilityWithoutSource && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void AddAppx_ProvisionsWithDependenciesAndLicense()
    {
        var preset = new Preset();
        preset.Features.AddAppx =
        [
            new AppxProvisioning
            {
                PackagePath = @"apps\Contoso.App.msixbundle",
                DependencyPackagePaths = [@"apps\Microsoft.VCLibs.x64.14.00.appx"],
                LicensePath = @"apps\license.xml",
                Regions = "all",
            },
            new AppxProvisioning { PackagePath = @"D:\Apps\Other.appx" },
            new AppxProvisioning { PackagePath = @"D:\Apps\Disabled.appx", Enabled = false },
        ];
        var request = TestContexts.IsoRequest(1);
        request.PresetDirectory = @"D:\Presets";
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\Presets\apps\Contoso.App.msixbundle", "x")
            .AddText(@"D:\Presets\apps\Microsoft.VCLibs.x64.14.00.appx", "x")
            .AddText(@"D:\Presets\apps\license.xml", "x")
            .AddText(@"D:\Apps\Other.appx", "x");
        var context = TestContexts.Create(preset, request, inputs: inputs);

        var steps = ComponentPlanner.ProvisionApps(context).ToList();

        Assert.Equal(
            [
                @"dism.exe " + Image + @" /Add-ProvisionedAppxPackage /PackagePath:""D:\Presets\apps\Contoso.App.msixbundle"" /DependencyPackagePath:""D:\Presets\apps\Microsoft.VCLibs.x64.14.00.appx"" /LicensePath:""D:\Presets\apps\license.xml"" /Region:""all""" + Tail,
                @"dism.exe " + Image + @" /Add-ProvisionedAppxPackage /PackagePath:""D:\Apps\Other.appx"" /SkipLicense" + Tail,
            ],
            steps.CommandLines());
        Assert.Contains(context.Issues, i => i.Code == ComponentIssueCodes.AppxWithoutDependencies && i.Path == "features.addAppx[1].dependencyPackagePaths");
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void AddAppx_ReportsMissingFilesAndEmptyPaths()
    {
        var preset = new Preset();
        preset.Features.AddAppx =
        [
            new AppxProvisioning { PackagePath = @"D:\Apps\Missing.msix", DependencyPackagePaths = [@"D:\Apps\Dep.appx"] },
            new AppxProvisioning { PackagePath = " " },
            new AppxProvisioning { PackagePath = @"D:\Apps\Tool.exe" },
        ];
        var context = TestContexts.Create(preset, inputs: new InMemoryPlanInputs().AddText(@"D:\Apps\Tool.exe", "x"));

        var steps = ComponentPlanner.ProvisionApps(context).ToList();

        Assert.Single(steps);
        var missing = Assert.Single(context.Issues, i => i.Code == ComponentIssueCodes.AppxFileMissing);
        Assert.Contains(@"D:\Apps\Missing.msix", missing.Detail, StringComparison.Ordinal);
        Assert.Contains(@"D:\Apps\Dep.appx", missing.Detail, StringComparison.Ordinal);
        Assert.Contains(context.Issues, i => i.Code == ComponentIssueCodes.AppxPathEmpty && i.Path == "features.addAppx[1].packagePath");
        Assert.Contains(context.Issues, i => i.Code == ComponentIssueCodes.AppxUnexpectedExtension && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void AddAppx_PathsInTheMediaAreNotCheckedAtPlanningTime()
    {
        var preset = new Preset();
        preset.Features.AddAppx = [new AppxProvisioning { PackagePath = @"{media}\apps\App.msix", DependencyPackagePaths = [@"{media}\apps\Dep.appx"] }];
        var context = TestContexts.Create(preset, inputs: new InMemoryPlanInputs());

        var step = Assert.Single(ComponentPlanner.ProvisionApps(context));

        Assert.Contains(@"/PackagePath:""C:\NTLike\Media\apps\App.msix""", step.CommandLines().Single(), StringComparison.Ordinal);
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void EnablesNetFx3_DetectsTheFeatureCaseInsensitively()
    {
        var preset = new Preset();
        Assert.False(ComponentPlanner.EnablesNetFx3(preset));
        preset.Features.EnableFeatures = [" netfx3 "];
        Assert.True(ComponentPlanner.EnablesNetFx3(preset));
    }

    [Fact]
    public void IssuesAreNotDuplicatedAcrossEditions()
    {
        var preset = new Preset();
        preset.Components.RemoveAppx = ["*"];
        var context = TestContexts.Create(preset);

        ComponentPlanner.RemoveComponents(context).ToList();
        context.BeginEdition(new ImageTarget { Kind = ImageTargetKind.Install, ImageFile = context.InstallImagePath, Index = 2, MountDirectory = @"C:\NTLike\Mount\Install" });
        ComponentPlanner.RemoveComponents(context).ToList();

        Assert.Single(context.Issues);
    }
}
