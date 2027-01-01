using System.Buffers.Binary;
using System.Text;

namespace Ntlike.Core.PostSetup;

/// <summary>
/// Table <c>Property</c> et résumé d'un paquet Windows Installer (.msi), lus sans msi.dll : fichier composé OLE (MS-CFB), réserve de
/// chaînes, puis table rangée par colonnes.
/// </summary>
public static class MsiDatabase
{
    private const uint EndOfChain = 0xFFFFFFFE;
    private const int MaxStream = 64 * 1024 * 1024;
    private const string Summary = "\u0005SummaryInformation";
    private const string NameAlphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz._";
    private static readonly byte[] Signature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    /// <summary>Propriétés (ProductName, ProductCode…) et résumé du paquet ; <see cref="MsiPackage.Unknown"/> si le fichier n'est pas un .msi lisible.</summary>
    public static MsiPackage Read(Stream file)
    {
        ArgumentNullException.ThrowIfNull(file);
        try
        {
            var streams = new CompoundFile(file).ReadStreams("_StringPool", "_StringData", "Property", Summary);
            return streams.TryGetValue("_StringPool", out var pool) && streams.TryGetValue("_StringData", out var data) && streams.TryGetValue("Property", out var table)
                ? new MsiPackage(
                    ReadPropertyTable(table, ReadStrings(pool, data, out var wide), wide),
                    streams.TryGetValue(Summary, out var summary) ? ReadWordCount(summary) : 0)
                : MsiPackage.Unknown;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException or NotSupportedException or OverflowException or IndexOutOfRangeException)
        {
            return MsiPackage.Unknown;
        }
    }

    /// <summary>« Word Count », propriété 15 du résumé (MS-OLEPS) ; 0 si elle manque.</summary>
    private static int ReadWordCount(byte[] summary)
    {
        const int WordCount = 15;
        const int Int32 = 3;
        if (Number(44) is not { } section || Number(section + 4L) is not { } count)
        {
            return 0;
        }

        for (var i = 0L; i < count; i++)
        {
            if (Number(section + 8 + (i * 8)) is not { } id)
            {
                return 0;
            }

            if (id == WordCount && Number(section + 12 + (i * 8)) is { } offset && Number((long)section + offset) == Int32)
            {
                return Number((long)section + offset + 4) ?? 0;
            }
        }

        return 0;

        int? Number(long position) => position >= 0 && position + 4 <= summary.Length ? BinaryPrimitives.ReadInt32LittleEndian(summary.AsSpan((int)position)) : null;
    }

    /// <summary>Chaînes numérotées à partir de 1. L'en-tête donne la page de codes et la taille des numéros (2 ou 3 octets).</summary>
    private static List<string> ReadStrings(byte[] pool, byte[] data, out bool wide)
    {
        var codePage = BinaryPrimitives.ReadUInt16LittleEndian(pool);
        wide = (BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(2)) & 0x8000) != 0;
        var encoding = codePage switch
        {
            0 => Encoding.Latin1,
            65001 => Encoding.UTF8,
            _ => CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.Latin1,
        };

        var strings = new List<string> { string.Empty };
        var offset = 0;
        for (var i = 4; i + 4 <= pool.Length; i += 4)
        {
            int length = BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(i));
            int references = BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(i + 2));
            if (length == 0 && references != 0 && i + 8 <= pool.Length)
            {
                // Chaîne de 64 Kio ou plus : la longueur occupe l'entrée suivante.
                i += 4;
                length = BinaryPrimitives.ReadInt32LittleEndian(pool.AsSpan(i));
            }

            if (length < 0 || offset + length > data.Length)
            {
                break;
            }

            strings.Add(encoding.GetString(data, offset, length));
            offset += length;
        }

        return strings;
    }

    private static Dictionary<string, string> ReadPropertyTable(byte[] table, List<string> strings, bool wide)
    {
        var size = wide ? 3 : 2;
        var rows = table.Length / (size * 2);
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var row = 0; row < rows; row++)
        {
            properties[Text(row)] = Text(rows + row);
        }

        return properties;

        string Text(int cell)
        {
            var index = BinaryPrimitives.ReadUInt16LittleEndian(table.AsSpan(cell * size)) + (wide ? table[(cell * size) + 2] << 16 : 0);
            return index < strings.Count ? strings[index] : string.Empty;
        }
    }

    /// <summary>Nom de table d'un flux : deux caractères par unité UTF-16, précédés de U+4840.</summary>
    internal static string? DecodeTableName(string name)
    {
        if (name.Length == 0 || name[0] != '\u4840')
        {
            return null;
        }

        var text = new StringBuilder();
        foreach (var c in name.Skip(1))
        {
            switch (c)
            {
                case >= '\u3800' and < '\u4800':
                    text.Append(NameAlphabet[(c - 0x3800) & 0x3F]).Append(NameAlphabet[(c - 0x3800) >> 6]);
                    break;
                case >= '\u4800' and < '\u4840':
                    text.Append(NameAlphabet[c - 0x4800]);
                    break;
                default:
                    text.Append(c);
                    break;
            }
        }

        return text.ToString();
    }

    /// <summary>Lecture minimale d'un fichier composé : répertoire, chaînes de secteurs et petits flux.</summary>
    private sealed class CompoundFile
    {
        private readonly Stream _file;
        private readonly int _sectorSize;
        private readonly int _miniSectorSize;
        private readonly uint _miniCutoff;
        private readonly uint _directoryStart;
        private readonly uint _miniFatStart;
        private readonly List<uint> _fatSectors = [];
        private readonly Dictionary<uint, byte[]> _fatCache = [];

        public CompoundFile(Stream file)
        {
            _file = file;
            var header = Read(0, 512);
            if (!header.AsSpan(0, 8).SequenceEqual(Signature))
            {
                throw new InvalidDataException();
            }

            _sectorSize = 1 << BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(30));
            _miniSectorSize = 1 << BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(32));
            if (_sectorSize is not (512 or 4096) || _miniSectorSize != 64)
            {
                throw new InvalidDataException();
            }

            _directoryStart = UInt(header, 48);
            _miniCutoff = UInt(header, 56);
            _miniFatStart = UInt(header, 60);
            for (var i = 76; i < 512; i += 4)
            {
                AddFatSector(UInt(header, i));
            }

            var seen = new HashSet<uint>();
            for (var next = UInt(header, 68); next < EndOfChain && seen.Add(next);)
            {
                var sector = ReadSector(next);
                for (var i = 0; i < _sectorSize - 4; i += 4)
                {
                    AddFatSector(UInt(sector, i));
                }

                next = UInt(sector, _sectorSize - 4);
            }
        }

        public Dictionary<string, byte[]> ReadStreams(params string[] tables)
        {
            var directory = ReadChain(_directoryStart, MaxStream);
            var found = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            byte[]? miniStream = null;
            byte[]? miniFat = null;
            for (var entry = 0; entry + 128 <= directory.Length; entry += 128)
            {
                var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(directory.AsSpan(entry + 64));
                if (directory[entry + 66] != 2 || nameLength is < 2 or > 64)
                {
                    continue;
                }

                var stored = Encoding.Unicode.GetString(directory, entry, nameLength - 2);
                var name = DecodeTableName(stored) ?? stored;
                if (!tables.Contains(name))
                {
                    continue;
                }

                var start = UInt(directory, entry + 116);
                var size = UInt(directory, entry + 120);
                if (size > MaxStream)
                {
                    throw new InvalidDataException();
                }

                if (size >= _miniCutoff)
                {
                    found[name] = Trim(ReadChain(start, (int)size), (int)size);
                    continue;
                }

                // Petit flux : rangé par blocs de 64 octets dans le flux de l'entrée racine.
                miniStream ??= ReadChain(UInt(directory, 116), MaxStream);
                miniFat ??= ReadChain(_miniFatStart, MaxStream);
                found[name] = ReadMini(miniStream, miniFat, start, (int)size);
            }

            return found;
        }

        private byte[] ReadMini(byte[] stream, byte[] fat, uint sector, int size)
        {
            var result = new byte[size];
            for (var offset = 0; offset < size; offset += _miniSectorSize)
            {
                var position = checked((int)sector * _miniSectorSize);
                stream.AsSpan(position, Math.Min(_miniSectorSize, size - offset)).CopyTo(result.AsSpan(offset));
                sector = UInt(fat, checked((int)sector * 4));
            }

            return result;
        }

        private byte[] ReadChain(uint sector, int limit)
        {
            using var result = new MemoryStream();
            var seen = new HashSet<uint>();
            while (sector < EndOfChain && result.Length < limit)
            {
                if (!seen.Add(sector))
                {
                    throw new InvalidDataException();
                }

                result.Write(ReadSector(sector));
                sector = NextSector(sector);
            }

            return result.ToArray();
        }

        private uint NextSector(uint sector)
        {
            var perSector = (uint)_sectorSize / 4;
            var index = (int)(sector / perSector);
            if (!_fatCache.TryGetValue((uint)index, out var fat))
            {
                fat = ReadSector(_fatSectors[index]);
                _fatCache[(uint)index] = fat;
            }

            return UInt(fat, (int)(sector % perSector) * 4);
        }

        private void AddFatSector(uint sector)
        {
            if (sector < EndOfChain)
            {
                _fatSectors.Add(sector);
            }
        }

        private byte[] ReadSector(uint sector) => Read(((long)sector + 1) * _sectorSize, _sectorSize);

        private byte[] Read(long position, int count)
        {
            var buffer = new byte[count];
            _file.Position = position;

            // Le dernier secteur d'un fichier peut être incomplet.
            _file.ReadAtLeast(buffer, count, throwOnEndOfStream: position + count <= _file.Length || position >= _file.Length);
            return buffer;
        }

        private static byte[] Trim(byte[] data, int size) => data.Length > size ? data[..size] : data;

        private static uint UInt(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
    }
}
