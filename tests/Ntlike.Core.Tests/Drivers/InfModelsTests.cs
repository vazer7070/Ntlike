using Ntlike.Core.Drivers;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Tests.Drivers;

/// <summary>
/// Décorations de <c>[Manufacturer]</c>. Chaque cas vient de « INF Manufacturer Section » ou de « Combining Platform Extensions with Operating System
/// Versions » (learn.microsoft.com, windows-hardware/drivers/install).
/// </summary>
public class InfModelsTests
{
    private static readonly DriverPlatform Windows11 = DriverPlatform.Of(ImageArchitecture.Amd64, 26100);

    private static string? Select(string decorations, DriverPlatform? platform = null) => InfModels.SelectDecoration(decorations.Split(','), platform ?? Windows11);

    [Theory]
    [InlineData("NTamd64", "NTamd64")]
    [InlineData("ntAMD64", "ntAMD64")]
    [InlineData("NTx86", null)]
    [InlineData("NTarm64", null)]
    [InlineData("NTx86,NTamd64,NTarm64", "NTamd64")]
    public void Architecture_MustBeTheOneOfWindows(string decorations, string? expected) => Assert.Equal(expected, Select(decorations));

    [Fact]
    public void UndecoratedSection_ServesOnlyX86()
    {
        Assert.Null(Select(string.Empty));
        Assert.Null(Select("NT"));
        Assert.Equal(string.Empty, Select(string.Empty, DriverPlatform.Of(ImageArchitecture.X86, 19045)));
        Assert.Equal("NT", Select("NT", DriverPlatform.Of(ImageArchitecture.X86, 19045)));
        Assert.Equal("NTx86.6.1", Select("NTx86.6.1,NT.5.1", DriverPlatform.Of(ImageArchitecture.X86, 19045)));
    }

    [Theory]
    [InlineData("NTamd64.6.1,NTamd64.10.0", "NTamd64.10.0")]
    [InlineData("NTamd64.6.1,NTamd64.6.3", "NTamd64.6.3")]
    [InlineData("NTamd64.11.0", null)]
    [InlineData("NTamd64.10.1", null)]
    [InlineData("NTamd64,NTamd64.6.0", "NTamd64.6.0")]
    [InlineData("NTamd64.10", "NTamd64.10")]
    public void HighestVersionNotAboveWindows_Wins(string decorations, string? expected) => Assert.Equal(expected, Select(decorations));

    [Theory]
    [InlineData("NTamd64.10.0...19041,NTamd64.10.0...22000", 26100, "NTamd64.10.0...22000")]
    [InlineData("NTamd64.10.0...19041,NTamd64.10.0...22000", 19045, "NTamd64.10.0...19041")]
    [InlineData("NTamd64.10.0,NTamd64.10.0...14393", 26100, "NTamd64.10.0...14393")]
    [InlineData("NTamd64.10.0,NTamd64.10.0...14393", 10240, "NTamd64.10.0")]
    [InlineData("NTamd64.10.0...26200", 26100, null)]
    [InlineData("NTamd64.10.0...26200", null, "NTamd64.10.0...26200")]
    public void Build_IsAMinimum(string decorations, int? build, string? expected) =>
        Assert.Equal(expected, Select(decorations, DriverPlatform.Of(ImageArchitecture.Amd64, build)));

    [Fact]
    public void Build_IsIgnoredOnANewerWindows() =>
        Assert.Equal("NTamd64.6.3...20000", Select("NTamd64.6.3...20000"));

    [Theory]
    [InlineData("NTamd64.10.0.1,NTamd64.10.0.3", 1, "NTamd64.10.0.1")]
    [InlineData("NTamd64.10.0.1,NTamd64.10.0.3", 3, "NTamd64.10.0.3")]
    [InlineData("NTamd64.10.0.3", 1, null)]
    [InlineData("NTamd64.6.1.3,NTamd64.10.0", 3, "NTamd64.10.0")]
    [InlineData("NTamd64.10.0,NTamd64.10.0.0x1", 1, "NTamd64.10.0.0x1")]
    public void ProductType_IsLookedAtAfterTheVersion(string decorations, int productType, string? expected) =>
        Assert.Equal(expected, Select(decorations, Windows11 with { ProductType = productType }));

    [Theory]
    [InlineData("NTamd64.10.0..0x100", 0x100, "NTamd64.10.0..0x100")]
    [InlineData("NTamd64.10.0..0x300", 0x100, null)]
    [InlineData("NTamd64.10.0..0x200,NTamd64.10.0", 0x100, "NTamd64.10.0")]
    public void EverySuite_IsRequired(string decorations, int suites, string? expected) =>
        Assert.Equal(expected, Select(decorations, Windows11 with { SuiteMask = suites }));

    [Theory]
    [InlineData("NTamd64.x")]
    [InlineData("amd64")]
    [InlineData("NTamd64.10.0.1.2.3.4")]
    public void UnknownDecoration_IsIgnored(string decoration) => Assert.Null(Select(decoration));

    [Fact]
    public void Read_UsesOneSectionPerManufacturer_AndTheFeatureScore()
    {
        var document = InfParser.Parse("""
            [Version]
            Signature = "$Windows NT$"
            [Manufacturer]
            %A% = Alpha, NTamd64.6.1, NTamd64.10.0...22000
            Beta = , NTamd64
            Gamma, NTx86
            [Alpha.NTamd64.6.1]
            %D% = Old, PCI\VEN_0001&DEV_0001
            [Alpha.NTamd64.10.0...22000]
            %D% = Alpha_Install, PCI\VEN_0001&DEV_0002, PCI\VEN_0001, PCI\CC_0200
            %D% = Alpha_Plain,, PCI\VEN_0001&DEV_0003
            [Beta.NTamd64]
            "Beta 1" = Beta_Install, USB\VID_0002&PID_0001
            [Gamma.NTx86]
            "Gamma" = Gamma_Install, USB\VID_0003&PID_0001
            [Alpha_Install.NTamd64]
            FeatureScore = 0x40
            [Alpha_Plain]
            CopyFiles = X
            [Strings]
            A = "Alpha Corp"
            D = "Alpha Network"
            """);

        var models = InfModels.Read(document, Windows11);

        Assert.Equal([@"PCI\VEN_0001&DEV_0002", string.Empty, @"USB\VID_0002&PID_0001"], models.Select(m => m.HardwareId));
        Assert.Equal((0x40, InfModels.DefaultFeatureScore, "Alpha Network"), (models[0].FeatureScore, models[1].FeatureScore, models[0].Description));
        Assert.Equal([@"PCI\VEN_0001", @"PCI\CC_0200"], models[0].CompatibleIds);
        Assert.Equal([@"PCI\VEN_0001&DEV_0003"], models[1].Ids);
    }

    [Fact]
    public void EmptyChosenSection_ExcludesThisWindows()
    {
        // Façon documentée d'exclure une version : une section décorée pour elle, et vide.
        var document = InfParser.Parse("""
            [Manufacturer]
            %A% = Alpha, NTamd64, NTamd64.10.0
            [Alpha.NTamd64]
            "Carte" = Install, PCI\VEN_0001&DEV_0001
            [Alpha.NTamd64.10.0]
            """);

        Assert.Empty(InfModels.Read(document, Windows11));
        Assert.Single(InfModels.Read(document, DriverPlatform.Of(ImageArchitecture.Amd64, 9600)));
    }

    [Theory]
    [InlineData(7601, 6, 1)]
    [InlineData(9200, 6, 2)]
    [InlineData(9600, 6, 3)]
    [InlineData(26200, 10, 0)]
    [InlineData(null, 10, 0)]
    public void Platform_ComesFromTheBuild(int? build, int major, int minor)
    {
        var platform = DriverPlatform.Of(ImageArchitecture.Unknown, build);

        Assert.Equal((major, minor, ImageArchitecture.Amd64), (platform.Major, platform.Minor, platform.Architecture));
    }

    [Theory]
    [InlineData("06/21/2024", 2024, 6, 21)]
    [InlineData("6/1/2024", 2024, 6, 1)]
    [InlineData("06-21-2024", 2024, 6, 21)]
    public void Dates_AreMonthFirst(string text, int year, int month, int day) => Assert.Equal(new DateOnly(year, month, day), InfDates.Parse(text));

    [Theory]
    [InlineData("1.2.3.4", "1.2.3.10", -1)]
    [InlineData("10.0", "10.0.0.0", 0)]
    [InlineData(null, "0.0.0.1", -1)]
    [InlineData("2.0", "1.9.9.9", 1)]
    public void Versions_AreComparedByNumbers(string? left, string? right, int order) => Assert.Equal(order, Math.Sign(InfDates.CompareVersions(left, right)));
}
