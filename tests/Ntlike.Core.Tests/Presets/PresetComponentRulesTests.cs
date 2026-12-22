using Ntlike.Core.Components;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Presets;

/// <summary>
/// Accord entre la validation du preset (<c>NTL-COMP-1xx</c>) et le planificateur des composants (<c>NTL-COMP-0xx</c>), qui
/// fait autorité : les avertissements désignent les mêmes composants, avec les mêmes phrases, et aucun retrait n'est refusé.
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
            Assert.Equal(entry.Protected, codes.Contains("NTL-COMP-104") || (entry.Protected && codes.Contains("NTL-COMP-106")));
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

        var guarded = Assert.Single(issues, i => i.Code == "NTL-COMP-104");
        Assert.Equal("« Microsoft.WindowsStore* » retire Microsoft Store : Windows en dépend.", guarded.Message);
        var warned = Assert.Single(issues, i => i.Code == "NTL-COMP-105");
        Assert.StartsWith("« Microsoft.MicrosoftEdge.Stable » retire ", warned.Message, StringComparison.Ordinal);
        Assert.Contains("Edge est surtout une application Win32.", warned.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Réf.", warned.Detail, StringComparison.Ordinal);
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
    public void RemovedPath_HasTheVerdictOfThePlanner(string path)
    {
        var preset = new Preset { Name = "Test" };
        preset.Components.RemovePaths.Add(path);
        var context = TestContexts.Create(preset, build: Build);
        _ = ComponentPlanner.RemoveComponents(context).ToList();

        var planned = context.Issues.Where(i => i.Code is "NTL-COMP-004" or "NTL-COMP-005").Select(i => (i.Code == "NTL-COMP-004" ? "NTL-COMP-115" : "NTL-COMP-109", i.Message));

        Assert.Equal(planned, PresetValidator.Validate(preset).Where(i => i.Code is "NTL-COMP-109" or "NTL-COMP-115").Select(i => (i.Code, i.Message)));
    }

    private static void AssertSameVerdict(ComponentKind kind, string pattern, bool usesWinget)
    {
        var (validator, planner) = Codes(kind, pattern, usesWinget);
        var context = $"{kind} « {pattern} » : validation [{string.Join(", ", validator)}], plan [{string.Join(", ", planner)}]";

        foreach (var (own, other) in new[]
        {
            ("NTL-COMP-001", "NTL-COMP-104"), ("NTL-COMP-003", "NTL-COMP-102"), ("NTL-COMP-018", "NTL-COMP-106"),
        })
        {
            Assert.True(planner.Contains(own) == validator.Contains(other), context);
        }

        Assert.True(planner.Contains("NTL-COMP-002") == (validator.Contains("NTL-COMP-105") || validator.Contains("NTL-COMP-114")), context);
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
