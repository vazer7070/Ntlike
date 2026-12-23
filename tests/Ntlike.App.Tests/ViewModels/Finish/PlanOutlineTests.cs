using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Finish;

public class PlanOutlineTests
{
    public static TheoryData<string> Templates() => [.. PresetTemplates.List().Select(t => t.Id)];

    [Fact]
    public void Steps_ShowWhereTheImageIsMounted()
    {
        var plan = SamplePlans.Edition(
            @"C:\NTLike",
            new PlanStep { Id = "apps", Title = "Suppression des applications", Phase = PlanPhase.RemoveComponents, TargetLabel = SamplePlans.Target });

        var rows = PlanOutline.Describe(plan, includeCommands: false);

        Assert.Equal(["Plan complet", "Préparation", "Montage de l'édition", "Suppression des applications", "Enregistrement et démontage", "Reconstruction"], rows.Select(r => r.Title));
        Assert.Equal([0, 1, 2, 3, 4, 5], rows.Select(r => r.Number));
        Assert.True(rows[0].IsWholePlan);
        Assert.Equal("5 étapes, dont 1 longue", rows[0].Caption);

        // Seule l'étape faite pendant le montage est en retrait, sans répéter l'image visée.
        Assert.Equal([false, false, false, true, false, false], rows.Select(r => r.Indent > 0));
        Assert.Equal("Montage · install.wim #5 · longue", rows[2].Caption);
        Assert.Equal("Image montée jusqu'à l'étape 4", rows[2].ScopeNote);
        Assert.Equal("Suppression de composants", rows[3].Caption);
        Assert.All(rows.Where(r => r.Number != 2), r => Assert.Null(r.ScopeNote));
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void EveryStepOfTheTemplates_HasItsOwnText(string template)
    {
        using var host = new FinishHost();
        host.Session.LoadPreset(PresetTemplates.Create(template), null);
        host.OpenSource(@"D:\ISO\Win11.iso", 2);
        if (host.Session.Preset.System == PresetSystem.Linux)
        {
            host.Session.SourcePath = @"D:\ISO\ubuntu.iso";
            host.Session.LinuxImage = Ntlike.Tests.Shared.LinuxSamples.UbuntuDesktop();
        }

        var plan = host.Get<BuildService>().CreatePreviewPlan();

        foreach (var includeCommands in new[] { false, true })
        {
            var rows = PlanOutline.Describe(plan, includeCommands);
            Assert.Equal(plan.Steps.Count + 1, rows.Count);
            Assert.All(rows.Skip(1), r => Assert.StartsWith($"{r.Number}. ", r.Text, StringComparison.Ordinal));

            // Rien ne se perd au découpage.
            var steps = string.Concat(rows.Skip(1).Select(r => r.Text)).ReplaceLineEndings(string.Empty);
            Assert.EndsWith(steps[^40..], rows[0].Text.TrimEnd().ReplaceLineEndings(string.Empty), StringComparison.Ordinal);
            Assert.True(rows.Skip(1).Sum(r => r.Text.Length) <= rows[0].Text.Length);
        }
    }

    [Fact]
    public void Titles_MaskTheSecretsOfThePlan()
    {
        var plan = SamplePlans.Edition(@"C:\NTLike", SamplePlans.Step("cmd", "Commande /password:Azerty-1234"));

        var rows = PlanOutline.Describe(plan, includeCommands: true);

        Assert.DoesNotContain(rows, r => r.Title.Contains("Azerty", StringComparison.Ordinal) || r.Text.Contains("Azerty", StringComparison.Ordinal));
    }
}
