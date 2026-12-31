using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Updates;

namespace Ntlike.Core.Tests.Updates;

public sealed class WindowsSupportTests
{
    private static readonly DateOnly Today = new(2026, 12, 28);

    [Theory]
    [InlineData(19045, false, "Professional", "2025-10-14", true)]
    [InlineData(19045, false, "Enterprise", "2025-10-14", true)]
    [InlineData(19044, false, "EnterpriseS", "2027-01-12", false)]
    [InlineData(19044, false, "IoTEnterpriseS", "2032-01-13", false)]
    [InlineData(19044, false, null, null, false)]
    [InlineData(26100, false, "Professional", "2026-10-13", false)]
    [InlineData(26100, false, "Enterprise", "2027-10-12", false)]
    [InlineData(26100, false, "EnterpriseS", "2029-10-09", false)]
    [InlineData(26100, false, null, "2027-10-12", false)]
    [InlineData(28000, false, "Professional", "2028-03-14", false)]
    [InlineData(26300, false, "Core", "2028-10-10", false)]
    [InlineData(26100, true, "ServerStandard", "2034-11-14", false)]
    [InlineData(9600, true, "ServerStandard", "2023-10-10", true)]
    public void TheEndOfSupport_DependsOnTheEdition(int build, bool isServer, string? edition, string? end, bool isExtended)
    {
        var support = WindowsSupport.For(WindowsReleases.Find(build, isServer)!, edition);
        Assert.Equal(end, support?.End.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(isExtended, support?.IsExtended ?? false);
        Assert.Equal(isExtended ? support!.End : null, support?.IntegrableUntil);
    }

    /// <summary>Un support qui dure peut-être n'est pas dit terminé : la fin la plus tardive des versions possibles.</summary>
    [Theory]
    [InlineData(19041, "Professional", "2025-10-14")]
    [InlineData(19041, null, null)]
    [InlineData(19041, "EnterpriseS", "2027-01-12")]
    [InlineData(18362, "Professional", null)]
    [InlineData(22621, "Enterprise", "2026-11-10")]
    [InlineData(26100, "Professional", "2028-10-10")]
    public void AnUncertainVersion_HasTheLatestEnd(int build, string? edition, string? end)
    {
        var image = new WimImageInfo { Index = 1, Build = build, EditionId = edition, Architecture = ImageArchitecture.Amd64 };
        Assert.Equal(end, UpdateTarget.From(image)!.Support?.End.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ASupportedVersion_IsNotCommented()
    {
        var release = WindowsReleases.Find(26200, false)!;
        Assert.Null(WindowsSupport.For(release, "Professional")!.Describe("Windows 11 25H2", Today));
        Assert.Contains("ne s'intègrent pas", WindowsSupport.For(WindowsReleases.Find(19045, false)!, "Core")!.Describe("Windows 10 22H2", Today));
    }

    [Theory]
    [InlineData("6", 6, "Professional", true)]
    [InlineData("6", 1, "Professional", false)]
    [InlineData("professional", 6, "Professional", true)]
    [InlineData("Enterprise*", 3, "EnterpriseN", true)]
    [InlineData("Enterprise*", 3, null, false)]
    public void AnEdition_IsAnIndexOrAnIdentifier(string choice, int index, string? edition, bool expected) =>
        Assert.Equal(expected, EditionSelector.Matches([choice], index, edition is null ? null : new WimImageInfo { Index = index, EditionId = edition }));

    [Fact]
    public void NoEdition_MeansAll()
    {
        Assert.True(EditionSelector.Matches([], 4, null));
        Assert.True(EditionSelector.Matches([" "], 4, null));
        Assert.Equal(["9", "Core"], EditionSelector.Unmatched(["9", " Core ", "1"], [(1, null), (2, new WimImageInfo { EditionId = "Professional" })]));
        Assert.False(EditionSelector.IsValid("0"));
        Assert.False(EditionSelector.IsValid("Windows 11 Pro"));
    }

    [Fact]
    public void Editions_AreGroupedByTheUpdatesThatServeThem()
    {
        WimImageInfo Image(int index, int build, string edition, bool server = false, int revision = 1, ImageArchitecture architecture = ImageArchitecture.Amd64) => new()
        {
            Index = index, Build = build, ServicePackBuild = revision, EditionId = edition, Architecture = architecture, InstallationType = server ? "Server" : "Client",
        };
        var (groups, unknown) = UpdateGroup.Of([
            Image(1, 26100, "Professional", revision: 5000), Image(2, 26200, "Professional", revision: 4000), Image(3, 26200, "Enterprise", revision: 6000),
            Image(4, 26100, "ServerStandard", server: true), Image(5, 28000, "Professional", architecture: ImageArchitecture.Arm64), Image(6, 1, "?")]);
        Assert.Equal(["1 à 3", "4", "5"], groups.Select(g => UpdateGroup.Ranges(g.Indexes)));
        Assert.Equal((26200, 4000), (groups[0].Target.Release.Build, groups[0].Target.Revision));
        Assert.Equal([true, false, false], groups.Select(g => g.ServesMedia));
        Assert.Equal(6, Assert.Single(unknown).Index);
        Assert.Equal("1, 2, 5 à 7", UpdateGroup.Ranges([7, 1, 2, 6, 5]));
    }
}
