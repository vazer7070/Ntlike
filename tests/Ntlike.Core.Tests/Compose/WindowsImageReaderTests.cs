using Ntlike.Core.Compose;
using Ntlike.Core.Conversion;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Tests.Downloads;
using Ntlike.Core.Tests.Inventory;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Compose;

/// <summary>Éditions et mises à jour lues dans une image, sans DISM ni montage.</summary>
public sealed class WindowsImageReaderTests : IDisposable
{
    internal const string Cumulative = "Package_for_RollupFix~31bf3856ad364e35~amd64~~";
    private readonly DownloadSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    /// <summary>Fichiers d'une édition qui a ces paquets installés.</summary>
    internal static (string Path, byte[] Content)[] Edition(params string[] identities)
    {
        var hive = new HiveBuilder();
        var packages = hive.Key(@"Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages");
        foreach (var identity in identities)
        {
            packages.Key(identity).Set("CurrentState", 0x70u);
        }

        return
        [
            ("Windows/System32/config/SOFTWARE", hive.Build()),
            ("Windows/System32/notepad.exe", "MZ"u8.ToArray()),
            .. identities.Select(i => ($"Windows/servicing/Packages/{i}.mum", "<assembly/>"u8.ToArray())),
        ];
    }

    private static TestWim Sample() => new TestWim()
        .Image("Core", "26200.8000", Edition(Cumulative + "26200.8000.1.5"))
        .Image("Professional", "26200.8000",
        [
            .. Edition(Cumulative + "26200.8037.1.5"),
            ("Windows/System32/Recovery/Winre.wim", new TestWim().Image("WindowsPE", "26200.1", Edition("Package_for_SafeOSDU~31bf3856ad364e35~amd64~~26200.7900.1.1")).ToArray()),
        ]);

    [Fact]
    public void Editions_have_the_name_that_dism_shows()
    {
        var path = _sandbox.At("traduite.wim");
        File.WriteAllBytes(path, TestWim.CreateTranslated(("Windows 11 Pro", "Windows 11 Professionnel", "Professional"), ("Atelier", string.Empty, "Enterprise")));

        Assert.Equal(["Windows 11 Professionnel", "Atelier"], WindowsImageReader.ReadEditions(path).Select(e => e.Name));
        Assert.Equal(["Windows 11 Professionnel", "Atelier"], WimEditions.Read(path)!.Select(e => e.Name));

        // Une conversion écrit les deux : elle les garde séparés.
        Assert.Equal(["Windows 11 Pro", "Atelier"], ConversionSourceReader.Read(path).Images.Select(e => e.Info.Name));
    }

    [Theory]
    [InlineData("wim")]
    [InlineData("folder")]
    [InlineData("iso")]
    public async Task Editions_and_updates_are_read_from_the_image_itself(string kind)
    {
        var path = kind switch
        {
            "wim" => Sample().Save(_sandbox.At("install.wim")),
            "folder" => Path.GetDirectoryName(Path.GetDirectoryName(Sample().Save(_sandbox.At("media/sources/install.wim"))))!,
            _ => new TestIso("CCCOMA").File("sources/install.wim", Sample().ToArray()).File("setup.exe", "x").Save(_sandbox.At("windows.iso")),
        };

        var editions = WindowsImageReader.ReadEditions(path);
        Assert.Equal([(1, "Core", 26200, 8000), (2, "Professional", 26200, 8000)], editions.Select(e => (e.Index, e.EditionId!, e.Build!.Value, e.ServicePackBuild!.Value)));
        Assert.All(editions, e => Assert.Equal((ImageArchitecture.Amd64, "fr-FR"), (e.Architecture, Assert.Single(e.Languages))));

        var work = _sandbox.At("lecture");
        var updates = await WindowsImageReader.ReadUpdatesAsync(path, 2, work, new OfflineImageInventory(new PhysicalFileSystem()));
        Assert.Null(updates!.Edition.Error);
        Assert.Equal(8037, updates.Edition.Revision);
        Assert.Contains("26200.7900.1.1", Assert.Single(updates.Recovery!.Updates).Identity, StringComparison.Ordinal);
        Assert.False(Directory.Exists(work));
    }

    [Fact]
    public void Another_file_is_refused()
    {
        File.WriteAllText(_sandbox.At("a.wim"), new string('x', 500));
        Assert.Throws<ConversionSourceException>(() => WindowsImageReader.ReadEditions(_sandbox.At("a.wim")));
        new TestIso("Debian").File("live/filesystem.squashfs", "x").Save(_sandbox.At("a.iso"));
        Assert.Throws<ConversionSourceException>(() => WindowsImageReader.ReadEditions(_sandbox.At("a.iso")));
        Assert.Throws<ConversionSourceException>(() => WindowsImageReader.ReadEditions(_sandbox.At("absent.iso")));
        File.WriteAllBytes(_sandbox.At("a.vhdx"), [.. "vhdxfile"u8, .. new byte[1024]]);
        Assert.Throws<ConversionSourceException>(() => WindowsImageReader.ReadEditions(_sandbox.At("a.vhdx")));
    }
}
