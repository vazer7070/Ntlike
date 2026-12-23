using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Images.Disks;
using Ntlike.Core.Linux.Images.FileSystems;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Images;

/// <summary>
/// Systèmes de fichiers et disques lus sans montage. Les images de <c>TestData/Linux/images</c> viennent des outils officiels (squashfs-tools 4.6,
/// erofs-utils, e2fsprogs, qemu-img), toutes à partir du même contenu, dont la liste et les empreintes ont été relevées par le noyau Linux.
/// </summary>
public sealed class ImageFileSystemTests
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "TestData", "Linux", "images");

    public static TheoryData<string> Images => [.. Directory.GetFiles(Data).Select(f => Path.GetFileName(f)[..^3]).Where(f => !f.StartsWith("disk-", StringComparison.Ordinal))];

    public static TheoryData<string, DiskFormat> Disks => new()
    {
        { "a.qcow2", DiskFormat.Qcow2 }, { "c.qcow2", DiskFormat.Qcow2 }, { "z.qcow2", DiskFormat.Qcow2 }, { "v2.qcow2", DiskFormat.Qcow2 },
        { "a.vhdx", DiskFormat.Vhdx }, { "a.vhd", DiskFormat.Vhd }, { "f.vhd", DiskFormat.Vhd },
        { "a.vmdk", DiskFormat.Vmdk }, { "s.vmdk", DiskFormat.Vmdk }, { "a.vdi", DiskFormat.Vdi },
    };

    [Theory]
    [MemberData(nameof(Images))]
    public void Every_format_gives_the_same_system(string name)
    {
        using var root = Open(Load(name));
        CheckContent(root, isOverlay: !name.StartsWith("ext", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Disks))]
    public void Every_disk_format_gives_the_same_disk(string name, DiskFormat format)
    {
        var file = new MemorySource(Load("disk-" + name));
        Assert.Equal(format, VirtualDisk.FormatOf(file));
        using var disk = VirtualDisk.Open(file);
        using var stream = disk.OpenRead();
        Assert.Equal("2de731a99e7bbb605b31be05e4a227bc03eda85becb0224da63c2b81f6d58d35", Convert.ToHexStringLower(SHA256.HashData(stream)));

        var partitions = PartitionTable.Read(disk);
        Assert.Equal([("EFI", true), ("racine", false)], partitions.Select(p => (p.Name!, p.IsEfiSystem)));
        using var root = LayerOpener.Open([new LinuxLayer("racine", 0, 0)], _ => disk.Slice(partitions[1].Offset, partitions[1].Length));
        CheckContent(root, isOverlay: false);
    }

    [Fact]
    public void Logical_partitions_are_listed()
    {
        var partitions = PartitionTable.Read(new MemorySource(Load("disk-mbr.raw")));
        Assert.Equal([(1, 1L, (byte?)0x83), (2, 2L, (byte?)5), (5, 3L, (byte?)0x83)], partitions.Select(p => (p.Number, p.Offset >> 20, p.MbrType)));
    }

    [Fact]
    public void Layers_are_merged_like_overlayfs()
    {
        var low = new FakeLinuxRoot().File("/etc/a", "bas").File("/etc/b", "bas").File("/usr/share/doc/lisez-moi").File("/opt/x/y").Link("/bin", "usr/bin").File("/usr/bin/sh", "sh");
        var high = new FakeLinuxRoot().File("/etc/a", "haut").File("/opt/x", "un fichier à la place d'un dossier").File("/etc/c", "haut").Directory("/usr/share");
        using var root = Open(TestSquashFs.Write(low), TestSquashFs.Write(high, "/etc/b", "/usr/share/doc"));

        Assert.Equal("haut", root.ReadText("/etc/a"));
        Assert.Equal(["a", "c"], root.List("/etc").Select(e => e.Name));
        Assert.Null(root.Find("/etc/b"));
        Assert.Null(root.Find("/usr/share/doc/lisez-moi"));
        Assert.Empty(root.List("/usr/share"));
        Assert.Equal(LinuxEntryType.File, root.Find("/opt/x")!.Type);
        Assert.Null(root.Find("/opt/x/y"));
        Assert.Equal("sh", root.ReadText("/bin/sh"));
        Assert.Throws<FileNotFoundException>(() => root.OpenRead("/etc/b"));
    }

    [Fact]
    public void A_layer_can_remove_more_files_than_it_has()
    {
        // Couche d'une langue du bureau Ubuntu : des milliers de marques, liées entre elles.
        var names = Enumerable.Range(0, 1000).Select(i => $"/usr/share/liste/{i:D4}").ToArray();
        var low = names.Aggregate(new FakeLinuxRoot().File("/usr/share/liste/reste"), (root, name) => root.File(name));
        using var root = Open(TestSquashFs.Write(low), TestSquashFs.Write(new FakeLinuxRoot().Directory("/usr/share/liste"), names));
        Assert.Equal(["reste"], root.List("/usr/share/liste").Select(e => e.Name));
    }

    [Theory]
    [InlineData("squashfs-gzip.img")]
    [InlineData("squashfs-xz.img")]
    [InlineData("squashfs-zstd.img")]
    [InlineData("squashfs-lz4.img")]
    [InlineData("squashfs-lzo.img")]
    [InlineData("erofs-none.img")]
    [InlineData("erofs-lz4.img")]
    [InlineData("erofs-lz4-ztail.img")]
    [InlineData("erofs-zstd.img")]
    [InlineData("erofs-lzma.img")]
    [InlineData("ext4-1k.img")]
    [InlineData("ext2.img")]
    public void Damaged_images_never_hang_nor_crash(string name)
    {
        var original = Load(name);
        var random = new Random(name.Length);
        var errors = 0;
        for (var i = 0; i < 60; i++)
        {
            // L'en-tête d'ext4 est à 1024 octets ; les tables d'un squashfs sont à la fin.
            var data = original.ToArray();
            for (var n = 0; n < 1 + (i % 12); n++)
            {
                data[(i % 3) switch { 0 => random.Next(Math.Min(4096, data.Length)), 1 => data.Length - 1 - random.Next(Math.Min(32768, data.Length)), _ => random.Next(data.Length) }] = (byte)random.Next(256);
            }

            errors += Read(i % 10 == 9 ? data[..random.Next(data.Length)] : data) ? 0 : 1;
        }

        Assert.InRange(errors, 1, 60);

        static bool Read(byte[] data)
        {
            try
            {
                using var root = Open(data);
                var buffer = new byte[65536];
                foreach (var (path, entry) in root.Walk("/").Take(2000).Where(e => e.Entry.Type == LinuxEntryType.File))
                {
                    using var stream = root.OpenRead(path);
                    for (var total = 0; total < 4 * 1024 * 1024 && stream.Read(buffer) is > 0 and var count; total += count)
                    {
                    }
                }

                return true;
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException)
            {
                return false;
            }
        }
    }

    [Fact]
    public async Task A_root_serves_several_threads()
    {
        using var root = Open(Load("squashfs-xz.img"));
        await Parallel.ForAsync(0, 32, (i, _) =>
        {
            CheckContent(root, isOverlay: true);
            return ValueTask.CompletedTask;
        });
    }

    [Fact]
    public void The_kernel_limit_of_links_is_respected()
    {
        using var root = new FakeLinuxRoot().Link("/a", "b").Link("/b", "a").Link("/c", "../../d/../e").Directory("/d").File("/e", "fin");
        Assert.Null(root.Find("/a"));
        Assert.Equal("b", root.Find("/a", follow: false)!.LinkTarget);
        Assert.Equal("fin", root.ReadText("/c"));
    }

    internal static byte[] Load(string name)
    {
        using var file = new GZipStream(File.OpenRead(Path.Combine(Data, name + ".gz")), CompressionMode.Decompress);
        using var memory = new MemoryStream();
        file.CopyTo(memory);
        return memory.ToArray();
    }

    internal static LinuxRoot Open(params byte[][] layers) =>
        LayerOpener.Open([.. layers.Select((l, i) => new LinuxLayer(i.ToString(System.Globalization.CultureInfo.InvariantCulture), 0, l.Length))], l => new MemorySource(layers[int.Parse(l.Name, System.Globalization.CultureInfo.InvariantCulture)]));

    /// <param name="root">Système lu.</param>
    /// <param name="isOverlay">Le contenu a un élément retiré, invisible, et un dossier opaque.</param>
    private static void CheckContent(LinuxRoot root, bool isOverlay)
    {
        var all = root.Walk("/").ToDictionary(e => e.Path, e => e.Entry, StringComparer.Ordinal);
        Assert.Equal(300, all.Keys.Count(k => k.StartsWith("/usr/share/liste/fichier-", StringComparison.Ordinal)));
        Assert.Equal("299\n", root.ReadText("/usr/share/liste/fichier-299"));
        Assert.Equal(["accentué.txt", "lien", "os-release", "tube", "vide"], root.List("/etc").Select(e => e.Name));
        Assert.Equal(318, all.Count - (isOverlay ? 0 : 1)); // lost+found
        Assert.Equal("café\n", root.ReadText("/etc/accentué.txt"));
        Assert.Equal("", root.ReadText("/etc/vide"));
        Assert.Contains("ID=ubuntu\n", root.ReadText("/etc/os-release"));
        Assert.Equal((LinuxEntryType.File, 9020L, 0x9ED /* 4755 */), (all["/usr/bin/outil"].Type, all["/usr/bin/outil"].Size, all["/usr/bin/outil"].Mode & 0xFFF));
        Assert.Equal((1000, 1000), (all["/opt/seul"].Owner, all["/opt/seul"].Group));
        Assert.Equal(1_700_000_000, all["/opt/seul"].Modified.ToUnixTimeSeconds());
        Assert.Equal((LinuxEntryType.Link, "../usr/share/texte"), (all["/etc/lien"].Type, all["/etc/lien"].LinkTarget));
        Assert.Equal(LinuxEntryType.Other, all["/etc/tube"].Type);
        Assert.Equal("usr/bin", all["/bin"].LinkTarget);
        Assert.Equal("d53f2a87c4cbb422f18430ea8c762fdb3f4393a43e3de42c8010c3b543410722", Sum("/bin/outil"));
        Assert.Equal("725c2c6d9023b931a493fcbc5a1e6c80e3d1a71c694920be1b10cb1f1562277d", Sum("/usr/share/alea"));
        Assert.Equal("725c2c6d9023b931a493fcbc5a1e6c80e3d1a71c694920be1b10cb1f1562277d", Sum("/usr/share/alea2"));
        Assert.Equal("f2d8fac4feef098de6dfecef6d9f275098875423d4bd5fc627643c843851a822", Sum("/usr/share/creux"));
        Assert.Equal("bb7f1d628caa3da91dcb54500810b167ccd0c10f7858df349e2b82eca6e213e3", Sum("/etc/lien"));

        // Lecture au milieu d'un fichier, à cheval sur deux blocs.
        using var stream = root.OpenRead("/usr/share/creux");
        stream.Position = 399_998;
        var part = new byte[10];
        stream.ReadExactly(part);
        Assert.Equal("\0\0milieu\0\0", Encoding.ASCII.GetString(part));

        string Sum(string path)
        {
            using var content = root.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(content));
        }
    }

    internal sealed class MemorySource(byte[] data) : ImageSource
    {
        public override long Length => data.Length;

        public override void Read(long offset, Span<byte> buffer)
        {
            Check(offset, buffer.Length);
            data.AsSpan((int)offset, buffer.Length).CopyTo(buffer);
        }
    }
}
