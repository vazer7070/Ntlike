using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ntlike.Tests.Shared;

/// <summary>
/// Image WIM d'essai, non compressée, que DISM et wimlib savent ouvrir : <c>new TestWim().Image("Professional", "26200.6584", ("Windows/a.txt",
/// octets)).Save(chemin)</c>.
/// </summary>
internal sealed class TestWim
{
    private const int HeaderSize = 208;

    private readonly List<(string Edition, string Version, string Language, IReadOnlyDictionary<string, byte[]> Files)> _images = [];

    /// <summary>Client, ou Server.</summary>
    public string InstallationType { get; init; } = "Client";

    /// <summary>En-tête et description d'un .wim, sans contenu ; les tailles sont celles que la description annonce.</summary>
    public static byte[] Create(params (string Name, string EditionId, string Language, long Size)[] editions) => Create(editions.Select(e => (e.Name, string.Empty, e.EditionId, e.Language, e.Size)));

    /// <summary>Le même d'une image traduite : le nom qu'elle porte (<c>NAME</c>) n'est pas celui que DISM montre (<c>DISPLAYNAME</c>).</summary>
    public static byte[] CreateTranslated(params (string Name, string DisplayName, string EditionId)[] editions) => Create(editions.Select(e => (e.Name, e.DisplayName, e.EditionId, "fr-FR", 1L)));

    private static byte[] Create(IEnumerable<(string Name, string DisplayName, string EditionId, string Language, long Size)> editions)
    {
        var images = editions.Select((e, i) => $"<IMAGE INDEX=\"{i + 1}\"><DIRCOUNT>1</DIRCOUNT><TOTALBYTES>{e.Size}</TOTALBYTES><WINDOWS><ARCH>9</ARCH><EDITIONID>{e.EditionId}</EDITIONID>"
            + $"<INSTALLATIONTYPE>Client</INSTALLATIONTYPE><LANGUAGES><LANGUAGE>{e.Language}</LANGUAGE><DEFAULT>{e.Language}</DEFAULT></LANGUAGES></WINDOWS><NAME>{e.Name}</NAME>"
            + (e.DisplayName.Length > 0 ? $"<DISPLAYNAME>{e.DisplayName}</DISPLAYNAME>" : string.Empty) + "</IMAGE>");
        byte[] xml = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes($"<WIM><TOTALBYTES>1</TOTALBYTES>{string.Concat(images)}</WIM>")];
        var header = new byte[HeaderSize];
        "MSWIM\0\0\0"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), HeaderSize);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(72), xml.Length);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(80), HeaderSize);
        return [.. header, .. xml];
    }

    public TestWim Image(string edition, string version, params (string Path, byte[] Content)[] files) => Image(edition, version, "fr-FR", files.ToDictionary(f => f.Path, f => f.Content));

    public TestWim Image(string edition, string version, string language, IReadOnlyDictionary<string, byte[]> files)
    {
        _images.Add((edition, version, language, files));
        return this;
    }

    public string Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, ToArray());
        return path;
    }

    public byte[] ToArray()
    {
        using var output = new MemoryStream();
        output.Write(new byte[HeaderSize]);
        var table = new MemoryStream();
        var known = new Dictionary<string, int>(StringComparer.Ordinal);
        var blobs = new List<(byte[] Hash, long Offset, int Size, byte Flags)>();
        foreach (var image in _images)
        {
            foreach (var content in image.Files.Values.Where(c => c.Length > 0))
            {
                Add(content, 0);
            }

            Add(Metadata(image.Files), 2);
        }

        foreach (var (hash, offset, size, flags) in blobs)
        {
            table.Write(Resource(offset, size, flags));
            table.Write([1, 0, 1, 0, 0, 0]);
            table.Write(hash);
        }

        var tableOffset = output.Length;
        output.Write(table.ToArray());
        var xml = (byte[])[0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Xml())];
        var xmlOffset = output.Length;
        output.Write(xml);

        var bytes = output.ToArray();
        "MSWIM\0\0\0"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), HeaderSize);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), 0x10D00);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(40), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(42), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(44), _images.Count);
        Resource(tableOffset, (int)table.Length, 0).CopyTo(bytes, 48);
        Resource(xmlOffset, xml.Length, 0).CopyTo(bytes, 72);
        return bytes;

        void Add(byte[] content, byte flags)
        {
#pragma warning disable CA5350 // SHA-1 : empreinte des fichiers d'un WIM.
            var hash = SHA1.HashData(content);
#pragma warning restore CA5350
            if (flags != 0 || known.TryAdd(Convert.ToHexString(hash), blobs.Count))
            {
                blobs.Add((hash, output.Length, content.Length, flags));
                output.Write(content);
            }
        }
    }

    private static byte[] Resource(long offset, int size, byte flags)
    {
        var bytes = new byte[24];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, size);
        bytes[7] = flags;
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(8), offset);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(16), size);
        return bytes;
    }

    private static byte[] Metadata(IReadOnlyDictionary<string, byte[]> files)
    {
        using var output = new MemoryStream();
        output.Write([8, 0, 0, 0, 0, 0, 0, 0]);
        output.Write(Entry(string.Empty, null, 0));
        output.Write(new byte[8]);
        var pending = new Queue<(string Folder, long Pointer)>([(string.Empty, 8 + 16)]);
        while (pending.TryDequeue(out var next))
        {
            // Le dossier dit où commence la liste de ses éléments, écrite après lui.
            var start = output.Length;
            output.Position = next.Pointer;
            output.Write(BitConverter.GetBytes(start));
            output.Position = start;
            var prefix = next.Folder.Length == 0 ? string.Empty : next.Folder + "/";
            foreach (var name in files.Keys.Where(p => p.StartsWith(prefix, StringComparison.Ordinal)).Select(p => p[prefix.Length..].Split('/')[0]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var path = prefix + name;
                var content = files.GetValueOrDefault(path);
                if (content is null)
                {
                    pending.Enqueue((path, output.Position + 16));
                }

                output.Write(Entry(name, content, content is null ? 0x10 : 0x20));
            }

            output.Write(new byte[8]);
        }

        return output.ToArray();
    }

    private static byte[] Entry(string name, byte[]? content, int attributes)
    {
        var text = Encoding.Unicode.GetBytes(name);
        var length = (102 + (text.Length == 0 ? 0 : text.Length + 2) + 7) & ~7;
        var bytes = new byte[length];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), attributes == 0 ? 0x10 : attributes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), -1);
        if (content is { Length: > 0 })
        {
#pragma warning disable CA5350 // SHA-1 : empreinte des fichiers d'un WIM.
            SHA1.HashData(content).CopyTo(bytes, 64);
#pragma warning restore CA5350
        }

        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(100), (short)text.Length);
        text.CopyTo(bytes, 102);
        return bytes;
    }

    private string Xml()
    {
        var xml = new StringBuilder("<WIM>");
        for (var i = 0; i < _images.Count; i++)
        {
            var (edition, version, language, files) = _images[i];
            var parts = version.Split('.');
            xml.Append(CultureInfo.InvariantCulture, $"""
                <IMAGE INDEX="{i + 1}"><DIRCOUNT>1</DIRCOUNT><FILECOUNT>{files.Count}</FILECOUNT><TOTALBYTES>{files.Values.Sum(f => (long)f.Length)}</TOTALBYTES><WINDOWS><ARCH>9</ARCH><PRODUCTNAME>Microsoft® Windows® Operating System</PRODUCTNAME><EDITIONID>{edition}</EDITIONID><INSTALLATIONTYPE>{InstallationType}</INSTALLATIONTYPE><LANGUAGES><LANGUAGE>{language}</LANGUAGE><DEFAULT>{language}</DEFAULT></LANGUAGES><VERSION><MAJOR>10</MAJOR><MINOR>0</MINOR><BUILD>{parts[0]}</BUILD><SPBUILD>{parts[1]}</SPBUILD><SPLEVEL>0</SPLEVEL></VERSION><SYSTEMROOT>WINDOWS</SYSTEMROOT></WINDOWS><NAME>{edition}</NAME></IMAGE>
                """);
        }

        return xml.Append("</WIM>").ToString();
    }
}
