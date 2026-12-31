using System.Text;
using Ntlike.Core.Linux.Images.FileSystems;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.SecureBoot.Sources;
using Ntlike.Tests.Shared;
using MemorySource = Ntlike.Core.Tests.Linux.Images.ImageFileSystemTests.MemorySource;

namespace Ntlike.Core.Tests.SecureBoot;

public sealed class BootAuditorTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ntlike-sb-").FullName;

    private static readonly byte[] Boot2011 = new TestBootFile().SecurityVersion(5, 0).SignedBy(TestBoot.Windows2011).ToArray();

    private static readonly byte[] Boot2023 = new TestBootFile().SecurityVersion(7, 0).SignedBy(TestBoot.Windows2023).ToArray();

    public void Dispose() => TestFolder.Delete(_folder);

    private static BootAuditor Auditor => new(TestBoot.Reader());

    private static string Table(BootAudit audit) =>
        string.Join('\n', audit.Rows.Select(r => $"{r.Place}|{r.Names}|{r.File.SignedBy}|{r.File.Level}|{(r.IsEntry ? "entrée" : r.Shim)}|{string.Concat(r.Results.Select(x => x.Starts ? 'o' : 'n'))}"));

    [Fact]
    public void Key_with_two_chains_and_a_linux_loader()
    {
        Write("efi/boot/bootx64.efi", Boot2011);
        Write("efi/boot/bootaa64.efi", new TestBootFile { Machine = 0xAA64 }.SignedBy(TestBoot.Windows2023).ToArray());
        Write("linux/shimx64.efi", new TestBootFile().Sbat(("shim", 4)).Vendor(TestBoot.Site.Certificate).SignedBy(TestBoot.Uefi2023).ToArray());
        Write("linux/grubx64.efi", new TestBootFile().Sbat(("grub", 5)).SignedBy(TestBoot.Site).ToArray());
        Write("linux/grub.cfg", "menu"u8.ToArray());
        Write("casper/vmlinuz", new TestBootFile().SignedBy(TestBoot.Site).ToArray());
        Write("casper/vmlinuz.txt", "texte"u8.ToArray());

        var audit = Auditor.ReadPath(_folder);

        Assert.Equal(
            """
            casper|vmlinuz|Site Contoso||shimx64.efi|noo
            efi/boot|bootaa64.efi|Windows UEFI CA 2023||entrée|noo
            efi/boot|bootx64.efi|Windows Production PCA 2011|SVN 5.0|entrée|oon
            linux|shimx64.efi|Microsoft UEFI CA 2023|shim 4|entrée|noo
            linux|grubx64.efi|Site Contoso|grub 5|shimx64.efi|noo
            """.ReplaceLineEndings("\n"), Table(audit));
        Assert.Equal(["bootaa64.efi", "shimx64.efi"], audit.Blocked(audit.Families[0]).Select(r => r.Names));
        Assert.Equal(["bootx64.efi"], audit.Blocked(audit.Families[2]).Select(r => r.Names));
    }

    [Fact]
    public void Windows_folder_shows_only_its_boot_files()
    {
        Write("Windows/System32/notepad.efi", Boot2011);
        Write("Windows/Boot/EFI/bootmgfw.efi", Boot2011);
        Write("Windows/Boot/EFI/bootmgr.efi", Boot2011);
        Write("Windows/Boot/EFI/memtest.efi", Boot2011);
        Write("Windows/Boot/EFI_EX/bootmgfw_EX.efi", Boot2023);

        var audit = Auditor.ReadPath(_folder);

        Assert.Equal(
            """
            Windows/Boot/EFI|bootmgfw.efi, bootmgr.efi|Windows Production PCA 2011|SVN 5.0||oon
            Windows/Boot/EFI_EX|bootmgfw_EX.efi|Windows UEFI CA 2023|SVN 7.0||noo
            """.ReplaceLineEndings("\n"), Table(audit));
        Assert.All(audit.Families, f => Assert.Empty(audit.Blocked(f)));
    }

    [Theory]
    [InlineData(1 << 20)]
    [InlineData(2048)]
    public void Windows_iso_is_read_in_udf(int extentSize)
    {
        var path = new TestUdf { ExtentSize = extentSize }
            .File("efi/boot/bootx64.efi", Boot2023)
            .File("bootmgr.efi", Boot2023)
            .File("démarré/été.txt", Encoding.UTF8.GetBytes("texte"))
            .File("sources/boot.wim", File.ReadAllBytes(Sample("nested.wim")))
            .File("sources/install.esd", [.. "MSWIM\0\0\0"u8, .. new byte[8], 2, 0, 8, 0, .. new byte[300]])
            .Save(Path.Combine(_folder, "win.iso"));

        var audit = Auditor.ReadPath(path);

        Assert.Equal(
            """
            bootmgr.efi|bootmgr.efi|Windows UEFI CA 2023|SVN 7.0||noo
            efi/boot|bootx64.efi|Windows UEFI CA 2023|SVN 7.0|entrée|noo
            boot.wim #1-2 · WinRE · Windows/Boot/EFI|bootmgfw.efi|non signé|||nnn
            boot.wim #2 · Windows/Boot/EFI|bootmgfw.efi|non signé|||nnn
            """.ReplaceLineEndings("\n").Replace("bootmgr.efi|bootmgr", "|bootmgr", StringComparison.Ordinal), Table(audit));
        Assert.StartsWith("install.esd : ", Assert.Single(audit.Problems), StringComparison.Ordinal);
    }

    /// <summary>
    /// Une ISO amorçable qui n'a que l'UDF garde pour El Torito des descripteurs ISO 9660 sans arborescence, ou aucun : elle se lit, et l'image
    /// que le micrologiciel démarre aussi.
    /// </summary>
    [Theory]
    [InlineData("racine vide")]
    [InlineData("sans descripteur primaire")]
    [InlineData("sans ISO 9660")]
    public void Bootable_udf_iso_is_read_without_an_iso9660_tree(string layout)
    {
        var image = new TestUdf().File("efi/boot/bootx64.efi", Boot2023).File("bootmgr.efi", Boot2023).ToBootableArray(TestFat.Image("bootx64.efi", Boot2011));
        var primary = image.AsSpan(16 * 2048, 2048);
        switch (layout)
        {
            case "racine vide":
                primary.Slice(158, 16).Clear();
                break;
            case "sans descripteur primaire":
                primary[0] = 3;
                break;
            default:
                primary.Clear();
                "BEA01"u8.CopyTo(primary[1..]);
                break;
        }

        Write("win.iso", image);

        var audit = Auditor.ReadPath(Path.Combine(_folder, "win.iso"));

        Assert.Equal(
            """
            El Torito · EFI/BOOT|BOOTX64.EFI|Windows Production PCA 2011|SVN 5.0|entrée|oon
            |bootmgr.efi|Windows UEFI CA 2023|SVN 7.0||noo
            efi/boot|bootx64.efi|Windows UEFI CA 2023|SVN 7.0|entrée|noo
            """.ReplaceLineEndings("\n"), Table(audit));
        Assert.Empty(audit.Problems);
    }

    [Fact]
    public void Media_folder_keeps_the_images_of_its_iso_aside()
    {
        Write("efi/boot/bootx64.efi", Boot2023);
        Write("efi/microsoft/boot/efisys.bin", TestFat.Image("bootx64.efi", Boot2011));

        var audit = Auditor.ReadPath(_folder);

        Assert.Equal(
            """
            efi/boot|bootx64.efi|Windows UEFI CA 2023|SVN 7.0|entrée|noo
            efisys.bin · EFI/BOOT|BOOTX64.EFI|Windows Production PCA 2011|SVN 5.0||oon
            """.ReplaceLineEndings("\n"), Table(audit));
        Assert.Empty(audit.Blocked(audit.Families[2]));

        // Désignée seule, l'image est ce que le micrologiciel ouvre.
        Assert.Single(Auditor.ReadPath(Path.Combine(_folder, "efi", "microsoft", "boot", "efisys.bin")).Blocked(audit.Families[2]));
    }

    [Fact]
    public void Disc_image_is_judged_by_the_version_asked_of_cdboot()
    {
        var loader = new TestBootFile().SecurityVersion(3, 0).SignedBy(TestBoot.Windows2023).ToArray();
        Write("efisys.bin", TestFat.Image("bootx64.efi", loader));
        Write("cle.img", TestFat.Image("bootx64.efi", loader));
        var pc = FirmwareTrust.Both with
        {
            MinimumVersions = [new(BootManagerKind.BootManager, new SecurityVersion(7, 0)), new(BootManagerKind.Media, new SecurityVersion(3, 0))],
        };
        var auditor = new BootAuditor(TestBoot.Reader(), [pc]);

        Assert.True(auditor.ReadPath(Path.Combine(_folder, "efisys.bin")).Rows[0].Results[0].Starts);
        Assert.Equal("SVN 3.0, minimum 7.0", auditor.ReadPath(Path.Combine(_folder, "cle.img")).Rows[0].Results[0].Reason);
    }

    [Fact]
    public void Udf_names_and_contents_are_exact()
    {
        var content = new byte[70_000];
        new Random(1).NextBytes(content);
        var image = UdfImage.Open(new MemorySource(new TestUdf { ExtentSize = 4096 }.File("a/ü/données.bin", content).File("a/vide", []).File("Ж.txt", [1]).ToArray()))!;

        var files = image.Files().ToDictionary(f => f.Path, f => f.Open().Read(0, (int)f.Size));

        Assert.Equal(["a/vide", "a/ü/données.bin", "Ж.txt"], files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(content, files["a/ü/données.bin"]);
        Assert.Null(UdfImage.Open(new MemorySource(new byte[1 << 20])));
    }

    [Fact]
    public void Fat_image_is_read_with_its_long_names()
    {
        using var source = new FileSource(Sample("fat12.img"));
        var files = FatImage.Open(source)!.Files().ToList();

        Assert.Equal(["EFI/Boot/bootx64.efi", "EFI/Boot/nom-assez-long-x64.efi"], files.Select(f => f.Path).Order(StringComparer.Ordinal), StringComparer.OrdinalIgnoreCase);
        Assert.All(files, f => Assert.Equal(Enumerable.Repeat((byte)'A', 2500), f.Read()));
        Assert.Null(FatImage.Open(new MemorySource(new byte[4096])));
    }

    [Fact]
    public void Single_file_is_judged_as_the_first_loader()
    {
        var path = Path.Combine(_folder, "ipxe.efi");
        File.WriteAllBytes(path, new TestBootFile().ToArray());

        var audit = Auditor.ReadPath(path);

        Assert.Equal("|ipxe.efi|non signé||entrée|nnn", Table(audit));
        File.WriteAllText(path, "texte");
        Assert.Throws<IOException>(() => Auditor.ReadPath(path));
        Assert.Throws<FileNotFoundException>(() => Auditor.ReadPath(Path.Combine(_folder, "absent")));
    }

    [Fact]
    public void Split_image_is_said_once()
    {
        Write("efi/boot/bootx64.efi", Boot2023);
        Write("sources/win11.swm", Part(1));
        Write("sources/win112.swm", Part(2));
        var iso = new TestUdf().File("efi/boot/bootx64.efi", Boot2023).File("sources/install.swm", Part(1)).File("sources/install2.swm", Part(2)).Save(Path.Combine(_folder, "win.udf"));

        Assert.Equal("win11.swm : Image en plusieurs parties (SWM) : non lue.", Assert.Single(Auditor.ReadPath(_folder).Problems));
        Assert.Equal("install.swm : Image en plusieurs parties (SWM) : non lue.", Assert.Single(Auditor.ReadPath(iso).Problems));

        static byte[] Part(byte number)
        {
            var content = new byte[300];
            "MSWIM"u8.CopyTo(content);
            content[40] = number;
            content[42] = 2;
            return content;
        }
    }

    [Fact]
    public void Network_folder_without_a_known_name_is_judged_all_the_same()
    {
        Write("snponly.efi", new TestBootFile().Sbat(("ipxe", 1)).ToArray());
        Write("arm64/ipxe.efi", new TestBootFile { Machine = 0xAA64 }.ToArray());

        var audit = Auditor.ReadPath(_folder);
        Assert.All(audit.Families, f => Assert.Equal(["ipxe.efi", "snponly.efi"], audit.Blocked(f).Select(r => r.Names).Order()));
        Assert.Single(Auditor.ReadPath(Path.Combine(_folder, "snponly.efi")).Blocked(audit.Families[1]));

        // À côté d'un shim, ces fichiers non signés ne servent qu'aux PC sans Secure Boot.
        Write("secureboot/shimx64.efi", new TestBootFile().Sbat(("shim", 4)).Vendor(TestBoot.Site.Certificate).SignedBy(TestBoot.Uefi2011, TestBoot.Uefi2023).ToArray());
        audit = Auditor.ReadPath(_folder);
        Assert.All(audit.Families, f => Assert.Empty(audit.Blocked(f)));
    }

    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", "SecureBoot", name);

    private void Write(string path, byte[] content)
    {
        var full = Path.Combine(_folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content);
    }
}
