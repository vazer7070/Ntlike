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

    /// <summary>
    /// Le fichier d'une image donne le build de la base, jamais celui qu'un petit paquet active : aucune version n'est affirmée tant que le
    /// registre ou le catalogue ne l'a pas dite.
    /// </summary>
    [Theory]
    [InlineData(19041, null, "Professional", "Windows 10 2004 à 22H2")]
    [InlineData(18362, null, "Professional", "Windows 10 1903 à 1909")]
    [InlineData(22621, null, "Core", "Windows 11 22H2 à 23H2")]
    [InlineData(26100, null, "Enterprise", "Windows 11 24H2 à 26H2")]
    [InlineData(19041, 19045, "Professional", "Windows 10 22H2")]
    [InlineData(19041, 19041, "Professional", "Windows 10 2004")]
    [InlineData(26100, 26200, "Professional", "Windows 11 25H2")]
    [InlineData(19041, null, "EnterpriseS", "Windows 10 21H2")]
    [InlineData(19041, null, "IoTEnterpriseSK", "Windows 10 21H2")]
    [InlineData(26100, null, "EnterpriseS", "Windows 11 24H2")]
    [InlineData(17763, null, "Professional", "Windows 10 1809")]
    [InlineData(26200, null, "Professional", "Windows 11 25H2")]
    [InlineData(26100, null, "ServerStandard", "Windows Server 2025")]
    [InlineData(26100, null, "ServerRdsh", "Windows 11 24H2 à 26H2")]
    [InlineData(12345, null, "Professional", null)]
    public void An_image_is_only_named_as_far_as_it_says(int build, int? installed, string edition, string? name) =>
        Assert.Equal(name, WindowsReleases.Of(new WimImageInfo { Index = 1, Build = build, EditionId = edition }.WithInstalledBuild(installed))?.Name);

    [Fact]
    public void A_build_of_another_base_is_not_the_one_of_the_image()
    {
        var image = new WimImageInfo { Index = 1, Build = 19041 };
        Assert.Same(image, image.WithInstalledBuild(26200));
        Assert.Same(image, image.WithInstalledBuild(null));
        Assert.Equal((19041, 19045), (image.WithInstalledBuild(19045).Build, image.WithInstalledBuild(19045).InstalledBuild));
    }

    [Fact]
    public void Each_build_appears_once_per_family() =>
        Assert.Equal(WindowsReleases.All.Count, WindowsReleases.All.Select(r => (r.Family, r.Build)).Distinct().Count());
}
