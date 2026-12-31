using System.Buffers.Binary;
using System.Text;

namespace Ntlike.Tests.Shared;

/// <summary>Image UDF 1.02 d'essai, avec un ISO 9660 qui ne montre rien : la forme des ISO de Windows. Les deux lecteurs d'UDF la lisent.</summary>
internal sealed class TestUdf
{
    private const int Block = 2048;
    private const int Partition = 300;

    private readonly SortedDictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<byte[]> _blocks = [];

    /// <summary>Taille des morceaux d'un fichier ; petite, elle force plusieurs descripteurs.</summary>
    public int ExtentSize { get; init; } = 1 << 20;

    public TestUdf File(string path, byte[] content)
    {
        _files[path] = content;
        return this;
    }

    public string Save(string path)
    {
        System.IO.File.WriteAllBytes(path, ToArray());
        return path;
    }

    public byte[] ToArray()
    {
        _blocks.Clear();
        var set = Reserve();
        var root = Folder(string.Empty);
        var descriptor = Descriptor(256);
        Address(root).CopyTo(descriptor, 400);
        _blocks[set] = descriptor;

        var image = new byte[(Partition + _blocks.Count) * Block];
        new TestIso("Essai").File("README.TXT", "udf").ToArray().CopyTo(image, 0);
        var anchor = Descriptor(2);
        BinaryPrimitives.WriteInt32LittleEndian(anchor.AsSpan(16), 3 * Block);
        BinaryPrimitives.WriteInt32LittleEndian(anchor.AsSpan(20), 260);
        anchor.CopyTo(image, 256 * Block);
        var partition = Descriptor(5);
        BinaryPrimitives.WriteInt32LittleEndian(partition.AsSpan(188), Partition);
        BinaryPrimitives.WriteInt32LittleEndian(partition.AsSpan(192), _blocks.Count);
        partition.CopyTo(image, 260 * Block);
        var volume = Descriptor(6);
        BinaryPrimitives.WriteInt32LittleEndian(volume.AsSpan(212), Block);
        Address(set).CopyTo(volume, 248);
        // Une table d'une seule partition, de type 1.
        BinaryPrimitives.WriteInt32LittleEndian(volume.AsSpan(264), 6);
        BinaryPrimitives.WriteInt32LittleEndian(volume.AsSpan(268), 1);
        volume[440] = 1;
        volume[441] = 6;
        volume.CopyTo(image, 261 * Block);
        Descriptor(8).CopyTo(image, 262 * Block);
        for (var i = 0; i < _blocks.Count; i++)
        {
            _blocks[i].CopyTo(image, (Partition + i) * Block);
        }

        return image;
    }

    /// <summary>
    /// La même image, amorçable comme une ISO faite sans ISO 9660 : enregistrement d'amorçage au secteur 17, catalogue d'une seule image UEFI
    /// au secteur 19, suite de reconnaissance de l'UDF à la place des dossiers ISO 9660, image d'amorçage après l'UDF.
    /// </summary>
    public byte[] ToBootableArray(byte[] boot)
    {
        var udf = ToArray();
        var image = new byte[udf.Length + boot.Length];
        udf.CopyTo(image, 0);
        boot.CopyTo(image, udf.Length);
        image.AsSpan(17 * Block, 6 * Block).Clear();
        var record = image.AsSpan(17 * Block, Block);
        "CD001"u8.CopyTo(record[1..]);
        record[6] = 1;
        "EL TORITO SPECIFICATION"u8.CopyTo(record[7..]);
        BinaryPrimitives.WriteInt32LittleEndian(record[0x47..], 19);
        var end = image.AsSpan(18 * Block, Block);
        end[0] = 255;
        "CD001"u8.CopyTo(end[1..]);
        end[6] = 1;
        var catalog = image.AsSpan(19 * Block, Block);
        (catalog[0], catalog[1], catalog[30], catalog[31], catalog[32]) = (1, 0xEF, 0x55, 0xAA, 0x88);
        BinaryPrimitives.WriteInt32LittleEndian(catalog[40..], udf.Length / Block);
        foreach (var (id, sector) in new[] { ("BEA01", 20), ("NSR02", 21), ("TEA01", 22) })
        {
            Encoding.ASCII.GetBytes(id).CopyTo(image, (sector * Block) + 1);
            image[(sector * Block) + 6] = 1;
        }

        return image;
    }

    private static byte[] Descriptor(ushort tag)
    {
        var data = new byte[Block];
        Tag(data, tag);
        return data;
    }

    /// <summary>Étiquette d'un descripteur et sa somme de contrôle ; le reste de l'étiquette reste à zéro.</summary>
    private static void Tag(Span<byte> data, ushort tag)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(data, tag);
        data[4] = (byte)((tag & 0xFF) + (tag >> 8));
    }

    private static byte[] Address(int block)
    {
        var data = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(data, Block);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), block);
        return data;
    }

    private int Folder(string parent)
    {
        var entry = Reserve();
        var content = new List<byte>(Identifier(string.Empty, entry, 2 | 8));
        var prefix = parent.Length == 0 ? string.Empty : parent + "/";
        foreach (var child in _files.Keys.Where(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).GroupBy(f => f[prefix.Length..].Split('/')[0]))
        {
            var isFile = _files.TryGetValue(prefix + child.Key, out var data);
            content.AddRange(Identifier(child.Key, isFile ? Entry(data!) : Folder(prefix + child.Key), (byte)(isFile ? 0 : 2)));
        }

        _blocks[entry] = EntryBlock([.. content], isEmbedded: content.Count < 1024);
        return entry;
    }

    private int Entry(byte[] content)
    {
        var entry = Reserve();
        _blocks[entry] = EntryBlock(content, isEmbedded: false);
        return entry;
    }

    private byte[] EntryBlock(byte[] content, bool isEmbedded)
    {
        var data = Descriptor(261);
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(56), content.Length);
        if (isEmbedded)
        {
            data[34] = 3;
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(172), content.Length);
            content.CopyTo(data, 176);
            return data;
        }

        var at = 176;
        for (var offset = 0; offset < content.Length; offset += ExtentSize, at += 8)
        {
            var part = content.AsSpan(offset, Math.Min(ExtentSize, content.Length - offset));
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), part.Length);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at + 4), _blocks.Count);
            for (var i = 0; i < part.Length; i += Block)
            {
                var block = new byte[Block];
                part[i..Math.Min(part.Length, i + Block)].CopyTo(block);
                _blocks.Add(block);
            }
        }

        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(172), at - 176);
        return data;
    }

    private static byte[] Identifier(string name, int entry, byte kind)
    {
        var text = name.Length == 0 ? [] : name.Any(c => c > 255) ? [16, .. Encoding.BigEndianUnicode.GetBytes(name)] : (byte[])[8, .. Encoding.Latin1.GetBytes(name)];
        var data = new byte[(38 + text.Length + 3) & ~3];
        Tag(data, 257);
        data[18] = kind;
        data[19] = (byte)text.Length;
        Address(entry).CopyTo(data, 20);
        text.CopyTo(data, 38);
        return data;
    }

    private int Reserve()
    {
        _blocks.Add(new byte[Block]);
        return _blocks.Count - 1;
    }
}
