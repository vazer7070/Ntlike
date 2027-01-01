using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.Dism.Planning.DismPlanKit;

namespace Ntlike.Core.Tests.Dism.Planning;

/// <summary>Étapes DISM dans un plan complet produit par <see cref="PlanBuilder"/> (seules ces étapes sont vérifiées).</summary>
public class PlanBuilderDismTests
{
    private static readonly HashSet<string> DismStepNames =
    [
        "dism.workspace", "dism.cleanup", "install.prepare", "install.convert", "mount.verify", "mount", "mount.check", "unmount", "commit",
        "settings.intl", "settings.associations", "install.rename", "install.export", "install.split", "boot.rebuild",
        "winre.copy",
    ];

    private static List<PlanStep> DismSteps(BuildPlan plan) =>
        plan.Steps.Where(s => s.Id.Split(':') is [_, var name, _] && DismStepNames.Contains(name)).ToList();

    /// <summary>Identifiant sans le numéro d'ordre (qui dépend des étapes des autres modules).</summary>
    private static string Key(PlanStep step) => step.Id[..step.Id.LastIndexOf(':')];

    [Fact]
    public void FullIsoBuild_OrdersDismStepsAndBalancesScopes()
    {
        var preset = new Preset { Name = "Complet" };
        preset.BootImage.Enabled = true;
        preset.BootImage.ServiceWinRE = true;
        preset.Output.RemoveOtherEditions = true;
        preset.Output.Renames.Add(new EditionRename { Index = 6, Name = "Windows 11 Pro NTLike" });
        preset.Settings.AllIntl = "fr-FR";
        preset.Settings.TimeZone = "Romance Standard Time";
        var request = Request(SourceKind.Iso, @"D:\ISO\Win11.iso", 6, 4);
        request.KnownImages = Editions();

        var plan = new PlanBuilder().Build(preset, request);

        var steps = DismSteps(plan);
        PlanAssert.WellFormed(steps);
        Assert.Equal(
            [
                "global:dism.workspace", "global:dism.cleanup", "global:install.prepare",
                "install#6:mount.verify", "install#6:mount", "winre#1:mount.verify", "winre#1:mount", "winre#1:commit", "winre#1:unmount", "install#6:settings.intl", "install#6:commit", "install#6:unmount",
                "install#4:mount.verify", "install#4:mount", "install#4:winre.copy", "install#4:settings.intl", "install#4:commit", "install#4:unmount",
                "global:install.rename", "global:install.export",
                "boot#1:mount.verify", "boot#1:mount", "boot#1:commit", "boot#1:unmount", "boot#2:mount.verify", "boot#2:mount", "boot#2:commit", "boot#2:unmount",
                "global:boot.rebuild",
            ],
            steps.Select(Key));
        Assert.DoesNotContain(plan.Issues, i => i.Code.StartsWith("NTL-DISM-", StringComparison.Ordinal) && i.Severity == IssueSeverity.Error);
        Assert.Contains(plan.Issues, i => i.Code == "NTL-DISM-029");
        Assert.All(steps.SelectMany(s => s.Actions).OfType<RunProcessAction>(), a => Assert.Equal("dism.exe", a.FileName));
    }

    /// <summary>
    /// Un montage est annulé par un démontage sans enregistrement : il ne doit jamais porter sur une image que le plan n'a pas
    /// montée. L'étape qui précède chaque montage, sans portée ni action finale, vérifie donc que le dossier est vide.
    /// </summary>
    [Fact]
    public void EveryMount_FollowsACheckOfItsFolderThatRollsNothingBack()
    {
        var preset = WinREPreset();
        preset.BootImage.Enabled = true;
        preset.Output.CreateIso = true;
        preset.Deployment.Network.Enabled = true;
        preset.Deployment.Network.SharePath = @"\\srv-deploy\NTLikeDeploy$";
        var request = Request(SourceKind.Iso, @"D:\ISO\Win11.iso", 6);
        request.KnownImages = Editions();

        var plan = new PlanBuilder().Build(preset, request);

        var folders = new List<string>();
        for (var i = 1; i < plan.Steps.Count; i++)
        {
            foreach (var mount in plan.Steps[i].Actions.OfType<RunProcessAction>().Where(a => a.Arguments.StartsWith("/Mount-Image ", StringComparison.Ordinal)))
            {
                var folder = CommandLine.Split(mount.Arguments).Single(a => a.StartsWith("/MountDir:", StringComparison.Ordinal))["/MountDir:".Length..];
                folders.Add(folder);
                var check = plan.Steps[i - 1];
                Assert.Contains(".verify:", check.Id, StringComparison.Ordinal);
                Assert.Null(check.OpensScope);
                Assert.Empty(check.Finally);
                Assert.Equal(FailurePolicy.Abort, check.OnFailure);
                Assert.Contains($" = '{folder}'\r\n", Assert.Single(check.Actions.OfType<PowerShellAction>()).Script, StringComparison.Ordinal);
            }
        }

        Assert.Equal(
            [@"C:\NTLike\Mount\Boot", @"C:\NTLike\Mount\Boot", @"C:\NTLike\Mount\Boot", @"C:\NTLike\Mount\Install", @"C:\NTLike\Mount\Kit", @"C:\NTLike\Mount\WinRE"],
            folders.Order(StringComparer.Ordinal));
    }

    /// <summary>Preset qui traite WinRE : un dossier de pilotes et une mise à jour Safe OS le ciblent.</summary>
    private static Preset WinREPreset()
    {
        var preset = new Preset { Name = "WinRE" };
        preset.BootImage.ServiceWinRE = true;
        preset.Drivers.Sources = [new DriverSource { Path = @"D:\Drivers\Storage", Targets = ImageTargets.Install | ImageTargets.WinRE }];
        preset.Updates.Packages = [new UpdatePackage { Path = @"D:\Updates\windows11.0-kb5050575-x64.cab", Kind = UpdateKind.SafeOS, Targets = ImageTargets.WinRE }];
        return preset;
    }

    private static List<string> WinREKeys(BuildPlan plan) =>
        plan.Steps.Where(s => s.Id.StartsWith("winre#", StringComparison.Ordinal) || s.Id.Contains(":winre.copy:", StringComparison.Ordinal)).Select(Key).ToList();

    [Fact]
    public void SeveralEditions_ServiceWinREOnceThenCopyIt()
    {
        var request = Request(SourceKind.Iso, @"D:\ISO\Win11.iso", 6, 4, 1);
        request.KnownImages = Editions();

        var plan = new PlanBuilder().Build(WinREPreset(), request);

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        Assert.Equal(
            ["winre#1:mount.verify", "winre#1:mount", "winre#1:drivers-add", "winre#1:updates-safeos", "winre#1:updates-verify", "winre#1:commit", "winre#1:unmount", "install#4:winre.copy", "install#1:winre.copy"],
            WinREKeys(plan));

        // La copie est faite pendant que l'édition est montée, avant son démontage.
        var ids = plan.Steps.Select(Key).ToList();
        Assert.True(ids.IndexOf("install#4:mount") < ids.IndexOf("install#4:winre.copy"));
        Assert.True(ids.IndexOf("install#4:winre.copy") < ids.IndexOf("install#4:commit"));

        var issue = Assert.Single(plan.Issues, i => i.Code == "NTL-DISM-036");
        Assert.Equal(IssueSeverity.Info, issue.Severity);
        Assert.StartsWith("WinRE est traité une fois, avec l'édition", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SingleEdition_ServicesWinREWithoutKeepingACopy()
    {
        var request = Request(SourceKind.Iso, @"D:\ISO\Win11.iso", 6);
        request.KnownImages = Editions();

        var plan = new PlanBuilder().Build(WinREPreset(), request);

        Assert.Equal(["winre#1:mount.verify", "winre#1:mount", "winre#1:drivers-add", "winre#1:updates-safeos", "winre#1:updates-verify", "winre#1:commit", "winre#1:unmount"], WinREKeys(plan));
        Assert.DoesNotContain(plan.Issues, i => i.Code == "NTL-DISM-036");
        var scripts = plan.Steps.Where(s => Key(s) is "winre#1:mount" or "winre#1:unmount").Scripts().ToList();
        Assert.Equal(["$null", "$null"], scripts.Where(s => s.Script.Contains("$NtlShared = ", StringComparison.Ordinal)).Select(s => s.Variable("NtlShared")));
    }

    [Fact]
    public void EditionsOfDifferentVersions_ServiceWinREForEachVersion()
    {
        var request = Request(SourceKind.Wim, @"D:\Images\aio.wim", 1, 2, 3, 4);
        var editions = Editions(4);
        editions[2].Build = 19045;
        editions[3].Build = 19045;
        request.KnownImages = editions;

        var plan = new PlanBuilder().Build(WinREPreset(), request);

        Assert.Equal(
            [
                "winre#1:mount.verify", "winre#1:mount", "winre#1:drivers-add", "winre#1:updates-safeos", "winre#1:updates-verify", "winre#1:commit", "winre#1:unmount", "install#2:winre.copy",
                "winre#1:mount.verify", "winre#1:mount", "winre#1:drivers-add", "winre#1:updates-safeos", "winre#1:updates-verify", "winre#1:commit", "winre#1:unmount", "install#4:winre.copy",
            ],
            WinREKeys(plan));
        Assert.Equal(2, plan.Issues.Count(i => i.Code == "NTL-DISM-036"));
        PlanAssert.WellFormed(plan.Steps, plan.Issues);
    }

    [Fact]
    public void ServiceWinREPerEdition_KeepsSeparateServicing()
    {
        var request = Request(SourceKind.Iso, @"D:\ISO\Win11.iso", 6, 4);
        request.KnownImages = Editions();
        request.ServiceWinREPerEdition = true;

        var plan = new PlanBuilder().Build(WinREPreset(), request);

        Assert.Equal(2, plan.Steps.Count(s => s.OpensScope?.ScopeId == "winre#1"));
        Assert.DoesNotContain(plan.Steps, s => s.Id.Contains(":winre.copy:", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Issues, i => i.Code == "NTL-DISM-036");
    }

    [Fact]
    public void SetupDynamicUpdate_IsAppliedWithTheFirstEditionOnly()
    {
        var preset = new Preset { Name = "Setup" };
        preset.Updates.Packages = [new UpdatePackage { Path = @"D:\Updates\setupdu.cab", Kind = UpdateKind.SetupDynamicUpdate }];
        var request = Request(SourceKind.Iso, @"D:\ISO\Win11.iso", 6, 4);
        request.KnownImages = Editions();

        var plan = new PlanBuilder().Build(preset, request);

        Assert.Equal("install#6:setup-du", Key(Assert.Single(plan.Steps, s => s.Id.Contains(":setup-du:", StringComparison.Ordinal))));
    }

    [Fact]
    public void ExistingMount_ProducesCheckAndCommitOnly()
    {
        var request = Request(SourceKind.Wim, @"D:\Images\install.wim", 3, 5);
        request.ExistingMountDirectory = @"D:\Mount";

        var plan = new PlanBuilder().Build(new Preset { Name = "Monté" }, request);

        Assert.Equal(["global:dism.workspace", "install#3:mount.check", "install#3:commit"], DismSteps(plan).Select(Key));
        Assert.Contains(plan.Issues, i => i.Code == "NTL-DISM-004");
    }

    [Fact]
    public void EsdSource_IsConvertedThenRebuiltInOutput()
    {
        var preset = new Preset { Name = "ESD" };
        preset.Output.Compression = CompressionKind.Recovery;

        var plan = new PlanBuilder().Build(preset, Request(SourceKind.Esd, @"D:\Images\install.esd", 1));

        Assert.Equal(
            ["global:dism.workspace", "global:dism.cleanup", "global:install.convert", "install#1:mount.verify", "install#1:mount", "install#1:commit", "install#1:unmount", "global:install.export"],
            DismSteps(plan).Select(Key));
        var mount = DismSteps(plan).Single(s => Key(s) == "install#1:mount");
        Assert.Contains(@"/Mount-Image /ImageFile:""C:\NTLike\Output\install.wim"" /Index:1", mount.Actions.OfType<RunProcessAction>().Single().Arguments, StringComparison.Ordinal);
    }
}
