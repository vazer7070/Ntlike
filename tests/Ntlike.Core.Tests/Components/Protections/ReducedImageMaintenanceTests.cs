using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Components.Protections;

/// <summary>Une image très allégée qui reçoit une mise à jour cumulative et une capacité garde ce que ses fonctions protégées demandent.</summary>
public class ReducedImageMaintenanceTests
{
    private const string Cumulative = @"D:\Updates\windows11.0-kb5055523-x64_aaaa.msu";
    private const string Capability = "OpenSSH.Server~~~~0.0.1.0";

    private static readonly string[] Protected = ["network", "printing", "domain", "recovery", "windows-update"];

    /// <summary>Le contenu d'origine est lu avant tout retrait, et l'image contrôlée après le dernier paquet et le dernier retrait.</summary>
    [Fact]
    public void Check_FramesEveryRemovalAndEveryPackage()
    {
        var plan = Build();

        var names = plan.Steps.Select(s => s.Id.Split(':')[1]).ToList();
        var removals = plan.Steps.Index().Where(s => s.Item.Actions.Any(a => a is DismPatternAction)).Select(s => s.Index).ToList();
        Assert.Contains("returned-remove", names);
        Assert.InRange(names.IndexOf("protections-source"), 0, removals[0] - 1);
        Assert.True(names.IndexOf("protections-verify") > Math.Max(removals[^1], names.FindLastIndex(n => n.StartsWith("updates-", StringComparison.Ordinal))));
        Assert.Equal(Protected, plan.Steps.SelectMany(s => s.Actions).OfType<VerifyProtectionsAction>().Last().Functions);
    }

    /// <summary>Le second retrait, après la mise à jour, respecte aussi les protections et garde la capacité que le preset ajoute.</summary>
    [Fact]
    public void SecondRemoval_KeepsTheSameThingsAsTheFirst()
    {
        var plan = Build();

        var actions = plan.Steps.SelectMany(s => s.Actions).OfType<DismPatternAction>().ToList();
        Assert.Contains(actions, a => a.Returned);
        Assert.Contains(actions, a => !a.Returned);
        foreach (var action in actions)
        {
            var patterns = RemovalPatterns.Parse(action.Patterns);
            var needed = Protected.Select(id => ProtectionCatalog.Default.Contents(ProtectionCatalog.Default.Find(id)!)).SelectMany(f => f.Of(ListOf(action)));
            Assert.All(needed.Where(n => !n.Contains('*')), n => Assert.Null(patterns.Match(n)));
        }

        var again = actions.OfType<RemoveCapabilitiesAction>().Single(a => a.Returned);
        Assert.Null(RemovalPatterns.Parse(again.Patterns).Match(Capability));
        Assert.NotNull(RemovalPatterns.Parse(again.Patterns).Match("OpenSSH.Client~~~~0.0.1.0"));
    }

    private static BuildPlan Build()
    {
        var preset = new Preset { Name = "Allégé" };
        preset.Components.Protect = [.. Protected];
        preset.Components.RemoveBundles = [.. BundleCatalog.Default.Entries.Select(b => b.Id)];
        preset.Components.RemoveCapabilities = ["*"];
        preset.Components.DisableFeatures = ["*"];
        preset.Components.RemovePackages = ["*"];
        preset.Features.AddCapabilities = [Capability];
        preset.Updates.Packages = [new UpdatePackage { Path = Cumulative }];
        var plan = new PlanBuilder(inputs: new InMemoryPlanInputs().AddFile(Cumulative, 900L << 20)).Build(preset, TestContexts.IsoRequest(6));
        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        return plan;
    }

    private static RemovalList ListOf(DismPatternAction action) => action switch
    {
        RemoveProvisionedAppxAction => RemovalList.Appx,
        RemoveCapabilitiesAction => RemovalList.Capabilities,
        DisableFeaturesAction => RemovalList.Features,
        RemovePackagesAction => RemovalList.Packages,
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };
}
