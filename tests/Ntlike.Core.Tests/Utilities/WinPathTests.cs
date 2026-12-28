using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Utilities;

public class WinPathTests
{
    [Theory]
    [InlineData("C:/a//b\\c", @"C:\a\b\c")]
    [InlineData(@"\\srv\share\\x", @"\\srv\share\x")]
    [InlineData(@"Windows\System32", @"Windows\System32")]
    public void Normalize_UsesBackslashesAndCollapsesDuplicates(string input, string expected) =>
        Assert.Equal(expected, WinPath.Normalize(input));

    [Fact]
    public void Combine_JoinsSegmentsWithSingleBackslash() =>
        Assert.Equal(@"C:\NTLike\Mount\Install", WinPath.Combine(@"C:\NTLike\", "Mount", @"\Install"));

    [Fact]
    public void Combine_DriveRootedSegmentResets() =>
        Assert.Equal(@"D:\b", WinPath.Combine(@"C:\a", @"D:\b"));

    [Fact]
    public void Combine_UncSegmentResets() =>
        Assert.Equal(@"\\srv\share", WinPath.Combine(@"C:\a", @"\\srv\share"));

    [Fact]
    public void InImage_IgnoresLeadingSeparators() =>
        Assert.Equal(@"C:\NTLike\Mount\Install\Windows\Panther", WinPath.InImage(@"C:\NTLike\Mount\Install", @"\Windows/Panther"));

    [Theory]
    [InlineData(@"C:\a\b.wim", "b.wim")]
    [InlineData(@"C:\a\b\", "b")]
    [InlineData(@"C:\", "")]
    [InlineData("install.esd", "install.esd")]
    public void GetFileName(string input, string expected) => Assert.Equal(expected, WinPath.GetFileName(input));

    [Theory]
    [InlineData(@"C:\a\install.ESD", ".ESD")]
    [InlineData(@"C:\a.b\file", "")]
    [InlineData("noext.", "")]
    public void GetExtension(string input, string expected) => Assert.Equal(expected, WinPath.GetExtension(input));

    [Theory]
    [InlineData(@"C:\a\b.wim", ".esd", @"C:\a\b.esd")]
    [InlineData(@"C:\a\b.wim", "swm", @"C:\a\b.swm")]
    [InlineData(@"C:\a\b.wim", null, @"C:\a\b")]
    public void ChangeExtension(string input, string? extension, string expected) =>
        Assert.Equal(expected, WinPath.ChangeExtension(input, extension));

    [Theory]
    [InlineData(@"C:\a\b.wim", @"C:\a")]
    [InlineData(@"C:\a", @"C:\")]
    [InlineData(@"\\srv\share\x", @"\\srv\share")]
    [InlineData(@"\\srv\share", null)]
    [InlineData("file.txt", null)]
    public void GetDirectoryName(string input, string? expected) => Assert.Equal(expected, WinPath.GetDirectoryName(input));

    [Theory]
    [InlineData(@"C:\NTLike\Mount\x", @"C:\ntlike\", true)]
    [InlineData(@"C:\NTLike", @"C:\NTLike", true)]
    [InlineData(@"C:\NTLikeX", @"C:\NTLike", false)]
    [InlineData(@"D:\NTLike\x", @"C:\NTLike", false)]
    public void IsUnder(string path, string root, bool expected) => Assert.Equal(expected, WinPath.IsUnder(path, root));

    /// <summary>Mêmes règles que Windows : points et espaces finaux retirés, sauf derrière \\?\ ; un seul point retiré d'un dossier.</summary>
    [Theory]
    [InlineData(@"D:\ISO\win.iso.", @"D:\ISO\win.iso")]
    [InlineData(@"D:\ISO\win.iso. . ", @"D:\ISO\win.iso")]
    [InlineData(@"D:\ISO.\win.iso", @"D:\ISO\win.iso")]
    [InlineData(@"D:\ISO..\win.iso", @"D:\ISO..\win.iso")]
    [InlineData(@"D:\ISO \win.iso", @"D:\ISO \win.iso")]
    [InlineData(@"D:\ISO \", @"D:\ISO ")]
    [InlineData(@"D:\a\...", @"D:\a")]
    [InlineData(@"\\nas\images\win.iso .", @"\\nas\images\win.iso")]
    [InlineData(@"\\?\D:\ISO\win.iso.", @"D:\ISO\win.iso.")]
    [InlineData(@"\\.\D:\ISO\.\win.iso.", @"D:\ISO\win.iso")]
    [InlineData(@"//./D:/ISO/win.iso", @"D:\ISO\win.iso")]
    [InlineData(@"\\.\UNC\nas\images\win.iso", @"\\nas\images\win.iso")]
    [InlineData(@"\\?\Volume{x}\win.iso", @"\\?\Volume{x}\win.iso")]
    [InlineData("/images/t/../x.iso.", @"\images\x.iso.")]
    public void ComparisonPath(string input, string expected) => Assert.Equal(expected, WinPath.ComparisonPath(input));

    [Fact]
    public void EqualsPath_IgnoresCaseSeparatorsAndTrailingBackslash() =>
        Assert.True(WinPath.EqualsPath(@"C:\a\", "c:/A"));

    [Theory]
    [InlineData(@"C:\x", true)]
    [InlineData(@"\x", true)]
    [InlineData(@"\\srv\s", true)]
    [InlineData(@"x\y", false)]
    [InlineData("", false)]
    public void IsRooted(string input, bool expected) => Assert.Equal(expected, WinPath.IsRooted(input));
}
