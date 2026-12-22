using System.Buffers.Binary;
using System.Text;

namespace Ntlike.Core.Tests.Inventory;

/// <summary>Fabrique de fichiers PE réduits à leurs chaînes (<c>RT_STRING</c>), comme un satellite .mui.</summary>
internal static class PeBuilder
{
    private const int SectionAddress = 0x2000;
    private const int SectionPosition = 0x200;

    /// <summary>Fichier 64 bits (PE32+) ou 32 bits avec les chaînes données par langue.</summary>
    public static byte[] Build(bool is64Bit, params (int Language, int Id, string Text)[] strings)
    {
        var blocks = strings.GroupBy(s => (s.Id / 16) + 1).OrderBy(g => g.Key).Select(b => (Id: b.Key, Languages: b.GroupBy(s => s.Language).OrderBy(l => l.Key).ToList())).ToList();
        var resources = new List<byte>();
        // Racine (1 type) + type (n blocs) + une table de langues par bloc + une entrée de données par langue.
        var typeTable = 16 + 8;
        var languageTables = typeTable + 16 + (blocks.Count * 8);
        var entries = languageTables + blocks.Sum(b => 16 + (b.Languages.Count * 8));
        var content = entries + (blocks.Sum(b => b.Languages.Count) * 16);

        Directory(resources, [(6u, 0x80000000u | (uint)typeTable)]);
        var table = languageTables;
        Directory(resources, blocks.Select(b =>
        {
            var offset = table;
            table += 16 + (b.Languages.Count * 8);
            return ((uint)b.Id, 0x80000000u | (uint)offset);
        }));
        var entry = entries;
        foreach (var block in blocks)
        {
            Directory(resources, block.Languages.Select(l => ((uint)l.Key, (uint)(entry += 16) - 16)));
        }

        var texts = new List<byte>();
        foreach (var language in blocks.SelectMany(b => b.Languages))
        {
            var start = texts.Count;
            for (var i = 0; i < 16; i++)
            {
                var text = language.FirstOrDefault(s => s.Id % 16 == i).Text ?? string.Empty;
                texts.AddRange(BitConverter.GetBytes((short)text.Length));
                texts.AddRange(Encoding.Unicode.GetBytes(text));
            }

            resources.AddRange(BitConverter.GetBytes(SectionAddress + content + start));
            resources.AddRange(BitConverter.GetBytes(texts.Count - start));
            resources.AddRange(new byte[8]);
        }

        resources.AddRange(texts);

        var optionalSize = is64Bit ? 240 : 224;
        var file = new byte[SectionPosition + resources.Count];
        file[0] = (byte)'M';
        file[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(60), 0x40);
        Encoding.ASCII.GetBytes("PE\0\0").CopyTo(file, 0x40);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(0x46), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(0x54), (short)optionalSize);
        var optional = file.AsSpan(0x58);
        BinaryPrimitives.WriteInt16LittleEndian(optional, (short)(is64Bit ? 0x20B : 0x10B));
        BinaryPrimitives.WriteInt32LittleEndian(optional[((is64Bit ? 112 : 96) + 16)..], SectionAddress);
        BinaryPrimitives.WriteInt32LittleEndian(optional[((is64Bit ? 112 : 96) + 20)..], resources.Count);
        var section = file.AsSpan(0x58 + optionalSize);
        Encoding.ASCII.GetBytes(".rsrc").CopyTo(section);
        BinaryPrimitives.WriteInt32LittleEndian(section[8..], resources.Count);
        BinaryPrimitives.WriteInt32LittleEndian(section[12..], SectionAddress);
        BinaryPrimitives.WriteInt32LittleEndian(section[16..], resources.Count);
        BinaryPrimitives.WriteInt32LittleEndian(section[20..], SectionPosition);
        resources.CopyTo(file, SectionPosition);
        return file;
    }

    private static void Directory(List<byte> resources, IEnumerable<(uint Id, uint Offset)> entries)
    {
        var list = entries.ToList();
        resources.AddRange(new byte[14]);
        resources.AddRange(BitConverter.GetBytes((short)list.Count));
        foreach (var (id, offset) in list)
        {
            resources.AddRange(BitConverter.GetBytes(id));
            resources.AddRange(BitConverter.GetBytes(offset));
        }
    }
}
