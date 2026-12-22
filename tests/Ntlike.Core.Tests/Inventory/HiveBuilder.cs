using System.Buffers.Binary;
using System.Text;
using Ntlike.Core.Inventory.Hives;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Tests.Inventory;

/// <summary>Fabrique de petits fichiers de ruche (format REGF) pour les tests.</summary>
internal sealed class HiveBuilder
{
    private readonly List<byte> _data = [];

    public HiveNode Root { get; } = new("ROOT");

    /// <summary>Numéros de séquence de l'en-tête ; différents quand la ruche n'est pas fermée.</summary>
    public uint PrimarySequence { get; set; } = 7;

    public uint SecondarySequence { get; set; } = 7;

    /// <summary>Position, dans les données, de la cellule de chaque clé construite (par chemin).</summary>
    public Dictionary<string, int> KeyCells { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Position, dans les données, de la liste des sous-clés de chaque clé qui en a une.</summary>
    public Dictionary<string, int> ListCells { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Clé créée au besoin (séparateur <c>\</c>).</summary>
    public HiveNode Key(string path) => Root.Key(path);

    public byte[] Build()
    {
        _data.Clear();
        KeyCells.Clear();
        ListCells.Clear();
        _data.AddRange(new byte[32]);
        var root = WriteKey(Root, 0, string.Empty);
        var size = (_data.Count + 4095) / 4096 * 4096;
        if (size - _data.Count is > 0 and var free)
        {
            _data.AddRange(new byte[free]);
            Patch(size - free, free);
        }

        var data = _data.ToArray();
        Encoding.ASCII.GetBytes("hbin").CopyTo(data, 0);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), size);
        return [.. Header(root, size, PrimarySequence, SecondarySequence, fileType: 0, 4096), .. data];
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Build());
    }

    /// <summary>En-tête de ruche ou de journal, somme de contrôle comprise.</summary>
    public static byte[] Header(int root, int dataSize, uint primary, uint secondary, uint fileType, int length)
    {
        var header = new byte[length];
        Encoding.ASCII.GetBytes("regf").CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), primary);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), secondary);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(12), new DateTime(2025, 9, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc());
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), 5);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), fileType);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(32), 1);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(36), root);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(40), dataSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(44), 1);
        FixChecksum(header);
        return header;
    }

    public static void FixChecksum(byte[] file) => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(508), HiveBaseBlock.Checksum(file));

    /// <summary>Journal au format de Windows 8.1 et suivants : une entrée par jeu de pages.</summary>
    public static byte[] NewLog(byte[] hive, uint sequence, params IReadOnlyList<int>[] entries)
    {
        var root = BinaryPrimitives.ReadInt32LittleEndian(hive.AsSpan(36));
        var dataSize = hive.Length - 4096;
        var log = new List<byte>(Header(root, dataSize, sequence, sequence, fileType: 6, 512));
        foreach (var pages in entries)
        {
            var size = (40 + (pages.Count * (8 + 4096)) + 511) / 512 * 512;
            var entry = new byte[size];
            Encoding.ASCII.GetBytes("HvLE").CopyTo(entry, 0);
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(4), size);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(12), sequence++);
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(16), dataSize);
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(20), pages.Count);
            for (var i = 0; i < pages.Count; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(40 + (i * 8)), pages[i] * 4096);
                BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(44 + (i * 8)), 4096);
                hive.AsSpan(4096 + (pages[i] * 4096), 4096).CopyTo(entry.AsSpan(40 + (pages.Count * 8) + (i * 4096)));
            }

            BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(24), HiveLog.Marvin32(entry.AsSpan(40)));
            BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(32), HiveLog.Marvin32(entry.AsSpan(0, 32)));
            log.AddRange(entry);
        }

        return [.. log];
    }

    /// <summary>Journal à l'ancien format (Windows 7) : carte des secteurs modifiés, puis leur contenu.</summary>
    public static byte[] OldLog(byte[] hive, uint sequence, IReadOnlyList<int> sectors)
    {
        var dataSize = hive.Length - 4096;
        var root = BinaryPrimitives.ReadInt32LittleEndian(hive.AsSpan(36));
        var map = new byte[(4 + ((dataSize / 512) + 7) / 8 + 511) / 512 * 512];
        Encoding.ASCII.GetBytes("DIRT").CopyTo(map, 0);
        foreach (var sector in sectors)
        {
            map[4 + (sector / 8)] |= (byte)(1 << (sector % 8));
        }

        return [.. Header(root, dataSize, sequence, sequence, fileType: 1, 512), .. map, .. sectors.Order().SelectMany(s => hive.AsSpan(4096 + (s * 512), 512).ToArray())];
    }

    private int WriteKey(HiveNode node, int parent, string path)
    {
        var name = node.WideName ? Encoding.Unicode.GetBytes(node.Name) : Encoding.Latin1.GetBytes(node.Name);
        var cell = Allocate(76 + name.Length);
        KeyCells[path] = cell;
        var children = node.Children.Select(c => (c.Name, Offset: WriteKey(c, cell, path.Length == 0 ? c.Name : path + "\\" + c.Name))).ToList();
        var values = node.Values.Select(WriteValue).ToList();
        var list = children.Count == 0 ? -1 : WriteList(node.ListKind, children);
        if (list >= 0)
        {
            ListCells[path] = list;
        }

        var valueList = values.Count == 0 ? -1 : WriteCell([.. values.SelectMany(BitConverter.GetBytes)]);

        var body = new byte[76 + name.Length];
        body[0] = (byte)'n';
        body[1] = (byte)'k';
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(2), (short)((node.WideName ? 0 : 0x20) | (node.IsLink ? 0x10 : 0) | (path.Length == 0 ? 0x0C : 0)));
        BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(4), node.LastWritten.ToFileTimeUtc());
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(16), parent);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(20), children.Count);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(28), list);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(32), -1);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(36), values.Count);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(40), valueList);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(44), -1);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(48), -1);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(72), (short)name.Length);
        name.CopyTo(body, 76);
        Write(cell, body);
        return cell;
    }

    private int WriteList(string kind, List<(string Name, int Offset)> children)
    {
        if (kind == "ri")
        {
            return WriteCell([.. "ri"u8, .. BitConverter.GetBytes((short)((children.Count + 1) / 2)),
                .. children.Chunk(2).Select(part => WriteList("lh", [.. part])).SelectMany(BitConverter.GetBytes)]);
        }

        var body = new List<byte>(Encoding.ASCII.GetBytes(kind));
        body.AddRange(BitConverter.GetBytes((short)children.Count));
        foreach (var (name, offset) in children)
        {
            body.AddRange(BitConverter.GetBytes(offset));
            if (kind == "lh")
            {
                body.AddRange(BitConverter.GetBytes(name.Aggregate(0u, (hash, c) => (hash * 37) + char.ToUpperInvariant(c))));
            }
            else if (kind == "lf")
            {
                body.AddRange(Encoding.Latin1.GetBytes(name.PadRight(4, '\0')[..4]));
            }
        }

        return WriteCell([.. body]);
    }

    private int WriteValue(HiveNodeValue value)
    {
        var name = Encoding.Latin1.GetBytes(value.Name ?? string.Empty);
        var body = new byte[20 + name.Length];
        body[0] = (byte)'v';
        body[1] = (byte)'k';
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(2), (short)name.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12), value.Type);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(16), 1);
        name.CopyTo(body, 20);
        if (value.Data.Length <= 4)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), 0x80000000u | (uint)value.Data.Length);
            value.Data.CopyTo(body, 8);
        }
        else
        {
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), value.Data.Length);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8), value.Data.Length <= 16344 ? WriteCell(value.Data) : WriteBigData(value.Data));
        }

        return WriteCell(body);
    }

    private int WriteBigData(byte[] data)
    {
        var segments = data.Chunk(16344).Select(WriteCell).ToList();
        var list = WriteCell([.. segments.SelectMany(BitConverter.GetBytes)]);
        return WriteCell([.. "db"u8, .. BitConverter.GetBytes((short)segments.Count), .. BitConverter.GetBytes(list), 0, 0, 0, 0]);
    }

    private int WriteCell(byte[] body)
    {
        var cell = Allocate(body.Length);
        Write(cell, body);
        return cell;
    }

    private int Allocate(int length)
    {
        var cell = _data.Count;
        var size = (length + 4 + 7) / 8 * 8;
        _data.AddRange(new byte[size]);
        Patch(cell, -size);
        return cell;
    }

    private void Write(int cell, byte[] body)
    {
        for (var i = 0; i < body.Length; i++)
        {
            _data[cell + 4 + i] = body[i];
        }
    }

    private void Patch(int position, int value)
    {
        var bytes = BitConverter.GetBytes(value);
        for (var i = 0; i < 4; i++)
        {
            _data[position + i] = bytes[i];
        }
    }
}

internal sealed record HiveNodeValue(string? Name, uint Type, byte[] Data);

/// <summary>Clé d'une ruche à construire.</summary>
internal sealed class HiveNode(string name)
{
    public string Name { get; } = name;

    public List<HiveNode> Children { get; } = [];

    public List<HiveNodeValue> Values { get; } = [];

    /// <summary>Liste des sous-clés : <c>lh</c>, <c>lf</c>, <c>li</c> ou <c>ri</c> (liste de listes).</summary>
    public string ListKind { get; set; } = "lh";

    /// <summary>Nom enregistré en UTF-16 plutôt qu'en un octet par caractère.</summary>
    public bool WideName { get; init; }

    public bool IsLink { get; set; }

    public DateTime LastWritten { get; set; } = new(2025, 9, 6, 7, 14, 0, DateTimeKind.Utc);

    public HiveNode Key(string path)
    {
        var node = this;
        foreach (var part in path.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            var child = node.Children.FirstOrDefault(c => c.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (child is null)
            {
                child = new HiveNode(part);
                node.Children.Add(child);
            }

            node = child;
        }

        return node;
    }

    public HiveNode Set(string? valueName, RegistryValueType type, string data) =>
        Raw(valueName, (uint)RegistryValueEncoder.NativeType(type), RegistryValueEncoder.Encode(type, data));

    public HiveNode Set(string? valueName, string data) => Set(valueName, RegistryValueType.String, data);

    public HiveNode Set(string? valueName, uint number) => Raw(valueName, 4, BitConverter.GetBytes(number));

    public HiveNode Raw(string? valueName, uint type, byte[] data)
    {
        Values.Add(new HiveNodeValue(valueName, type, data));
        return this;
    }
}
