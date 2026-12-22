using Ntlike.Core.Components;
using Ntlike.Core.Utilities;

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
    [InlineData(@"Windows\*\cmd.exe")]
    [InlineData(@"Windows\WinSxS\*")]
    [InlineData(@"bootmgr")]
    public void Warns_AboutCriticalPaths(string input)
    {
        var check = ImagePathGuard.Check(input);

        Assert.Equal(ImagePathVerdict.Critical, check.Verdict);
        Assert.True(check.IsAllowed);
        Assert.NotNull(check.RelativePath);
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
    [InlineData(@"\")]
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

    [Theory]
    [InlineData(@"Users\All Users", "ProgramData")]
    [InlineData(@"\users\ALL USERS\Microsoft\Windows\Start Menu\Programs\Contoso.lnk", @"ProgramData\Microsoft\Windows\Start Menu\Programs\Contoso.lnk")]
    [InlineData(@"Users\All Users\Contoso\*.tmp", @"ProgramData\Contoso\*.tmp")]
    [InlineData(@"Users\Default User\Contoso", @"Users\Default\Contoso")]
    [InlineData(@"Documents and Settings\Default User\My Documents\My Music\a.mp3", @"Users\Default\Music\a.mp3")]
    [InlineData(@"ProgramData\Application Data\Application Data\Contoso", @"ProgramData\Contoso")]
    [InlineData(@"ProgramData\Start Menu\Programs\Contoso", @"ProgramData\Microsoft\Windows\Start Menu\Programs\Contoso")]
    [InlineData(@"Users\Default\Local Settings\Temp", @"Users\Default\AppData\Local\Temp")]
    [InlineData(@"Users\Default\AppData\Local\Application Data\Contoso", @"Users\Default\AppData\Local\Contoso")]
    [InlineData(@"Users\Public\Documents\My Pictures", @"Users\Public\Pictures")]
    [InlineData(@"Programmes\Contoso", @"Program Files\Contoso")]
    [InlineData(@"ProgramData\Bureau\*.lnk", @"Users\Public\Desktop\*.lnk")]
    [InlineData(@"Users\Default\Menu Démarrer\Programs", @"Users\Default\AppData\Roaming\Microsoft\Windows\Start Menu\Programs")]
    public void Refuses_CompatibilityLinksAndNamesTheRealPath(string input, string realPath)
    {
        // Jonctions de Windows (Documents and Settings, All Users…) : leur cible est un chemin absolu (C:\ProgramData…), qui
        // peut être un dossier de l'ordinateur qui construit l'image.
        var check = ImagePathGuard.Check(input);

        Assert.Equal(ImagePathVerdict.Invalid, check.Verdict);
        Assert.Null(check.RelativePath);
        Assert.Contains("lien de compatibilité de Windows", check.Problem, StringComparison.Ordinal);
        Assert.EndsWith($"« {realPath} »", check.Problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"ProgramData\Contoso")]
    [InlineData(@"ProgramData\Desktop Tools")]
    [InlineData(@"Users\Public\Desktop\*.lnk")]
    [InlineData(@"Users\Public\Documents\*")]
    [InlineData(@"Users\Default\AppData\Local\Temp")]
    [InlineData(@"Users\All Users.old")]
    public void Allows_RealFoldersNextToCompatibilityLinks(string input)
    {
        var check = ImagePathGuard.Check(input);

        Assert.True(check.IsAllowed, check.Problem);
        Assert.Equal(input, check.RelativePath);
    }

    [Fact]
    public void CompatibilityLinks_LeadToRealPaths()
    {
        Assert.All(ImagePathGuard.CompatibilityLinks, link =>
        {
            Assert.DoesNotContain(ImagePathGuard.CompatibilityLinks.Keys, l => WinPath.IsUnder(link.Value, l));
            Assert.False(link.Key.StartsWith('\\') || link.Key.EndsWith('\\') || link.Value.StartsWith('\\') || link.Value.EndsWith('\\'));
        });
    }

    [Fact]
    public void Null_IsInvalid() => Assert.Equal(ImagePathVerdict.Invalid, ImagePathGuard.Check(null).Verdict);

    [Fact]
    public void HasWildcard_AtAnyLevel()
    {
        Assert.True(ImagePathGuard.Check(@"Windows\Web\Screen\img10?.jpg").HasWildcard);
        Assert.True(ImagePathGuard.Check(@"Users\*\AppData\Local\Temp").HasWildcard);
        Assert.False(ImagePathGuard.Check(@"Windows\Web\Screen\img100.jpg").HasWildcard);
    }

    [Fact]
    public void KeptPath_IsNeverReported()
    {
        var check = ImagePathGuard.Check(@"!Windows\System32");

        Assert.True(check.IsKept);
        Assert.True(check.IsAllowed);
        Assert.Equal(@"Windows\System32", check.RelativePath);
        Assert.Empty(RemovalAdvice.ForPaths([@"!Windows\System32"], "components.removePaths"));
    }
}
