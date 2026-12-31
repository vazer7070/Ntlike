using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Tests.Unattend;

/// <summary>Intégrité des catalogues locales.json, timezones.json et product-keys.json.</summary>
public sealed partial class UnattendCatalogTests
{
    [Fact]
    public void Locale_catalog_is_consistent()
    {
        var all = LocaleCatalog.All;

        Assert.True(all.Count >= 80);
        AssertCommonEntryRules(all);
        Assert.All(all, e =>
        {
            Assert.Equal(e.Tag.ToLowerInvariant(), e.Id);
            Assert.Null(UnattendValidation.CheckLanguageTag(e.Tag));
            Assert.Matches(HexLcid(), e.Lcid);
            Assert.True(e.KeyboardLayout is null || KeyboardLayoutPattern().IsMatch(e.KeyboardLayout), e.Tag);
            Assert.Null(UnattendValidation.CheckInputLocale(e.DefaultInputLocale));
            Assert.Contains(e.Category, new[] { "Format régional", "Langue d'affichage" });
        });
        Assert.Equal(all.Count, all.Select(e => e.Tag).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(38, LocaleCatalog.DisplayLanguages.Count);
    }

    [Fact]
    public void Locale_lookups()
    {
        var french = LocaleCatalog.Find("FR-fr");

        Assert.NotNull(french);
        Assert.Equal("fr-FR", french.Tag);
        Assert.Equal("040c", french.Lcid);
        Assert.True(french.IsDisplayLanguage);
        Assert.Equal("040c:0000040c", LocaleCatalog.DefaultInputLocale("fr-FR"));
        Assert.Equal("0809:00000809", LocaleCatalog.DefaultInputLocale("en-GB"));
        Assert.Null(LocaleCatalog.Find("xx-XX"));
        Assert.Null(LocaleCatalog.Find(null));
    }

    [Fact]
    public void Time_zone_catalog_is_consistent()
    {
        var all = TimeZoneCatalog.All;

        Assert.Equal(144, all.Count);
        AssertCommonEntryRules(all);
        Assert.Equal(all.Count, all.Select(e => e.WindowsId).Distinct(StringComparer.Ordinal).Count());
        Assert.All(all, e =>
        {
            Assert.Matches(UtcOffsetPattern(), e.UtcOffset);
            var sign = e.UtcOffset[0] == '-' ? -1 : 1;
            var minutes = sign * ((int.Parse(e.UtcOffset[1..3]) * 60) + int.Parse(e.UtcOffset[4..6]));
            Assert.Equal(minutes, e.OffsetMinutes);
            Assert.StartsWith("(UTC", e.Name, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Time_zone_lookups()
    {
        Assert.Equal("Romance Standard Time", TimeZoneCatalog.Find("Romance Standard Time")?.WindowsId);
        Assert.Equal("Romance Standard Time", TimeZoneCatalog.Find("romance standard time")?.WindowsId);
        Assert.Equal(60, TimeZoneCatalog.Find("Romance Standard Time")?.OffsetMinutes);
        Assert.Equal(0, TimeZoneCatalog.Find("UTC")?.OffsetMinutes);
        Assert.Null(TimeZoneCatalog.Find("Europe/Paris"));
    }

    [Fact]
    public void Product_key_catalog_only_holds_published_kms_client_keys()
    {
        var all = ProductKeyCatalog.All;

        Assert.True(all.Count >= 20);
        AssertCommonEntryRules(all);
        Assert.Equal(all.Count, all.Select(e => e.Key).Distinct(StringComparer.Ordinal).Count());
        Assert.All(all, e =>
        {
            Assert.Null(UnattendValidation.CheckProductKey(e.Key));
            Assert.Equal(e.Key, UnattendValidation.NormalizeProductKey(e.Key));
            Assert.Equal(ProductKeyKind.Gvlk, e.Kind);
            Assert.StartsWith("gvlk-", e.Id, StringComparison.Ordinal);
            Assert.Equal("https://learn.microsoft.com/windows-server/get-started/kms-client-activation-keys", e.Source);
            Assert.NotEmpty(e.Products);
            Assert.Equal(e.Id.StartsWith("gvlk-server-", StringComparison.Ordinal), e.IsServer);
            Assert.True(e.MinBuild is null || e.MaxBuild is null || e.MinBuild <= e.MaxBuild, e.Id);
        });
    }

    [Theory]
    [InlineData("ServerStandard", 26100, "TVRH6-WHNXV-R9WG3-9XRFY-MY832")]
    [InlineData("ServerDatacenter", 26100, "D764K-2NDRG-47T6Q-P8T8W-YP6DF")]
    [InlineData("ServerStandard", 20348, "VDYBN-27WPP-V4HQT-9VMD4-VMK7H")]
    [InlineData("ServerDatacenter", 17763, "WMDGN-G9PQG-XVVXX-R3X43-63DFG")]
    [InlineData("ServerStandard", 9600, "D2N9P-3P6X9-2R39C-7RTCD-MDVJX")]
    [InlineData("ServerDatacenter", 9600, "W3GGN-FT8W3-Y4M27-J84CP-Q3VJ9")]
    [InlineData("Professional", 26200, "W269N-WFGWX-YVC9B-4J6C9-T83GX")]
    [InlineData("Enterprise", 22631, "NPPR9-FWDCX-D2C8J-H872K-2YT43")]
    public void Gvlk_lookup_by_edition_and_build(string editionId, int build, string expectedKey) =>
        Assert.Equal(expectedKey, ProductKeyCatalog.FindGvlk(editionId, build)?.Key);

    [Theory]
    [InlineData("ServerStandard", null)]
    [InlineData("ServerStandard", 9200)]
    [InlineData("Core", 26200)]
    [InlineData(null, 26100)]
    public void Gvlk_lookup_needs_a_known_edition_and_build(string? editionId, int? build) =>
        Assert.Null(ProductKeyCatalog.FindGvlk(editionId, build));

    [Fact]
    public void Key_lookup_ignores_case_and_spaces()
    {
        Assert.Equal("gvlk-windows-pro", ProductKeyCatalog.FindByKey(" w269n-wfgwx-yvc9b-4j6c9-t83gx ")?.Id);
        Assert.Null(ProductKeyCatalog.FindByKey("VK7JG-NPHTM-C97JM-9MPGT-3V66T"));
    }

    private static void AssertCommonEntryRules(IEnumerable<CatalogEntry> entries)
    {
        var list = entries.ToList();
        Assert.Equal(list.Count, list.Select(e => e.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(list, e =>
        {
            Assert.Matches(KebabId(), e.Id);
            Assert.False(string.IsNullOrWhiteSpace(e.Name), e.Id);
        });
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex KebabId();

    [GeneratedRegex("^[0-9a-f]{4}$")]
    private static partial Regex HexLcid();

    [GeneratedRegex("^[0-9a-f]{8}$")]
    private static partial Regex KeyboardLayoutPattern();

    [GeneratedRegex(@"^[+-][0-9]{2}:[0-9]{2}$")]
    private static partial Regex UtcOffsetPattern();
}
