using Ntlike.Core.Components;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Presets;

/// <summary>
/// Accord entre la validation du preset (<c>NTL-COMP-1xx</c>) et le planificateur des composants (<c>NTL-COMP-0xx</c>), qui
/// fait autorité : ce que l'un refuse, l'autre le refuse aussi, et les avertissements désignent les mêmes composants.
/// </summary>
public class PresetComponentRulesTests
{
    private const int Build = 26200;

    [Theory]
    [InlineData(ComponentKind.Appx, false)]
    [InlineData(ComponentKind.Appx, true)]
    [InlineData(ComponentKind.Capability, false)]
    [InlineData(ComponentKind.Feature, false)]
    [InlineData(ComponentKind.Package, false)]
    public void EveryCatalogEntry_HasTheVerdictOfThePlanner(ComponentKind kind, bool usesWinget)
    {
        var entries = ComponentCatalogs.EntriesFor(kind);
        Assert.NotEmpty(entries);
        foreach (var entry in entries)
        {
            foreach (var pattern in entry.PresetPatterns.Concat(entry.Samples))
            {
                AssertSameVerdict(kind, pattern, usesWinget);
            }

            var codes = Codes(kind, entry.PresetPatterns[0], usesWinget).Validator;
            Assert.Equal(entry.Protected, codes.Contains("NTL-COMP-104"));
        }
    }

    [Theory]
    [InlineData(ComponentKind.Appx, "Microsoft.*")]
    [InlineData(ComponentKind.Appx, "*Store*")]
    [InlineData(ComponentKind.Appx, "*_8wekyb3d8bbwe")]
    [InlineData(ComponentKind.Appx, "Microsoft.UI.Xaml.3*")]
    [InlineData(ComponentKind.Appx, "*Edge*")]
    [InlineData(ComponentKind.Appx, "*Weather*")]
    [InlineData(ComponentKind.Package, "Package_for_*")]
    [InlineData(ComponentKind.Package, "*Foundation*")]
    [InlineData(ComponentKind.Package, "Package_for_KB5034441*")]
    [InlineData(ComponentKind.Package, "Microsoft-Windows-Hello-Face-Package*")]
    public void BroadPattern_HasTheVerdictOfThePlanner(ComponentKind kind, string pattern) =>
        AssertSameVerdict(kind, pattern, usesWinget: false);

    [Fact]
    public void ProtectedPattern_NamesTheComponentsWithoutTheReferenceOfTheCatalog()
    {
        var preset = new Preset();
        preset.Components.RemoveAppx.AddRange(["Microsoft.WindowsStore*", "Microsoft.MicrosoftEdge.Stable"]);

        var issues = PresetValidator.Validate(preset);

        var refused = Assert.Single(issues, i => i.Code == "NTL-COMP-104");
        Assert.Contains("« Microsoft.WindowsStore* » désigne des composants protégés, à ne jamais supprimer (Microsoft Store (Microsoft.WindowsStore))", refused.Message, StringComparison.Ordinal);
        var warned = Assert.Single(issues, i => i.Code == "NTL-COMP-105");
        Assert.Contains("(Microsoft.MicrosoftEdge.Stable) : Edge est surtout une application Win32.", warned.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Réf.", warned.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(19045, false)]
    [InlineData(26200, true)]
    [InlineData(null, true)]
    public void RiskyEntry_IsReportedOnlyForTheBuildsThatHaveIt(int? build, bool reported)
    {
        // La source de winget n'est provisionnée qu'à partir de Windows 11 (build 22000).
        var preset = new Preset();
        preset.Components.RemoveAppx.Add("Microsoft.Winget.Platform.Source");

        var issues = PresetValidator.Validate(preset, new PresetValidationContext { TargetBuild = build });

        Assert.Equal(reported, issues.Any(i => i.Code == "NTL-COMP-105"));
    }

    [Theory]
    [InlineData(@"Windows\System32\OneDriveSetup.exe")]
    [InlineData(@"Windows\Temp\*")]
    [InlineData(@"Windows\Web\Screen\img10?.jpg")]
    [InlineData(@"Users\*\AppData\Local\Temp")]
    [InlineData(@"Windows\SYSTEM~1\cmd.exe")]
    [InlineData(@"{mount}\Windows\Web")]
    [InlineData(@"Windows\System32\config\SAM")]
    [InlineData(@"Windows\System32\drivers\etc\hosts:flux")]
    [InlineData(@"\\serveur\partage")]
    [InlineData(@"Program Files\WindowsApps\Microsoft.*")]
    [InlineData(@"\")]
    public void RemovedPath_RefusedByThePlannerIsRefusedByTheValidator(string path)
    {
        var preset = new Preset { Name = "Test" };
        preset.Components.RemovePaths.Add(path);
        var context = TestContexts.Create(preset, build: Build);
        _ = ComponentPlanner.RemoveComponents(context).ToList();

        var refused = context.Issues.Any(i => i.Code is "NTL-COMP-004" or "NTL-COMP-005");

        Assert.Equal(refused, PresetValidator.Validate(preset).Any(i => i.Code == "NTL-COMP-109"));
    }

    private static void AssertSameVerdict(ComponentKind kind, string pattern, bool usesWinget)
    {
        var (validator, planner) = Codes(kind, pattern, usesWinget);
        var context = $"{kind} « {pattern} » : validation [{string.Join(", ", validator)}], plan [{string.Join(", ", planner)}]";

        Assert.True(planner.Contains("NTL-COMP-001") == validator.Contains("NTL-COMP-104"), context);

        // Le plan s'arrête au premier refus d'un motif ; la validation signale aussi ce qu'il casserait.
        Assert.True(!planner.Contains("NTL-COMP-002") || validator.Contains("NTL-COMP-105"), context);
        Assert.True(!validator.Contains("NTL-COMP-105") || planner.Contains("NTL-COMP-002") || planner.Contains("NTL-COMP-018"), context);
        Assert.True(!planner.Contains("NTL-COMP-018") || validator.Contains("NTL-COMP-106"), context);
        Assert.True(!validator.Contains("NTL-COMP-106") || planner.Contains("NTL-COMP-018") || planner.Contains("NTL-COMP-001"), context);
    }

    private static (HashSet<string> Validator, HashSet<string> Planner) Codes(ComponentKind kind, string pattern, bool usesWinget)
    {
        var preset = new Preset { Name = "Test" };
        var list = kind switch
        {
            ComponentKind.Appx => preset.Components.RemoveAppx,
            ComponentKind.Capability => preset.Components.RemoveCapabilities,
            ComponentKind.Feature => preset.Components.DisableFeatures,
            _ => preset.Components.RemovePackages,
        };
        list.Add(pattern);
        if (usesWinget)
        {
            preset.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Winget, PackageId = "7zip.7zip" });
        }

        var context = TestContexts.Create(preset, build: Build);
        _ = ComponentPlanner.RemoveComponents(context).ToList();
        return (
            Select(PresetValidator.Validate(preset, new PresetValidationContext { TargetBuild = Build })),
            Select(context.Issues));
    }

    private static HashSet<string> Select(IEnumerable<ValidationIssue> issues) =>
        issues.Select(i => i.Code).Where(c => c.StartsWith("NTL-COMP-", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
}
