using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.Dism.Planning.DismPlanKit;

namespace Ntlike.Core.Tests.Dism.Planning;

/// <summary>Étapes DISM dans un plan complet produit par <see cref="PlanBuilder"/> (seules ces étapes sont vérifiées).</summary>
public class PlanBuilderDismTests
{
    private static readonly HashSet<string> DismStepNames =
    [
        "dism.workspace", "dism.cleanup", "install.prepare", "install.convert", "mount", "mount.check", "unmount", "commit",
        "settings.intl", "settings.associations", "install.rename", "install.export", "install.split", "boot.rebuild",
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
                "install#6:mount", "winre#1:mount", "winre#1:unmount", "install#6:settings.intl", "install#6:unmount",
                "install#4:mount", "winre#1:mount", "winre#1:unmount", "install#4:settings.intl", "install#4:unmount",
                "global:install.rename", "global:install.export",
                "boot#1:mount", "boot#1:unmount", "boot#2:mount", "boot#2:unmount",
                "global:boot.rebuild",
            ],
            steps.Select(Key));
        Assert.DoesNotContain(plan.Issues, i => i.Code.StartsWith("NTL-DISM-", StringComparison.Ordinal) && i.Severity == IssueSeverity.Error);
        Assert.Contains(plan.Issues, i => i.Code == "NTL-DISM-029");
        Assert.All(steps.SelectMany(s => s.Actions).OfType<RunProcessAction>(), a => Assert.Equal("dism.exe", a.FileName));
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
            ["global:dism.workspace", "global:dism.cleanup", "global:install.convert", "install#1:mount", "install#1:unmount", "global:install.export"],
            DismSteps(plan).Select(Key));
        var mount = DismSteps(plan).Single(s => Key(s) == "install#1:mount");
        Assert.Contains(@"/Mount-Image /ImageFile:""C:\NTLike\Output\install.wim"" /Index:1", mount.Actions.OfType<RunProcessAction>().Single().Arguments, StringComparison.Ordinal);
    }
}
