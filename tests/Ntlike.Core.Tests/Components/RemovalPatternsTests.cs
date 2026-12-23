using Ntlike.Core.Components;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.Dism.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Components;

public class RemovalPatternsTests
{
    [Fact]
    public void Parse_SeparatesKeptPatternsWhateverTheirPlace()
    {
        var set = RemovalPatterns.Parse(["!Microsoft.Paint*", " * ", null, "", "!", "! microsoft.paint* ", "*"]);

        Assert.Equal(["*"], set.Remove);
        Assert.Equal(["Microsoft.Paint*"], set.Keep);
        Assert.Equal(["*", "!Microsoft.Paint*"], set.All);
        Assert.False(set.IsEmpty);
        Assert.True(RemovalPatterns.Parse(["!Microsoft.Paint*"]).IsEmpty);
        Assert.Equal(["*", "!A"], RemovalPatterns.Normalize([" *", "! A", "!a"]));
    }

    [Theory]
    [InlineData("Microsoft.Paint", null)]
    [InlineData("Microsoft.BingNews", "*")]
    [InlineData("Clipchamp.Clipchamp", "Clip*")]
    public void Match_KeepsWhatAnExclusionDesignates(string name, string? expected) =>
        Assert.Equal(expected, RemovalPatterns.Parse(["Clip*", "!Microsoft.Paint", "*"]).Match(name));

    [Fact]
    public void PowerShellFunctions_GiveTheSameResult()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        string[][] lists =
        [
            ["*", "!Microsoft.WindowsStore*"],
            ["!*Paint*", "Microsoft.*", "Clipchamp.Clipchamp"],
            [" microsoft.bing* ", "", "!", "! *news*"],
            ["!*"],
            ["Nom[1]", "a?c", "!abc"],
            ["Microsoft.*", "*Bing*", "microsoft.bingn*", "!*News", "Absent*"],
            [],
        ];
        string[] names = ["Microsoft.WindowsStore", "Microsoft.Paint_1.0_x64__8wekyb3d8bbwe", "microsoft.BingWeather", "Microsoft.BingNews", "Clipchamp.Clipchamp", "Nom[1]", "Nom1", "abc", "aXc"];
        var body = new System.Text.StringBuilder(RemovalPatterns.PowerShellFunctions).AppendLine();
        var expected = new List<string>();
        foreach (var list in lists)
        {
            body.AppendLine($"$set = New-NtlPatternSet -Patterns @({string.Join(", ", list.Select(ImagePlanner.PowerShellLiteral))})");
            var set = RemovalPatterns.Parse(list);
            foreach (var name in names)
            {
                body.AppendLine($"Write-Output ('R:' + (Find-NtlPattern -Set $set -Names @('', {ImagePlanner.PowerShellLiteral(name)})))");
                expected.Add(set.Match(null, name) ?? string.Empty);
            }

            body.AppendLine("Write-Output ('R:' + ((@($set['Used'].Keys) | Sort-Object) -join '|'))");
            expected.Add(string.Join('|', set.Remove.Where(p => names.Any(n => Wildcard.IsMatch(n, p))).Order(StringComparer.InvariantCultureIgnoreCase)));
        }

        using var ps = new PowerShellHarness();
        var run = ps.Run(body.ToString());

        run.AssertSucceeded();
        Assert.Equal(expected, run.Results);
        TestSupport.ScriptChecks.AssertPowerShell51(body.ToString());
    }

    [Fact]
    public void DismPatterns_KeepExcludedItems()
    {
        var action = new RemoveProvisionedAppxAction(@"C:\M", ["*", "Clip*", "Microsoft.Paint", "Absent*", "!Microsoft.WindowsStore*", "!*_8wekyb3d8bbwe"]);
        AppxPackageInfo[] packages =
        [
            new() { DisplayName = "Microsoft.WindowsStore", PackageName = "Microsoft.WindowsStore_1_neutral_~_x" },
            new() { DisplayName = "Microsoft.Paint", PackageName = "Microsoft.Paint_1_neutral_~_8wekyb3d8bbwe" },
            new() { DisplayName = "Clipchamp.Clipchamp", PackageName = "Clipchamp.Clipchamp_1_neutral_~_y" },
        ];

        var matches = DismPatternMatcher.Match(action, packages);

        Assert.Equal("Clipchamp.Clipchamp", Assert.Single(matches).DisplayName);
        Assert.Equal(["Absent*"], matches.UnmatchedPatterns);
    }

    [Fact]
    public void Catalog_ExcludedEntriesAreNotRemoved()
    {
        var store = CatalogMatcher.FindAppx("Microsoft.WindowsStore")!;
        var weather = CatalogMatcher.FindAppx("Microsoft.BingWeather")!;

        Assert.True(CatalogMatcher.IsRemoved(store, ["*"]));
        Assert.False(CatalogMatcher.IsRemoved(store, ["!Microsoft.WindowsStore", "*"]));
        Assert.True(CatalogMatcher.IsRemoved(weather, ["!Microsoft.WindowsStore", "*"]));
        Assert.False(CatalogMatcher.IsRemoved(weather, ["!Microsoft.BingWeather*"]));
        Assert.DoesNotContain(CatalogMatcher.FindProtectedConflicts(ComponentKind.Appx, ["*Store*", "!Microsoft.WindowsStore*"]), c => c.Entry == store);
        Assert.Contains(CatalogMatcher.FindProtectedConflicts(ComponentKind.Appx, ["*Store*"]), c => c.Entry == store);

        // Une langue conservée ne conserve pas toutes les langues.
        var speech = CatalogMatcher.FindCapability("Language.Speech~~~fr-FR~0.0.1.0")!;
        Assert.True(CatalogMatcher.IsRemoved(speech, ["Language.Speech~~~*", "!Language.Speech~~~fr-FR~*"]));
        Assert.False(CatalogMatcher.IsTooBroad("!*"));
    }
}
