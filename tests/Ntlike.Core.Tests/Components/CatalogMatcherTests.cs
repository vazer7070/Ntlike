using Ntlike.Core.Components;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Tests.Components;

public class CatalogMatcherTests
{
    [Theory]
    [InlineData("*")]
    [InlineData("*.*")]
    [InlineData("*_*")]
    [InlineData("Microsoft.*")]
    [InlineData("*_8wekyb3d8bbwe")]
    [InlineData("*Store*")]
    [InlineData("Microsoft.WindowsStore")]
    [InlineData("microsoft.windowsstore_22411.1401.8.0_x64__8wekyb3d8bbwe")]
    [InlineData("Microsoft.Windows*")]
    public void BroadOrDirectPatterns_TouchTheProtectedStore(string pattern)
    {
        var conflicts = CatalogMatcher.FindProtectedConflicts(ComponentKind.Appx, [pattern]);

        Assert.Contains(conflicts, c => c.Entry.Id == "appx-store");
    }

    [Theory]
    [InlineData("*VCLibs*", "appx-framework-vclibs")]
    [InlineData("Microsoft.VCLibs.140.00.UWPDesktop*", "appx-framework-vclibs")]
    [InlineData("Microsoft.UI.Xaml.3*", "appx-framework-ui-xaml")]
    [InlineData("Microsoft.NET.Native.*", "appx-framework-net-native-framework")]
    [InlineData("*AppInstaller*", "appx-app-installer")]
    public void FrameworkFamilies_AreProtected(string pattern, string expectedId) =>
        Assert.Contains(CatalogMatcher.FindProtectedConflicts(ComponentKind.Appx, [pattern]), c => c.Entry.Id == expectedId);

    [Theory]
    [InlineData("Microsoft.BingWeather*")]
    [InlineData("*Weather*")]
    [InlineData("Microsoft.ZuneVideo")]
    [InlineData("Clipchamp.Clipchamp_*")]
    [InlineData("Microsoft.Xbox*")]
    public void TargetedPatterns_DoNotTouchProtectedApps(string pattern) =>
        Assert.Empty(CatalogMatcher.FindProtectedConflicts(ComponentKind.Appx, [pattern]));

    [Fact]
    public void ProtectedConflicts_AreReportedPerPatternAndEntry_AfterNormalization()
    {
        var conflicts = CatalogMatcher.FindProtectedConflicts(ComponentKind.Appx, ["  *Store* ", "*store*", null, "", "Microsoft.BingNews"]);

        Assert.All(conflicts, c => Assert.Equal("*Store*", c.Pattern));
        Assert.Contains(conflicts, c => c.Entry.Id == "appx-store");
        Assert.DoesNotContain(conflicts, c => c.Entry.Id == "appx-bing-news");
    }

    [Fact]
    public void Packages_ProtectServicingStackAndFoundation()
    {
        var conflicts = CatalogMatcher.FindProtectedConflicts(ComponentKind.Package, ["Package_for_*", "*Foundation*", "Package_for_RollupFix*"]);

        Assert.Contains(conflicts, c => c.Pattern == "Package_for_*" && c.Entry.Id == "package-servicing-stack");
        Assert.Contains(conflicts, c => c.Pattern == "*Foundation*" && c.Entry.Id == "package-foundation");
        Assert.DoesNotContain(conflicts, c => c.Pattern == "Package_for_RollupFix*");
    }

    [Fact]
    public void FindEntries_RetainsEveryEntryAPatternCanRemove()
    {
        var xbox = CatalogMatcher.FindEntries(ComponentKind.Appx, "Microsoft.Xbox*").Select(e => e.Id).ToList();
        var steps = CatalogMatcher.FindEntries(ComponentKind.Capability, "App.StepsRecorder~~~~*");
        var smb = CatalogMatcher.FindEntries(ComponentKind.Feature, "SMB1Protocol*");

        Assert.Contains("appx-xbox-tcui", xbox);
        Assert.Contains("appx-xbox-gaming-overlay", xbox);
        Assert.DoesNotContain("appx-gaming-app", xbox);
        Assert.Equal("capability-steps-recorder", Assert.Single(steps).Id);
        Assert.Contains(smb, e => e.Id == "feature-smb1");
        Assert.Empty(CatalogMatcher.FindEntries(ComponentKind.Appx, "   "));
    }

    [Theory]
    [InlineData(ComponentKind.Appx, "Microsoft.BingWeather_4.53.0.0_x64__8wekyb3d8bbwe", "Microsoft.BingWeather")]
    [InlineData(ComponentKind.Capability, "App.StepsRecorder~~~~0.0.1.0", "App.StepsRecorder")]
    [InlineData(ComponentKind.Feature, "SMB1Protocol", "SMB1Protocol")]
    [InlineData(ComponentKind.Package, "Package_for_KB5048667~31bf3856ad364e35~amd64~~26100.2605.1.6", "Package_for_KB5048667~31bf3856ad364e35~amd64~~26100.2605.1.6")]
    public void IdentityName_KeepsTheNamePart(ComponentKind kind, string identity, string expected) =>
        Assert.Equal(expected, CatalogMatcher.IdentityName(kind, identity));

    [Fact]
    public void NormalizePatterns_TrimsAndDeduplicates() =>
        Assert.Equal(["a*", "B"], CatalogMatcher.NormalizePatterns([" a* ", "A*", null, " ", "B"]));

    [Theory]
    [InlineData("*", true)]
    [InlineData("*.*~?", true)]
    [InlineData("a*", false)]
    [InlineData("*7*", false)]
    public void IsTooBroad_RequiresALetterOrDigit(string pattern, bool expected) =>
        Assert.Equal(expected, CatalogMatcher.IsTooBroad(pattern));

    [Fact]
    public void FindEntry_MapsDismItemsToCatalogEntries()
    {
        var appx = CatalogMatcher.FindEntry(new AppxPackageInfo { DisplayName = "Microsoft.VCLibs.140.00", PackageName = "Microsoft.VCLibs.140.00_14.0.33519.0_x64__8wekyb3d8bbwe" });
        var capability = CatalogMatcher.FindEntry(new CapabilityInfo { Name = "OpenSSH.Server~~~~0.0.1.0" });
        var feature = CatalogMatcher.FindEntry(new FeatureInfo { Name = "smb1protocol" });
        var package = CatalogMatcher.FindEntry(new PackageInfo { Identity = "Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.2605.1.6" });

        Assert.Equal("appx-framework-vclibs", appx?.Id);
        Assert.Equal("capability-openssh-server", capability?.Id);
        Assert.Equal("feature-smb1", feature?.Id);
        Assert.Equal("package-cumulative-update", package?.Id);
        Assert.Null(CatalogMatcher.FindEntry(new FeatureInfo { Name = "Unknown-Feature" }));
    }

    [Fact]
    public void FindAppx_AcceptsDisplayOrFullPackageName()
    {
        Assert.Equal("appx-photos", CatalogMatcher.FindAppx("Microsoft.Windows.Photos_2024.11050.3002.0_x64__8wekyb3d8bbwe")?.Id);
        Assert.Equal("appx-pc-manager", CatalogMatcher.FindAppx("Microsoft.MicrosoftPCManager")?.Id);
        Assert.Null(CatalogMatcher.FindAppx(null));
    }

    [Theory]
    [InlineData("Microsoft.*", "*Store*", true)]
    [InlineData("Microsoft.VCLibs.*", "*Weather*", true)]
    [InlineData("Microsoft.VCLibs.*", "Contoso*", false)]
    [InlineData("a?c", "abc", true)]
    [InlineData("abc", "abd", false)]
    [InlineData("*", "", true)]
    [InlineData("A*", "*b", true)]
    [InlineData("x*", "y*", false)]
    public void PatternOverlap_Intersects(string first, string second, bool expected)
    {
        Assert.Equal(expected, PatternOverlap.Intersects(first, second));
        Assert.Equal(expected, PatternOverlap.Intersects(second, first));
    }

    [Theory]
    [InlineData("Microsoft.UI.Xaml.*", "Microsoft.UI.Xaml.")]
    [InlineData("*Store", "")]
    [InlineData("Abc?d", "Abc")]
    [InlineData("Plain", "Plain")]
    public void PatternOverlap_LiteralPrefix(string pattern, string expected) =>
        Assert.Equal(expected, PatternOverlap.LiteralPrefix(pattern));
}
