using Ntlike.Core.Imaging;

namespace Ntlike.Core.Tests.Dism;

public class WindowsReleasesTests
{
    [Theory]
    [InlineData(26300, false, "Windows 11 26H2")]
    [InlineData(26100, false, "Windows 11 24H2")]
    [InlineData(26100, true, "Windows Server 2025")]
    [InlineData(17763, false, "Windows 10 1809")]
    [InlineData(17763, true, "Windows Server 2019")]
    [InlineData(7601, true, "Windows Server 2008 R2 SP1")]
    public void A_build_has_a_name_that_depends_on_the_edition(int build, bool isServer, string name) =>
        Assert.Equal(name, WindowsReleases.Find(build, isServer)?.Name);

    [Theory]
    [InlineData(null)]
    [InlineData(99999)]
    [InlineData(22631)]
    public void An_unknown_server_build_has_no_name(int? build) => Assert.Null(WindowsReleases.Find(build, isServer: true));

    [Fact]
    public void Each_build_appears_once_per_family() =>
        Assert.Equal(WindowsReleases.All.Count, WindowsReleases.All.Select(r => (r.Family, r.Build)).Distinct().Count());
}
