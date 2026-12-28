using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Images.FileSystems;

namespace Ntlike.Core.Tests.Linux.Images;

/// <summary>Archives tar, creuses ou non. Les fichiers de <c>TestData/Linux/archives</c> viennent de GNU tar et de bsdtar (<c>make.sh</c>).</summary>
public sealed class TarScannerTests : IDisposable
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "TestData", "Linux", "archives");

    private readonly string _directory = Directory.CreateTempSubdirectory("ntlike-tar-").FullName;

    public static TheoryData<string> Archives => [.. Directory.GetFiles(Data, "*.gz").Select(f => Path.GetFileName(f)!)];

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [MemberData(nameof(Archives))]
    public async Task Sparse_files_have_their_name_size_and_content(string name)
    {
        var path = Path.Combine(Data, name);
        var image = LinuxImageProbe.Read(path)!;
        Assert.Equal((LinuxImageKind.RootFileSystem, "debian", "amd64"), (image.Kind, image.Distribution, image.Architecture));

        using var root = (await new LinuxRootReader().OpenAsync(path, image, LinuxTargets.Of(image, new LinuxImageOptions())[0]))!;

        Assert.Equal(["creux", "dur", "lien", "long", "vide", "zz"], root.List("/var/lib").Select(e => e.Name));
        var pieces = Enumerable.Range(1, 30).Select(i => i * 65536).ToArray();
        CheckContent(root, "/var/lib/creux", 3_000_000, pieces);
        CheckContent(root, "/var/lib/dur", 3_000_000, pieces);
        CheckContent(root, "/var/lib/" + string.Concat(Enumerable.Repeat("long/", 25)) + "fin", 200_704, 196_608);
        CheckContent(root, "/var/lib/vide", 100_000);
        Assert.Equal("suite\n", root.ReadText("/var/lib/zz"));
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), root.Find("/var/lib/creux")!.Modified);
    }

    [Theory]
    [InlineData(TarEntryFormat.V7)]
    [InlineData(TarEntryFormat.Ustar)]
    [InlineData(TarEntryFormat.Gnu)]
    [InlineData(TarEntryFormat.Pax)]
    public void Ordinary_archives_are_read_like_the_library_does(TarEntryFormat format)
    {
        var isLong = format is TarEntryFormat.Gnu or TarEntryFormat.Pax;
        var deep = isLong ? string.Concat(Enumerable.Repeat("dossier-é/", 30)) : "dossier/";
        using var tar = new MemoryStream();
        using (var writer = new TarWriter(tar, format, leaveOpen: true))
        {
            Write(TarEntryType.Directory, deep);
            Write(format == TarEntryFormat.V7 ? TarEntryType.V7RegularFile : TarEntryType.RegularFile, deep + "fichier", size: 700);
            Write(TarEntryType.SymbolicLink, "lien", link: isLong ? "../" + deep + "fichier" : "fichier");
            Write(TarEntryType.HardLink, "dur", link: deep + "fichier");
            Write(format == TarEntryFormat.V7 ? TarEntryType.V7RegularFile : TarEntryType.RegularFile, "vide");
            if (format != TarEntryFormat.V7)
            {
                Write(TarEntryType.CharacterDevice, "null");
            }

            void Write(TarEntryType type, string name, int size = 0, string? link = null)
            {
                TarEntry entry = format switch
                {
                    TarEntryFormat.V7 => new V7TarEntry(type, name),
                    TarEntryFormat.Ustar => new UstarTarEntry(type, name),
                    TarEntryFormat.Gnu => new GnuTarEntry(type, name),
                    _ => new PaxTarEntry(type, name),
                };
                (entry.Mode, entry.Uid, entry.Gid) = ((UnixFileMode)0b100_111_101_000, isLong ? 3_000_000 : 1000, 33);
                entry.ModificationTime = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
                if (link is not null)
                {
                    entry.LinkName = link;
                }

                if (size > 0)
                {
                    entry.DataStream = new MemoryStream(Enumerable.Range(0, size).Select(i => (byte)i).ToArray());
                }

                writer.WriteEntry(entry);
            }
        }

        foreach (var forward in new[] { false, true })
        {
            tar.Position = 0;
            using var reader = new TarReader(tar, leaveOpen: true);
            var expected = new List<string>();
            while (reader.GetNextEntry() is { } entry)
            {
                expected.Add($"{entry.Name}|{(entry.EntryType == TarEntryType.V7RegularFile ? '0' : (char)entry.EntryType)}|{entry.LinkName}|{(int)entry.Mode}|{entry.Uid}|{entry.Gid}|{entry.ModificationTime:O}|{entry.Length}|{entry.DataOffset}");
            }

            tar.Position = 0;
            var scanner = new TarScanner(forward ? new ForwardStream(tar) : tar);
            var actual = new List<string>();
            while (scanner.Next() is { } item)
            {
                actual.Add($"{item.Name}|{item.Type}|{item.LinkName}|{item.Mode}|{item.Owner}|{item.Group}|{item.Modified:O}|{item.Size}|{item.Offset}");
            }

            Assert.Equal(expected, actual);
            Assert.Equal(format == TarEntryFormat.V7 ? 5 : 6, actual.Count);
        }
    }

    [Theory]
    [InlineData("0,4,2,4", 8)]
    [InlineData("0,4,8", 8)]
    [InlineData("0,9", 8)]
    [InlineData("0,4,196,8", 12)]
    [InlineData("0,x", 8)]
    public void A_damaged_map_is_an_error(string map, int stored)
    {
        using var tar = new MemoryStream();
        using (var writer = new TarWriter(tar, TarEntryFormat.Pax, leaveOpen: true))
        {
            var attributes = new Dictionary<string, string> { ["GNU.sparse.size"] = "200", ["GNU.sparse.name"] = "a", ["GNU.sparse.map"] = map };
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "GNUSparseFile.1/a", attributes) { DataStream = new MemoryStream(new byte[stored]) });
        }

        tar.Position = 0;
        Assert.Throws<InvalidDataException>(() => new TarScanner(tar).Next());
    }

    [Theory]
    [InlineData("gnu.tar.gz")]
    [InlineData("pax-1.0.tar.gz")]
    public void A_cut_or_damaged_archive_is_an_error(string name)
    {
        using var content = new MemoryStream();
        using (var gzip = new GZipStream(File.OpenRead(Path.Combine(Data, name)), CompressionMode.Decompress))
        {
            gzip.CopyTo(content);
        }

        var bytes = content.ToArray();
        var path = Path.Combine(_directory, "a.tar");
        File.WriteAllBytes(path, bytes[..(bytes.Length / 2)]);
        Assert.Throws<EndOfStreamException>(() => TarRoot.Open(path).Dispose());

        var at = bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes("./var/lib/lien\0"));
        bytes[at + 3] ^= 1;
        File.WriteAllBytes(path, bytes);
        Assert.Equal("Archive tar abîmée.", Assert.Throws<InvalidDataException>(() => TarRoot.Open(path).Dispose()).Message);
    }

    /// <summary>Contenu entier, puis lu par petits morceaux à cheval sur les trous.</summary>
    private static void CheckContent(ILinuxRoot root, string path, int size, params int[] pieces)
    {
        var expected = new byte[size];
        foreach (var offset in pieces)
        {
            for (var i = 0; i < 4096; i++)
            {
                expected[offset + i] = (byte)(((offset / 4096) + i) % 251 + 1);
            }
        }

        Assert.Equal(size, root.Find(path)!.Size);
        using var stream = root.OpenRead(path);
        var actual = new byte[size];
        stream.ReadExactly(actual);
        Assert.True(expected.AsSpan().SequenceEqual(actual));
        Assert.Equal(0, stream.Read(actual));
        foreach (var offset in pieces.Take(3))
        {
            var part = new byte[5000];
            stream.Position = offset - 300;
            var count = stream.ReadAtLeast(part, part.Length, throwOnEndOfStream: false);
            Assert.True(expected.AsSpan(offset - 300, count).SequenceEqual(part.AsSpan(0, count)));
        }
    }

    /// <summary>Flux où l'on ne peut pas se déplacer, comme celui d'une archive compressée.</summary>
    private sealed class ForwardStream(Stream inner) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
