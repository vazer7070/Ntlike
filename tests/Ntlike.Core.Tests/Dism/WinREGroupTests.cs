using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Dism;

public class WinREGroupTests
{
    private static BuildRequest Request(int[] indexes, params WimImageInfo[] known)
    {
        var request = TestContexts.IsoRequest(indexes);
        request.KnownImages = known.ToList();
        return request;
    }

    private static WimImageInfo Edition(int index, Action<WimImageInfo>? change = null)
    {
        var info = TestContexts.Windows11Pro(index, 26100);
        info.ServicePackBuild = 1742;
        change?.Invoke(info);
        return info;
    }

    /// <summary>Groupes sous la forme <c>6:4,1</c> (édition traitée, puis celles qui reprennent le fichier).</summary>
    private static string Text(BuildRequest request) =>
        string.Join(" ", WinREGroup.Create(request).Select(g => g.ServicedIndex + ":" + string.Join(",", g.ReusedBy)));

    [Fact]
    public void SameVersion_FormsOneGroupInProcessingOrder()
    {
        var request = Request([6, 4, 1], Edition(1), Edition(4, i => i.EditionId = "ProfessionalN"), Edition(6));

        Assert.Equal("6:4,1", Text(request));
        var group = WinREGroup.For(request, 4);
        Assert.Equal(6, group.ServicedIndex);
        Assert.True(group.IsShared);
        Assert.False(group.IsLastUse(6));
        Assert.False(group.IsLastUse(4));
        Assert.True(group.IsLastUse(1));
    }

    [Fact]
    public void UnknownEditions_FormOneGroup() => Assert.Equal("2:3", Text(Request([2, 3])));

    [Fact]
    public void SingleEdition_IsNotShared()
    {
        var group = Assert.Single(WinREGroup.Create(Request([6], Edition(6))));

        Assert.False(group.IsShared);
        Assert.False(group.IsLastUse(6));
    }

    [Theory]
    [InlineData("architecture")]
    [InlineData("build")]
    [InlineData("update")]
    [InlineData("language")]
    [InlineData("installation")]
    [InlineData("unknown")]
    public void DifferentRecoveryEnvironments_AreServicedSeparately(string difference)
    {
        var other = Edition(2, i =>
        {
            switch (difference)
            {
                case "architecture":
                    i.Architecture = ImageArchitecture.Arm64;
                    break;
                case "build":
                    i.Build = 22631;
                    break;
                case "update":
                    i.ServicePackBuild = 4061;
                    break;
                case "language":
                    i.Languages = ["en-US"];
                    break;
                case "installation":
                    i.InstallationType = "Server Core";
                    break;
            }
        });
        WimImageInfo[] known = difference == "unknown" ? [Edition(1), Edition(3)] : [Edition(1), other, Edition(3)];

        Assert.Equal("1:3 2:", Text(Request([1, 2, 3], known)));
    }

    [Fact]
    public void LanguageOrderAndCase_DoNotMatter()
    {
        var first = Edition(1, i => i.Languages = ["fr-FR", "en-US"]);
        var second = Edition(2, i => i.Languages = ["en-us", "FR-fr"]);

        Assert.Equal("1:2", Text(Request([1, 2], first, second)));
    }

    [Fact]
    public void VersionWithoutBuild_IsComparedAsABuild()
    {
        var first = Edition(1);
        var second = Edition(2, i => { i.Build = null; i.Version = "10.0.26100"; });

        Assert.Equal("1:2", Text(Request([1, 2], first, second)));
    }

    [Fact]
    public void PerEditionServicing_DisablesSharing()
    {
        var request = Request([6, 4], Edition(4), Edition(6));
        request.ServiceWinREPerEdition = true;

        Assert.Equal("6: 4:", Text(request));
    }

    [Fact]
    public void EditionOutsideTheRequest_IsAlone()
    {
        var group = WinREGroup.For(Request([1], Edition(1)), 9);

        Assert.Equal(9, group.ServicedIndex);
        Assert.False(group.IsShared);
    }
}
