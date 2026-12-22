using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Downloads.Updates;

public sealed class UpdateTitleTests
{
    [Theory]
    [InlineData("2026-12 Cumulative Update for Windows 11 Version 25H2 for x64-based Systems (KB5099999) (26200.9999)", UpdateKind.Cumulative, 26200, true)]
    [InlineData("2025-10 Cumulative Update for Windows 11, version 24H2 for arm64-based Systems (KB5066835) (26100.6899)", UpdateKind.Cumulative, 26100, false)]
    [InlineData("2023-10 Cumulative Update for Windows 11 for x64-based Systems (KB5031358)", UpdateKind.Cumulative, 22000, true)]
    [InlineData("2025-12 Cumulative Update for .NET Framework 3.5 and 4.8.1 for Windows 11, version 25H2 for x64 (KB5072000)", UpdateKind.DotNet, 26200, true)]
    [InlineData("2025-12 Cumulative Update for .NET Framework 3.5, 4.8 and 4.8.1 for Windows 10 Version 22H2 for x64 (KB5072001)", UpdateKind.DotNet, 19045, true)]
    [InlineData("2025-12 Safe OS Dynamic Update for Windows 11 Version 24H2 for x64-based Systems (KB5072002)", UpdateKind.SafeOS, 26100, true)]
    [InlineData("2026-09 Safe OS Dynamic Update for Windows 11, versions 24H2, 25H2, and 26H2 for x64-based Systems (KB5125758)", UpdateKind.SafeOS, 26300, true)]
    [InlineData("2025-12 Setup Dynamic Update for Windows 11 Version 24H2 for x64-based Systems (KB5072003)", UpdateKind.SetupDynamicUpdate, 26100, true)]
    [InlineData("2021-08 Servicing Stack Update for Windows 10 Version 1809 for x64-based Systems (KB5005112)", UpdateKind.ServicingStack, 17763, true)]
    public void ClientTitles(string title, UpdateKind kind, int build, bool isX64)
    {
        var parsed = UpdateTitle.Parse(title);
        Assert.Equal(kind, parsed.Kind);
        Assert.True(parsed.IsFor(WindowsReleases.Find(build, isServer: false)!, isX64 ? ImageArchitecture.Amd64 : ImageArchitecture.Arm64));
        Assert.False(parsed.IsFor(WindowsReleases.Find(build, isServer: false)!, isX64 ? ImageArchitecture.Arm64 : ImageArchitecture.Amd64));
        Assert.False(parsed.IsFor(WindowsReleases.Find(22631, isServer: false)!, ImageArchitecture.Amd64));
    }

    [Theory]
    [InlineData("2025-12 Cumulative Update for Microsoft server operating system version 24H2 for x64-based Systems (KB5072033) (26100.7462)", UpdateKind.Cumulative, 26100)]
    [InlineData("2025-12 Cumulative Update for Microsoft server operating system, version 23H2 for x64-based Systems (KB5071542)", UpdateKind.Cumulative, 25398)]
    [InlineData("2025-12 Cumulative Update for Microsoft server operating system version 21H2 for x64-based Systems (KB5071547)", UpdateKind.Cumulative, 20348)]
    [InlineData("2025-12 Cumulative Update for .NET Framework 3.5, 4.8 and 4.8.1 for Microsoft server operating system version 21H2 for x64 (KB5072004)", UpdateKind.DotNet, 20348)]
    [InlineData("2025-12 Cumulative Update for Windows Server 2019 for x64-based Systems (KB5071544)", UpdateKind.Cumulative, 17763)]
    [InlineData("2025-12 Servicing Stack Update for Windows Server 2016 for x64-based Systems (KB5072005)", UpdateKind.ServicingStack, 14393)]
    [InlineData("2025-12 Security Monthly Quality Rollup for Windows Server 2012 R2 for x64-based Systems (KB5071503)", UpdateKind.Cumulative, 9600)]
    [InlineData("2025-12 Security Monthly Quality Rollup for Windows Server 2012 for x64-based Systems (KB5071505)", UpdateKind.Cumulative, 9200)]
    [InlineData("2025-12 Security and Quality Rollup for .NET Framework 3.5, 4.6.2, 4.7, 4.7.1, 4.7.2, 4.8 for Windows Server 2012 R2 for x64 (KB5072006)", UpdateKind.DotNet, 9600)]
    [InlineData("2025-12 Security Monthly Quality Rollup for Windows Server 2008 R2 for x64-based Systems (KB5071501)", UpdateKind.Cumulative, 7601)]
    public void ServerTitles_MatchOneRelease(string title, UpdateKind kind, int build)
    {
        var parsed = UpdateTitle.Parse(title);
        Assert.Equal(kind, parsed.Kind);
        var matching = WindowsReleases.All.Where(r => parsed.IsFor(r, ImageArchitecture.Amd64)).ToList();
        Assert.Equal(WindowsReleases.Find(build, isServer: true), Assert.Single(matching));
    }

    [Theory]
    [InlineData("2025-12 Dynamic Cumulative Update for Windows 11 Version 25H2 for x64-based Systems (KB5072033) (26200.7462)")]
    [InlineData("2025-11 Security Hotpatch Update for Windows 11 Version 24H2 for x64-based Systems (KB5068966)")]
    [InlineData("2025-12 Security Only Quality Update for Windows Server 2012 R2 for x64-based Systems (KB1111111)")]
    [InlineData("Cumulative Security Update for Internet Explorer 11 for Windows Server 2012 R2 for x64-based systems (KB2222222)")]
    [InlineData("2025-12 .NET 8.0.22 Security Update for x64 Client (KB3333333)")]
    [InlineData("Intel(R) Corporation - Net - 12.19.2.45")]
    public void OtherTitles_AreNotOffered(string title) => Assert.Null(UpdateTitle.Parse(title).Kind);

    [Theory]
    [InlineData("Windows Safe OS Dynamic Update", UpdateKind.SafeOS)]
    [InlineData("Windows 10 and later Dynamic Update", UpdateKind.SetupDynamicUpdate)]
    public void Windows10DynamicUpdates_AreToldApartByProduct(string products, UpdateKind kind) =>
        Assert.Equal(kind, UpdateTitle.Parse("2025-10 Dynamic Update for Windows 10 Version 22H2 for x64-based Systems (KB5068001)", products).Kind);

    [Fact]
    public void Marks_AreRead()
    {
        var title = UpdateTitle.Parse("2025-11 Cumulative Update Preview for Windows 11, version 25H2 for x64-based Systems (KB5070311) (26200.7309)");
        Assert.True(title.IsPreview);
        Assert.Equal((5070311, 26200, 7309, "2025-11"), (title.Kb, title.Build, title.Revision, title.Month));
        Assert.Equal("Cumulative (préversion) – Windows 11 25H2", title.Short);
        Assert.Equal(".NET 3.5 et 4.8.1 – Windows Server 2025", UpdateTitle.Parse("2025-12 Cumulative Update for .NET Framework 3.5 and 4.8.1 for Microsoft server operating system version 24H2 for x64 (KB1234567)").Short);
        Assert.Equal("Intel(R) Corporation - Net - 12.19.2.45", UpdateTitle.Parse("Intel(R) Corporation - Net - 12.19.2.45").Short);
    }
}
