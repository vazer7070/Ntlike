using System.Buffers.Binary;
using System.Text;
using Ntlike.Core.Linux.Images.FileSystems;

namespace Ntlike.Core.Linux.Images.Disks;

/// <summary>Partition d'un disque ou d'une image.</summary>
/// <param name="Number">Numéro, à partir de 1 ; 5 et plus pour un lecteur logique.</param>
/// <param name="Offset">Début, en octets.</param>
/// <param name="Length">Taille, en octets.</param>
public sealed record DiskPartition(int Number, long Offset, long Length)
{
    /// <summary>Type GPT.</summary>
    public Guid? TypeId { get; init; }

    /// <summary>Type MBR.</summary>
    public byte? MbrType { get; init; }

    public string? Name { get; init; }

    /// <summary>Partition système EFI.</summary>
    public bool IsEfiSystem => MbrType == 0xEF || TypeId == new Guid("C12A7328-F81F-11D2-BA4B-00A0C93EC93B");
}

/// <summary>Lecture des tables de partitions GPT et MBR.</summary>
internal static class PartitionTable
{
    /// <summary>Partitions, dans l'ordre des numéros ; vide sans table.</summary>
    public static IReadOnlyList<DiskPartition> Read(ImageSource disk)
    {
        if (disk.Length < 1024 || disk.ReadUInt16(510) != 0xAA55)
        {
            return [];
        }

        // Une image ISO hybride déclare parfois sa table GPT par secteurs de 512 octets, un disque récent par secteurs de 4096.
        foreach (var sector in new[] { 512, 2048, 4096 })
        {
            if (disk.Length >= sector + 512 && disk.Read(sector, 8).AsSpan().SequenceEqual("EFI PART"u8))
            {
                return ReadGpt(disk, sector);
            }
        }

        return ReadMbr(disk);
    }

    private static List<DiskPartition> ReadGpt(ImageSource disk, int sector)
    {
        var header = disk.Read(sector, 92);
        var start = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(72));
        var count = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(80));
        var size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(84));
        var result = new List<DiskPartition>();
        if (count > 1024 || size is < 128 or > 4096 || start < 0 || start > disk.Length / sector)
        {
            return result;
        }

        for (var i = 0; i < count; i++)
        {
            var position = (start * sector) + (i * (long)size);
            if (position > disk.Length - 128)
            {
                break;
            }

            var entry = disk.Read(position, 128).AsSpan();
            var type = new Guid(entry[..16]);
            var first = BinaryPrimitives.ReadInt64LittleEndian(entry[32..]);
            var last = BinaryPrimitives.ReadInt64LittleEndian(entry[40..]);
            if (type != Guid.Empty && first >= 0 && last >= first && last < long.MaxValue / sector)
            {
                result.Add(new DiskPartition(i + 1, first * sector, (last - first + 1) * sector) { TypeId = type, Name = Encoding.Unicode.GetString(entry[56..]).TrimEnd('\0') });
            }
        }

        return result;
    }

    private static List<DiskPartition> ReadMbr(ImageSource disk)
    {
        var result = new List<DiskPartition>();
        var table = disk.Read(0, 512);
        for (var i = 0; i < 4; i++)
        {
            var entry = table.AsSpan(446 + (i * 16), 16);
            long start = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]) * 512L, length = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]) * 512L;
            if (entry[4] == 0 || length == 0 || entry[0] is not (0 or 0x80))
            {
                continue;
            }

            result.Add(new DiskPartition(i + 1, start, length) { MbrType = entry[4] });
            if (entry[4] is 0x05 or 0x0F or 0x85)
            {
                ReadLogical(disk, start, result);
            }
        }

        return result;
    }

    private static void ReadLogical(ImageSource disk, long extended, List<DiskPartition> result)
    {
        // Chaque lecteur logique a sa propre table, qui donne la place de la suivante.
        var position = extended;
        for (var number = 5; number < 128 && position <= disk.Length - 512; number++)
        {
            var table = disk.Read(position, 512);
            if (table[510] != 0x55 || table[511] != 0xAA)
            {
                return;
            }

            long start = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(454)) * 512L, length = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(458)) * 512L;
            if (table[450] != 0 && length > 0)
            {
                result.Add(new DiskPartition(number, position + start, length) { MbrType = table[450] });
            }

            var next = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(470)) * 512L;
            if (next == 0)
            {
                return;
            }

            position = extended + next;
        }
    }
}
