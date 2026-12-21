using Ntlike.Core.Components;

namespace Ntlike.Core.Tests.Components;

public class ImagePathGuardTests
{
    [Theory]
    [InlineData(@"Windows\System32\OneDriveSetup.exe", @"Windows\System32\OneDriveSetup.exe")]
    [InlineData(@"\Windows\SysWOW64\OneDriveSetup.exe", @"Windows\SysWOW64\OneDriveSetup.exe")]
    [InlineData("Windows/Web/Wallpaper/Theme1", @"Windows\Web\Wallpaper\Theme1")]
    [InlineData(@"Program Files (x86)\Contoso", @"Program Files (x86)\Contoso")]
    [InlineData(@"Windows\System32\*.tmp", @"Windows\System32\*.tmp")]
    public void Allows_TargetedPaths(string input, string expected)
    {
        var check = ImagePathGuard.Check(input);

        Assert.True(check.IsAllowed, check.Problem);
        Assert.Equal(expected, check.RelativePath);
    }

    [Theory]
    [InlineData(@"Windows")]
    [InlineData(@"Windows\System32")]
    [InlineData(@"windows\system32\")]
    [InlineData(@"Windows\WinSxS\Backup")]
    [InlineData(@"Windows\System32\config\SOFTWARE")]
    [InlineData(@"Windows\System32\DriverStore\FileRepository")]
    [InlineData(@"Windows\explorer.exe")]
    [InlineData(@"Windows\System32\ntoskrnl.exe")]
    [InlineData(@"Users\Default\NTUSER.DAT")]
    [InlineData(@"Program Files")]
    [InlineData(@"Windows\Setup\Scripts")]
    [InlineData(@"Windows\System*")]
    [InlineData(@"Win*")]
    [InlineData(@"*")]
    [InlineData(@"Windows\WinSxS\*")]
    [InlineData(@"bootmgr")]
    public void Refuses_CriticalPaths(string input)
    {
        var check = ImagePathGuard.Check(input);

        Assert.Equal(ImagePathVerdict.Critical, check.Verdict);
        Assert.False(string.IsNullOrWhiteSpace(check.Problem));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"C:\Windows\Temp")]
    [InlineData(@"\\server\share\file")]
    [InlineData(@"Windows\..\Users")]
    [InlineData(@"Windows\.\Temp")]
    [InlineData(@"{mount}\Windows\Temp")]
    [InlineData(@"Windows\*\Temp")]
    [InlineData(@"Windows\Temp\file.txt.")]
    [InlineData(@"Windows\Temp\ file")]
    [InlineData(@"Windows\Temp\CON")]
    [InlineData(@"PROGRA~1\Contoso")]
    [InlineData("Windows\\Temp\\a|b")]
    public void Refuses_InvalidPaths(string input)
    {
        var check = ImagePathGuard.Check(input);

        Assert.Equal(ImagePathVerdict.Invalid, check.Verdict);
        Assert.Null(check.RelativePath);
    }

    [Fact]
    public void Null_IsInvalid() => Assert.Equal(ImagePathVerdict.Invalid, ImagePathGuard.Check(null).Verdict);

    [Fact]
    public void HasWildcard_OnlyForTheLastSegment()
    {
        Assert.True(ImagePathGuard.Check(@"Windows\Web\Screen\img10?.jpg").HasWildcard);
        Assert.False(ImagePathGuard.Check(@"Windows\Web\Screen\img100.jpg").HasWildcard);
    }
}
