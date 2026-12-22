using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Tests.Dism;

public class DismCompatibilityTests
{
    [Theory]
    [InlineData(17763, 17763)]
    [InlineData(18362, 18362)]
    [InlineData(18363, 18362)]
    [InlineData(19041, 19041)]
    [InlineData(19045, 19041)]
    [InlineData(20348, 20348)]
    [InlineData(22000, 22000)]
    [InlineData(22621, 22621)]
    [InlineData(22631, 22621)]
    [InlineData(25398, 25398)]
    [InlineData(26100, 26100)]
    [InlineData(26200, 26100)]
    [InlineData(26220, 26100)]
    [InlineData(26300, 26100)]
    [InlineData(27842, 27842)]
    [InlineData(28000, 28000)]
    public void ServicingBaseBuild_GroupsEnablementPackageBuilds(int build, int expected) =>
        Assert.Equal(expected, DismCompatibility.ServicingBaseBuild(build));

    [Theory]
    [InlineData("10.0.26100.1", 26200, true)]
    [InlineData("10.0.26100.1", 26100, true)]
    [InlineData("10.0.26100.1", 19045, true)]
    [InlineData("10.0.22621.1", 22631, true)]
    [InlineData("10.0.19041.3636", 19045, true)]
    [InlineData("10.0.28000.1", 26200, true)]
    [InlineData("10.0.22621.1", 26200, false)]
    [InlineData("10.0.22631.1", 26100, false)]
    [InlineData("10.0.19041.3636", 22631, false)]
    [InlineData("10.0.19041.3636", 20348, false)]
    [InlineData("10.0.26100.1", 28000, false)]
    [InlineData("6.3.9600.17031", 19045, false)]
    public void Supports_ComparesServicingBases(string dism, int build, bool expected) =>
        Assert.Equal(expected, DismCompatibility.Supports(Version.Parse(dism), build));

    [Fact]
    public void Supports_IsUnknownWithoutBothVersions()
    {
        Assert.Null(DismCompatibility.Supports(null, 26100));
        Assert.Null(DismCompatibility.Supports(new Version(10, 0), 26100));
        Assert.Null(DismCompatibility.Supports(new Version(10, 0, 26100, 1), null));
        Assert.Null(DismCompatibility.Supports(new Version(10, 0, 26100, 1), 0));
    }

    [Fact]
    public void BuildOf_FallsBackToTheVersion()
    {
        Assert.Equal(26200, DismCompatibility.BuildOf(new WimImageInfo { Build = 26200, Version = "10.0.26100" }));
        Assert.Equal(26100, DismCompatibility.BuildOf(new WimImageInfo { Version = "10.0.26100" }));
        Assert.Null(DismCompatibility.BuildOf(new WimImageInfo { Version = "inconnue" }));
        Assert.Null(DismCompatibility.BuildOf(new WimImageInfo()));
        Assert.Null(DismCompatibility.BuildOf(null));
    }
}
