using Ntlike.Core.Files;

namespace Ntlike.Core.Tests.Files;

public class ImageDestinationsTests
{
    private const string Mount = @"C:\NTLike\Mount\Install";

    [Theory]
    [InlineData(@"Windows\Web", @"Windows\Web")]
    [InlineData(@"\Windows\Web\", @"Windows\Web")]
    [InlineData("Windows/Web//Wallpaper", @"Windows\Web\Wallpaper")]
    [InlineData(@".\Windows\.\Web", @"Windows\Web")]
    [InlineData(@"Windows\Temp\..\Web", @"Windows\Web")]
    [InlineData(@"  Program Files\Outils  ", @"Program Files\Outils")]
    [InlineData(@"C:\NTLike\Mount\Install\Windows\Web", @"Windows\Web")]
    [InlineData(@"c:\ntlike\mount\install\Users\Public", @"Users\Public")]
    public void Destinations_are_normalized_relative_to_the_image_root(string destination, string expected)
    {
        Assert.Equal(expected, ImageDestinations.TryNormalize(destination, Mount, out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData(null, "destination vide")]
    [InlineData("   ", "destination vide")]
    [InlineData(@"..", "sort de la racine")]
    [InlineData(@"Windows\..\..", "sort de la racine")]
    [InlineData(@"C:\Windows", "hors de l'image montée")]
    [InlineData(@"C:\NTLike\Mount\Installation\x", "hors de l'image montée")]
    [InlineData(@"C:", "hors de l'image montée")]
    [InlineData(@"\\serveur\partage", "chemin réseau")]
    [InlineData(@"C:\NTLike\Mount\Install", "la racine de l'image")]
    [InlineData(@"\", "la racine de l'image")]
    [InlineData(@"Windows\a<b", "invalide")]
    [InlineData(@"Windows\a|b", "invalide")]
    [InlineData("Windows\\a\tb", "invalide")]
    [InlineData(@"Windows\fin \x", "point ou l'espace final")]
    public void Invalid_destinations_are_explained(string? destination, string reason)
    {
        Assert.Null(ImageDestinations.TryNormalize(destination, Mount, out var error));
        Assert.NotNull(error);
        Assert.Contains(reason, error);
    }

    [Fact]
    public void Absolute_destinations_are_refused_without_a_mount_directory()
    {
        Assert.Null(ImageDestinations.TryNormalize(@"C:\NTLike\Mount\Install\Windows", null, out var error));
        Assert.Contains("hors de l'image montée", error);
    }

    [Theory]
    [InlineData(@"Windows\System32\config", true)]
    [InlineData(@"Windows\System32\config\SYSTEM", true)]
    [InlineData(@"WINDOWS\SYSTEM32\CONFIG\systemprofile", true)]
    [InlineData(@"Windows\WinSxS\Manifests\x.manifest", true)]
    [InlineData(@"Windows\System32\CatRoot2", true)]
    [InlineData(@"Windows\Boot", true)]
    [InlineData(@"Windows\System32\hal.dll", true)]
    [InlineData(@"Windows\System32\ntdll.dll", true)]
    [InlineData(@"Windows\System32\winload.exe", true)]
    [InlineData(@"Users\Default\NTUSER.DAT", true)]
    [InlineData(@"Windows\System32", false)]
    [InlineData(@"Windows\System32\configuration", false)]
    [InlineData(@"Windows\BootStrap", false)]
    [InlineData(@"Users\Default\NTUSER.DAT.LOG1", false)]
    [InlineData(@"Windows\Web\Wallpaper", false)]
    public void Critical_locations_are_detected(string path, bool critical)
    {
        Assert.Equal(critical, ImageDestinations.IsCritical(path));
    }

    [Theory]
    [InlineData(@"Windows", true)]
    [InlineData(@"Windows\System32", true)]
    [InlineData(@"Users", true)]
    [InlineData(@"Users\Default", true)]
    [InlineData(@"Windows\System32\config", false)]
    [InlineData(@"Windows\Web", false)]
    [InlineData(@"Program Files", false)]
    public void Folders_containing_critical_locations_are_detected(string path, bool contains)
    {
        Assert.Equal(contains, ImageDestinations.ContainsCritical(path));
    }

    [Theory]
    [InlineData(@"Windows\Setup\Scripts\SetupComplete.cmd", true)]
    [InlineData(@"windows\setup\scripts\setupcomplete.cmd", true)]
    [InlineData(@"Windows\Setup\NTLike", true)]
    [InlineData(@"Windows\Setup\NTLike\Payload\x.ps1", true)]
    [InlineData(@"Windows\Panther\unattend.xml", true)]
    [InlineData(@"Windows\Setup\Scripts", false)]
    [InlineData(@"Windows\Setup\Scripts\autre.cmd", false)]
    [InlineData(@"Windows\Panther", false)]
    public void Managed_locations_are_detected(string path, bool managed)
    {
        Assert.Equal(managed, ImageDestinations.IsManaged(path));
    }

    [Fact]
    public void Location_lists_are_relative_windows_paths()
    {
        var all = ImageDestinations.CriticalDirectories.Concat(ImageDestinations.CriticalFiles).Concat(ImageDestinations.ManagedLocations).ToList();

        Assert.All(all, p =>
        {
            Assert.DoesNotContain('/', p);
            Assert.False(p.StartsWith('\\'));
            Assert.DoesNotContain(':', p);
            Assert.Equal(p, ImageDestinations.TryNormalize(p, Mount, out _));
        });
    }
}
