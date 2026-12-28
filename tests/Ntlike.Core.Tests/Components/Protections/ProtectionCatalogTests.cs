using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Tests.Presets;

namespace Ntlike.Core.Tests.Components.Protections;

/// <summary>Fonctions protégeables : contenu bien formé, connaissances sourcées, réunion des fonctions requises.</summary>
public class ProtectionCatalogTests
{
    [Fact]
    public void Documentation_ListsEveryFunction()
    {
        var text = File.ReadAllText(PresetTestFiles.InRepo("docs", "presets.md"));

        Assert.All(ProtectionCatalog.Default.Entries, f => Assert.Contains($"| `{f.Id}` | {f.Name} | {f.Description} |", text, StringComparison.Ordinal));
    }

    public static TheoryData<string> Ids => new(ProtectionCatalog.Default.Entries.Select(f => f.Id));

    [Theory]
    [MemberData(nameof(Ids))]
    public void Function_IsDescribedWellFormedAndSourced(string id)
    {
        var function = ProtectionCatalog.Default.Find(id)!;

        Assert.Matches("^[a-z][a-z0-9-]+$", function.Id);
        Assert.False(string.IsNullOrWhiteSpace(function.Name) || string.IsNullOrWhiteSpace(function.Category));
        Assert.Matches("^(l'|le |la |les |[A-Zw])", function.Purpose);
        Assert.InRange($"Conservé pour {function.Purpose} : ".Length, 1, 80);
        Assert.EndsWith(".", function.Description, StringComparison.Ordinal);
        Assert.InRange($"{function.Name} : {function.Description}".Length, 1, 120);
        Assert.NotEqual(0, function.ItemCount);
        Assert.All(function.Requires, r => Assert.NotNull(ProtectionCatalog.Default.Find(r)));

        foreach (var list in RemovalLists.All)
        {
            var items = function.Of(list);
            Assert.Equal(items.Count, items.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(items, item =>
            {
                Assert.False(RemovalPatterns.IsKeep(item) || item != item.Trim(), item);
                Assert.True(item.Count(char.IsLetterOrDigit) >= 2, item);
            });
        }

        Assert.All(function.Tasks, t => Assert.StartsWith(@"\", t, StringComparison.Ordinal));
        Assert.All(function.SystemApps, a => Assert.EndsWith("_*", a, StringComparison.Ordinal));
        Assert.All(function.Registry, k => Assert.StartsWith("HK", k, StringComparison.Ordinal));
        Assert.All(function.Paths.Concat(function.Folders), p => Assert.False(p.StartsWith('\\') || p.Contains(':') || p.Contains('/'), p));

        // Chaque liste dit d'où elle vient, et rien d'autre n'est annoncé.
        var lists = new Dictionary<string, int>
        {
            ["appx"] = function.Appx.Count, ["systemApps"] = function.SystemApps.Count, ["capabilities"] = function.Capabilities.Count,
            ["features"] = function.Features.Count, ["packages"] = function.Packages.Count, ["paths"] = function.Paths.Count,
            ["folders"] = function.Folders.Count, ["tasks"] = function.Tasks.Count, ["services"] = function.Services.Count,
            ["inboxDrivers"] = function.InboxDrivers.Count, ["registry"] = function.Registry.Count, ["componentStore"] = function.ComponentStore ? 1 : 0,
        };
        Assert.Equal(lists.Where(l => l.Value > 0).Select(l => l.Key).Order(StringComparer.Ordinal), function.Sources.Keys.Order(StringComparer.Ordinal));
        Assert.All(function.Sources.Values, s => Assert.False(string.IsNullOrWhiteSpace(s)));
    }

    [Fact]
    public void Entries_HaveDistinctIdsNamesAndPurposes()
    {
        var entries = ProtectionCatalog.Default.Entries;

        Assert.True(entries.Count >= 30, $"{entries.Count}");
        Assert.Equal(entries.Count, entries.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(entries.Count, entries.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(entries.Count, entries.Select(e => e.Purpose).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Contents_IncludesWhatTheRequiredFunctionsNeed()
    {
        var catalog = new ProtectionCatalog(
        [
            new ProtectedFunction { Id = "a", Requires = ["b"], Services = ["A"] },
            new ProtectedFunction { Id = "b", Requires = ["c", "a"], Services = ["B", "a"] },
            new ProtectedFunction { Id = "c", Services = ["C"], ComponentStore = true },
        ]);

        var function = Assert.Single(catalog.Resolve(["a", "A ", "inconnue", null]));

        Assert.Equal("a", function.Id);
        Assert.Equal(["A", "B", "C"], function.Services);
        Assert.True(function.ComponentStore);
        Assert.Equal(["b", "c"], catalog.RequiredBy(catalog.Find("a")!).Select(f => f.Id));
        Assert.Equal(["A"], catalog.Find("a")!.Services);
    }

    [Theory]
    [InlineData(@"Windows\System32\spool\drivers\x64", @"Windows\System32\spool", true)]
    [InlineData(@"windows/system32/SPOOL", @"Windows\System32\spool", true)]
    [InlineData(@"Windows\System32", @"Windows\System32\spool", false)]
    [InlineData(@"Windows\System32\spoolsv.exe", @"Windows\System32\spool", false)]
    [InlineData(@"Windows\SystemApps\Microsoft.Windows.Search_cw5n1h2txyewy", @"Windows\SystemApps\Microsoft.Windows.Search_*", true)]
    public void Needs_ComparesPathsSegmentBySegment(string path, string needed, bool expected) =>
        Assert.Equal(expected, new ProtectedFunction { Paths = [needed] }.Needs(RemovalList.Paths, path));

    [Theory]
    [InlineData(@"Windows\SysWOW64", true)]
    [InlineData(@"Windows\SysWOW64\*", true)]
    [InlineData(@"Windows\*", false)]
    [InlineData(@"Windows", true)]
    [InlineData(@"Windows\Sys*64", true)]
    [InlineData(@"Windows\SysWOW64\OneDriveSetup.exe", false)]
    [InlineData(@"Windows\System32", false)]
    public void TakesFolder_SeesTheFolderItsParentsAndItsWholeContent(string removed, bool expected) =>
        Assert.Equal(expected || removed == @"Windows\*", ProtectedPaths.TakesFolder(removed, @"Windows\SysWOW64"));

    /// <summary>Un même contenu ne peut pas être décrit de deux façons : un ensemble sans risque ne touche aucune fonction par surprise.</summary>
    [Fact]
    public void Bundles_AndFunctionsUseTheSameNames()
    {
        var printing = ProtectionCatalog.Default.Find("printing")!;

        Assert.Contains("printing", ProtectionCatalog.Default.Needing(RemovalList.Services, "Spooler").Select(f => f.Id));
        Assert.True(printing.Needs(RemovalList.Services, "spooler"));
        Assert.False(printing.Needs(RemovalList.Drivers, "spooler"));
        Assert.True(BundleCatalog.Default.Entries.Count(b => ProtectionCatalog.Default.Entries.Any(f => RemovalLists.All.Any(l => RemovalLists.Of(b, l).Any(i => f.Needs(l, i))))) >= 10);
    }
}
