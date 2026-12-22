using System.Buffers.Binary;
using System.Numerics;

namespace Ntlike.Core.Inventory.Hives;

/// <summary>
/// Journal de transactions d'une ruche (<c>.LOG</c>, <c>.LOG1</c>, <c>.LOG2</c>) : pages à réécrire quand la ruche n'a pas été
/// fermée proprement. Format d'après la spécification publiée par Maxim Suhanov (« Windows registry file format specification »).
/// </summary>
internal static class HiveLog
{
    private const uint EntrySignature = 0x454C7648; // « HvLE »
    private const uint DirtyVectorSignature = 0x54524944; // « DIRT »
    private const int Sector = HiveBaseBlock.SectorSize;
    private const int EntryHeaderSize = 40;

    /// <summary>Page modifiée : position dans les données de la ruche et contenu dans le journal.</summary>
    internal readonly record struct Page(long Offset, byte[] Log, int LogOffset, int Length);

    /// <summary>Résultat de l'application des journaux.</summary>
    /// <param name="Header">En-tête à utiliser (celui du journal si celui de la ruche est abîmé).</param>
    /// <param name="DataSize">Taille des données après application.</param>
    /// <param name="Pages">Pages à superposer, dans l'ordre d'application.</param>
    internal sealed record Recovery(HiveBaseBlock Header, uint DataSize, IReadOnlyList<Page> Pages);

    private sealed record Entry(uint Sequence, uint DataSize, IReadOnlyList<Page> Pages);

    private sealed record Log(HiveBaseBlock Header, IReadOnlyList<Entry> Entries);

    /// <summary>Calcule les pages à superposer à une ruche non fermée ; null si aucun journal ne convient.</summary>
    /// <param name="hive">En-tête de la ruche.</param>
    /// <param name="firstBinTimestamp">Date du premier bloc, copie de secours de celle de l'en-tête.</param>
    /// <param name="logs">Contenu des journaux présents (<c>.LOG1</c>, <c>.LOG2</c>, <c>.LOG</c>).</param>
    public static Recovery? Recover(HiveBaseBlock hive, long firstBinTimestamp, IReadOnlyList<byte[]> logs)
    {
        var entries = new List<Log>();
        foreach (var content in logs)
        {
            if (HiveBaseBlock.TryRead(content) is not { ChecksumValid: true } header || header.PrimarySequence != header.SecondarySequence)
            {
                continue;
            }

            if (header.FileType == 6)
            {
                if (ReadEntries(content, header) is { Count: > 0 } list)
                {
                    entries.Add(new Log(header, list));
                }
            }
            else if (header.FileType is 1 or 2
                && header.LastWritten >= (hive.ChecksumValid ? hive.LastWritten : firstBinTimestamp)
                && ReadDirtyVector(content, header) is { } pages)
            {
                return new Recovery(hive.ChecksumValid ? hive : header, header.DataSize, pages);
            }
        }

        return entries.Count == 0 ? null : Combine(hive, entries);
    }

    /// <summary>Empreinte Marvin32 avec la clé des journaux de ruche.</summary>
    public static ulong Marvin32(ReadOnlySpan<byte> data)
    {
        var low = 0x7A4E55C5u;
        var high = 0x82EF4D88u;
        while (data.Length >= 4)
        {
            Mix(ref low, ref high, BinaryPrimitives.ReadUInt32LittleEndian(data));
            data = data[4..];
        }

        var last = 0x80u;
        for (var i = data.Length - 1; i >= 0; i--)
        {
            last = (last << 8) | data[i];
        }

        Mix(ref low, ref high, last);
        Mix(ref low, ref high, 0);
        return ((ulong)high << 32) | low;
    }

    private static void Mix(ref uint low, ref uint high, uint value)
    {
        low += value;
        high ^= low;
        low = BitOperations.RotateLeft(low, 20) + high;
        high = BitOperations.RotateLeft(high, 9) ^ low;
        low = BitOperations.RotateLeft(low, 27) + high;
        high = BitOperations.RotateLeft(high, 19);
    }

    /// <summary>Enchaîne les entrées des journaux par numéro de séquence ; s'arrête au premier trou.</summary>
    private static Recovery? Combine(HiveBaseBlock hive, List<Log> logs)
    {
        logs.Sort((a, b) => a.Entries[0].Sequence.CompareTo(b.Entries[0].Sequence));
        var header = hive;
        if (!hive.ChecksumValid)
        {
            // En-tête perdu : seul le journal le plus récent sert, avec sa copie de l'en-tête.
            logs = [logs.MaxBy(l => l.Entries[^1].Sequence)!];
            header = logs[0].Header;
        }

        uint? last = null;
        var dataSize = header.DataSize;
        var pages = new List<Page>();
        foreach (var log in logs)
        {
            var first = log.Entries[0].Sequence;
            if (last is null ? hive.ChecksumValid && first < hive.SecondarySequence : first != last + 1)
            {
                continue;
            }

            foreach (var entry in log.Entries)
            {
                pages.AddRange(entry.Pages);
                dataSize = entry.DataSize;
                last = entry.Sequence;
            }
        }

        return last is null ? null : new Recovery(header, dataSize, pages);
    }

    private static List<Entry> ReadEntries(byte[] log, HiveBaseBlock header)
    {
        var entries = new List<Entry>();
        var expected = header.PrimarySequence;
        long position = Sector;
        while (position + EntryHeaderSize <= log.Length)
        {
            var span = log.AsSpan((int)position);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(span[4..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(span) != EntrySignature
                || size < Sector || size % Sector != 0 || size > span.Length
                || BinaryPrimitives.ReadUInt32LittleEndian(span[12..]) != expected)
            {
                break;
            }

            var dataSize = BinaryPrimitives.ReadUInt32LittleEndian(span[16..]);
            if (dataSize == 0 || dataSize % HiveBaseBlock.Size != 0
                || BinaryPrimitives.ReadUInt64LittleEndian(span[24..]) != Marvin32(span[EntryHeaderSize..(int)size])
                || BinaryPrimitives.ReadUInt64LittleEndian(span[32..]) != Marvin32(span[..32])
                || ReadPages(log, position, size, dataSize, BinaryPrimitives.ReadUInt32LittleEndian(span[20..])) is not { } pages)
            {
                break;
            }

            entries.Add(new Entry(expected, dataSize, pages));
            expected++;
            position += size;
        }

        return entries;
    }

    private static List<Page>? ReadPages(byte[] log, long entry, uint entrySize, uint dataSize, uint count)
    {
        if (EntryHeaderSize + (count * 8L) > entrySize)
        {
            return null;
        }

        var pages = new List<Page>((int)count);
        var content = EntryHeaderSize + (count * 8L);
        for (var i = 0; i < count; i++)
        {
            var reference = log.AsSpan((int)entry + EntryHeaderSize + (i * 8));
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(reference);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(reference[4..]);
            if (length == 0 || offset % Sector != 0 || length % Sector != 0 || offset + (long)length > dataSize || content + length > entrySize)
            {
                return null;
            }

            pages.Add(new Page(offset, log, (int)(entry + content), (int)length));
            content += length;
        }

        return pages;
    }

    private static List<Page>? ReadDirtyVector(byte[] log, HiveBaseBlock header)
    {
        if (log.Length < Sector + 4
            || header.DataSize == 0 || header.DataSize % HiveBaseBlock.Size != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(log.AsSpan(Sector)) != DirtyVectorSignature)
        {
            return null;
        }

        var bits = header.DataSize / Sector;
        var bitmap = Sector + 4L;
        var bitmapEnd = bitmap + ((bits + 7) / 8);
        var content = (bitmapEnd + Sector - 1) / Sector * Sector;
        if (content > log.Length)
        {
            return null;
        }

        var pages = new List<Page>();
        for (long bit = 0; bit < bits; bit++)
        {
            if ((log[bitmap + (bit / 8)] & (1 << (int)(bit % 8))) == 0)
            {
                continue;
            }

            if (content + Sector > log.Length)
            {
                return null;
            }

            pages.Add(new Page(bit * Sector, log, (int)content, Sector));
            content += Sector;
        }

        return pages;
    }
}
