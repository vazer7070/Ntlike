using Ntlike.Core.Components;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Components;

public class AppPackageTests
{
    [Theory]
    [InlineData("AppxManifest.xml")]
    [InlineData("AppxMetadata/AppxBundleManifest.xml")]
    public void Name_is_read_in_the_manifest(string manifest) =>
        Assert.Equal("Contoso.Notes", AppPackage.ReadName(new MemoryStream(TestApp.Package(manifest, "Contoso.Notes"))));

    [Fact]
    public void Another_file_has_no_name()
    {
        var package = TestApp.Package("AppxManifest.xml", "Contoso.Notes");
        Assert.Null(AppPackage.ReadName(new MemoryStream(TestApp.Package("lisezmoi.xml", "Contoso.Notes"))));
        Assert.Null(AppPackage.ReadName(new MemoryStream(TestApp.Package("AppxManifest.xml", " "))));
        for (var length = 0; length < package.Length; length += 7)
        {
            Assert.Null(AppPackage.ReadName(new MemoryStream(package[..length])));
        }
    }
}
