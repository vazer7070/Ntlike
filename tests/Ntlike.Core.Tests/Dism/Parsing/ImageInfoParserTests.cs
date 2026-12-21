using System.Globalization;
using Ntlike.Core.Dism.Parsing;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Tests.Dism.Parsing;

public class ImageInfoParserTests
{
    [Fact]
    public void Summary_BackToBackBlocksWithoutBlankLines_AreSplitOnRepeatedIndex()
    {
        var images = ImageInfoParser.Parse(DismSamples.Read("get-imageinfo-summary-sa.txt"));

        Assert.Collection(
            images,
            first =>
            {
                Assert.Equal(1, first.Index);
                Assert.Equal("Windows Server 2012 R2 SERVERSTANDARDCORE", first.Name);
                Assert.Equal("Windows Server 2012 R2 SERVERSTANDARDCORE", first.Description);
                Assert.Equal(6_653_342_051L, first.SizeBytes);
                Assert.False(first.HasDetails);
                Assert.Equal(ImageArchitecture.Unknown, first.Architecture);
            },
            second =>
            {
                Assert.Equal(2, second.Index);
                Assert.Equal("Windows Server 2012 R2 SERVERSTANDARD", second.Name);
                Assert.Equal(11_807_528_410L, second.SizeBytes);
            });
    }

    [Theory]
    [InlineData("lf")]
    [InlineData("crlf")]
    [InlineData("cr")]
    public void Summary_FullLayout_IgnoresBannerAndDetailsHeader(string endings)
    {
        var text = DismSamples.WithLineEndings(DismSamples.Read("get-imageinfo-summary.txt"), endings);

        var images = ImageInfoParser.Parse(text);

        Assert.Equal([1, 6], images.Select(i => i.Index));
        Assert.Equal(["Windows 11 Home", "Windows 11 Pro"], images.Select(i => i.Name));
        Assert.Equal([18_780_546_229L, 18_885_410_238L], images.Select(i => i.SizeBytes));
        Assert.All(images, i => Assert.Null(i.Version));
    }

    [Theory]
    [InlineData("lf")]
    [InlineData("crlf")]
    public void Detail_ReadsEveryField(string endings)
    {
        var text = DismSamples.WithLineEndings(DismSamples.Read("get-imageinfo-detail.txt"), endings);

        var info = Assert.Single(ImageInfoParser.Parse(text, CultureInfo.GetCultureInfo("en-US")));

        Assert.Equal(6, info.Index);
        Assert.Equal("Windows 11 Pro", info.Name);
        Assert.Equal("Windows 11 Pro", info.Description);
        Assert.Equal(18_885_410_238L, info.SizeBytes);
        Assert.False(info.WimBoot);
        Assert.Equal(ImageArchitecture.Amd64, info.Architecture);
        Assert.Null(info.Hal);
        Assert.Equal("10.0.26100", info.Version);
        Assert.Equal(26100, info.Build);
        Assert.Equal(1742, info.ServicePackBuild);
        Assert.Equal(0, info.ServicePackLevel);
        Assert.Equal("10.0.26100.1742", info.GetFullVersion());
        Assert.Equal("Professional", info.EditionId);
        Assert.Equal("Client", info.InstallationType);
        Assert.Equal("WinNT", info.ProductType);
        Assert.Equal("Terminal Server", info.ProductSuite);
        Assert.Equal("WINDOWS", info.SystemRoot);
        Assert.Equal(26503, info.DirectoryCount);
        Assert.Equal(111943, info.FileCount);
        Assert.Equal("9/6/2024 - 3:44:05 AM", info.CreatedText);
        Assert.Equal(new DateTime(2024, 9, 6, 3, 44, 5), info.Created);
        Assert.Equal(new DateTime(2024, 9, 6, 4, 12, 13), info.Modified);
        Assert.Equal(["en-US"], info.Languages);
        Assert.Equal("en-US", info.DefaultLanguage);
        Assert.True(info.HasDetails);
        Assert.False(info.IsWindowsPE);
        Assert.False(info.IsServer);
    }

    [Fact]
    public void Detail_MultiLanguageArm64_WithDotAndSpaceSeparators()
    {
        var info = Assert.Single(ImageInfoParser.Parse(DismSamples.Read("get-imageinfo-detail-multilang.txt")));

        Assert.Equal(3, info.Index);
        Assert.Equal(ImageArchitecture.Arm64, info.Architecture);
        Assert.Equal(19_120_004_118L, info.SizeBytes);
        Assert.Equal(27104, info.DirectoryCount);
        Assert.Equal(115377, info.FileCount);
        Assert.Equal(26200, info.Build);
        Assert.Equal(7171, info.ServicePackBuild);
        Assert.Equal(["de-DE", "fr-FR", "en-US"], info.Languages);
        Assert.Equal("fr-FR", info.DefaultLanguage);
        Assert.Equal(new DateTime(2026, 11, 21, 14, 5, 59), info.Created);
        Assert.Equal(new DateTime(2026, 11, 22, 9, 31, 2), info.Modified);
    }

    [Fact]
    public void Detail_BootSetupIndex_IsBootableWindowsPE()
    {
        var info = Assert.Single(ImageInfoParser.Parse(DismSamples.Read("get-imageinfo-boot-setup.txt")));

        Assert.Equal(2, info.Index);
        Assert.Equal("Microsoft Windows Setup (amd64)", info.Name);
        Assert.True(info.WimBoot);
        Assert.True(info.IsWindowsPE);
        Assert.Equal("WindowsPE", info.EditionId);
        Assert.Null(info.ProductSuite);
    }

    [Fact]
    public void ParseSingle_SelectsIndexOrUniqueBlock()
    {
        var summary = DismSamples.Read("get-imageinfo-summary.txt");
        var detail = DismSamples.Read("get-imageinfo-detail.txt");

        Assert.Equal("Windows 11 Pro", ImageInfoParser.ParseSingle(summary, 6)?.Name);
        Assert.Null(ImageInfoParser.ParseSingle(summary, 3));
        Assert.Equal(6, ImageInfoParser.ParseSingle(detail, 99)?.Index);
        Assert.Null(ImageInfoParser.ParseSingle(string.Empty, 1));
    }

    [Theory]
    [InlineData("")]
    [InlineData("The operation completed successfully.")]
    [InlineData("Deployment Image Servicing and Management tool\nVersion: 10.0.26100.1\n\nError: 87\n\nThe parameter is incorrect.\n")]
    public void Parse_EmptyOrErrorOutput_ReturnsNoImage(string text) => Assert.Empty(ImageInfoParser.Parse(text));

    [Fact]
    public void Parse_MalformedBlocks_AreSkippedAndUnknownKeysIgnored()
    {
        const string text = """
            Index : abc
            Name : Invalide

            Index : 0
            Name : Zéro

            Name : Sans index

            Index   :   4
            Name  :  Windows 11 Éducation
            Future Field : 42
            Size : inconnue
            Architecture : ia64
            Version : 10.0
            Created : le six septembre
            Languages : en-US (Default), fr-FR
            """;

        var info = Assert.Single(ImageInfoParser.Parse(text));

        Assert.Equal(4, info.Index);
        Assert.Equal("Windows 11 Éducation", info.Name);
        Assert.Equal(0, info.SizeBytes);
        Assert.Equal(ImageArchitecture.Unknown, info.Architecture);
        Assert.Equal("10.0", info.Version);
        Assert.Null(info.Build);
        Assert.Null(info.Created);
        Assert.Equal("le six septembre", info.CreatedText);
        Assert.Equal(["en-US", "fr-FR"], info.Languages);
        Assert.Equal("en-US", info.DefaultLanguage);
        Assert.True(info.HasDetails);
    }

    [Fact]
    public void Parse_UnindentedLanguageList_IsStillRead()
    {
        const string text = "Index : 1\nName : X\nLanguages :\nfr-FR (Default)\nen-GB\nThe operation completed successfully.\n";

        var info = Assert.Single(ImageInfoParser.Parse(text));

        Assert.Equal(["fr-FR", "en-GB"], info.Languages);
        Assert.Equal("fr-FR", info.DefaultLanguage);
    }

    [Fact]
    public void Parse_FourPartVersionWithoutServicePackBuild_FillsRevision()
    {
        var info = Assert.Single(ImageInfoParser.Parse("Index : 1\nName : X\nVersion : 10.0.22631.4460\n"));

        Assert.Equal(22631, info.Build);
        Assert.Equal(4460, info.ServicePackBuild);
        Assert.Equal("10.0.22631.4460", info.GetFullVersion());
    }

    [Theory]
    [InlineData("9/6/2024 - 3:44:05 AM", null, 2024, 9, 6, 3, 44, 5)]
    [InlineData("9/6/2024 - 3:44:05 PM", null, 2024, 9, 6, 15, 44, 5)]
    [InlineData("9/6/2024 - 12:30:00 AM", null, 2024, 9, 6, 0, 30, 0)]
    [InlineData("06/09/2024 - 03:44:05", "fr-FR", 2024, 9, 6, 3, 44, 5)]
    [InlineData("06/09/2024 - 03:44:05", "en-US", 2024, 6, 9, 3, 44, 5)]
    [InlineData("06/09/2024 - 03:44:05", null, 2024, 6, 9, 3, 44, 5)]
    [InlineData("06.09.2024 - 03:44:05", "de-DE", 2024, 9, 6, 3, 44, 5)]
    [InlineData("21/11/2026 - 14:05:59", "en-US", 2026, 11, 21, 14, 5, 59)]
    [InlineData("2024-09-06 - 03:44:05", null, 2024, 9, 6, 3, 44, 5)]
    [InlineData("2024/9/6 3:44:05", null, 2024, 9, 6, 3, 44, 5)]
    [InlineData("2024-09-06T03:44:05", null, 2024, 9, 6, 3, 44, 5)]
    [InlineData("9/6/2024", null, 2024, 9, 6, 0, 0, 0)]
    public void ParseDate_HandlesHostFormats(string text, string? culture, int y, int mo, int d, int h, int mi, int s)
    {
        var date = ImageInfoParser.ParseDate(text, culture is null ? null : CultureInfo.GetCultureInfo(culture));

        Assert.Equal(new DateTime(y, mo, d, h, mi, s), date);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("13/13/2024 - 10:00:00")]
    [InlineData("31/02/2024 - 10:00:00")]
    [InlineData("9/6/2024 - 25:00:00")]
    [InlineData("9/6/2024 - 13:00:00 PM")]
    [InlineData("inconnu")]
    public void ParseDate_InvalidText_ReturnsNull(string? text) => Assert.Null(ImageInfoParser.ParseDate(text));
}
