using System.Buffers.Binary;

namespace Ntlike.Core.Linux.Images.Compression;

/// <summary>En-têtes du format xz.</summary>
internal static class XzFormat
{
    public const int StreamHeaderSize = 12;

    public const int CheckCrc32 = 1;

    private const int Lzma2 = 0x21;

    public static ReadOnlySpan<byte> Magic => [0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z', 0];

    internal readonly record struct StreamHeader(int Check)
    {
        /// <summary>Taille de la somme placée après chaque bloc.</summary>
        public int CheckSize => Check == 0 ? 0 : 4 << ((Check - 1) / 3);
    }

    /// <param name="Size">Taille de l'en-tête.</param>
    /// <param name="Dictionary">Taille du dictionnaire.</param>
    /// <param name="Filters">Filtres à défaire après LZMA2, dans cet ordre.</param>
    internal readonly record struct BlockHeader(int Size, long Dictionary, IReadOnlyList<XzFilter> Filters);

    public static StreamHeader ReadStreamHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < StreamHeaderSize || !data.StartsWith(Magic) || data[6] != 0 || data[7] > 15 || BinaryPrimitives.ReadUInt32LittleEndian(data[8..]) != Crc32.Compute(data.Slice(6, 2)))
        {
            throw LzmaDecoder.Damaged();
        }

        return new StreamHeader(data[7]);
    }

    public static BlockHeader ReadBlockHeader(ReadOnlySpan<byte> data)
    {
        var size = (data[0] + 1) * 4;
        if (size > data.Length || BinaryPrimitives.ReadUInt32LittleEndian(data[(size - 4)..]) != Crc32.Compute(data[..(size - 4)]))
        {
            throw LzmaDecoder.Damaged();
        }

        var flags = data[1];
        var position = 2;
        var body = data[..(size - 4)];
        if ((flags & 0x40) != 0)
        {
            ReadVariable(body, ref position);
        }

        if ((flags & 0x80) != 0)
        {
            ReadVariable(body, ref position);
        }

        var filters = new List<XzFilter>();
        var count = (flags & 3) + 1;
        for (var i = 0; i < count; i++)
        {
            var id = ReadVariable(body, ref position);
            var length = ReadVariable(body, ref position);
            if (length > (ulong)(body.Length - position))
            {
                throw LzmaDecoder.Damaged();
            }

            var properties = body.Slice(position, (int)length);
            position += (int)length;
            if (i == count - 1)
            {
                if (id != Lzma2 || properties.Length != 1 || properties[0] > 40)
                {
                    throw LzmaDecoder.Damaged();
                }

                var bits = properties[0];
                filters.Reverse();
                return new BlockHeader(size, bits == 40 ? uint.MaxValue : (2L | (uint)(bits & 1)) << (bits / 2 + 11), filters);
            }

            filters.Add(XzFilter.Create(id, properties));
        }

        throw LzmaDecoder.Damaged();
    }

    private static ulong ReadVariable(ReadOnlySpan<byte> data, ref int position)
    {
        ulong value = 0;
        for (var shift = 0; shift < 63 && position < data.Length; shift += 7)
        {
            var part = data[position++];
            value |= (ulong)(part & 0x7F) << shift;
            if (part < 0x80)
            {
                return value;
            }
        }

        throw LzmaDecoder.Damaged();
    }
}

/// <summary>
/// Filtre xz appliqué avant la compression : adresses de saut rendues absolues, ou différences. Fedora, Arch et les images de RHEL
/// compressent leurs couches avec celui de leur processeur.
/// </summary>
internal sealed class XzFilter
{
    private readonly ulong _id;
    private readonly uint _start;
    private readonly int _distance;

    private XzFilter(ulong id, uint start, int distance)
    {
        (_id, _start, _distance) = (id, start, distance);
    }

    public static XzFilter Create(ulong id, ReadOnlySpan<byte> properties) => id switch
    {
        3 when properties.Length == 1 => new XzFilter(id, 0, properties[0] + 1),
        4 or 5 or 7 or 8 or 9 or 10 when properties.Length is 0 or 4 => new XzFilter(id, properties.Length == 0 ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(properties), 0),
        _ => throw new NotSupportedException($"Filtre xz inconnu : {id}."),
    };

    /// <summary>Défait le filtre sur un bloc entier.</summary>
    public void Apply(Span<byte> data)
    {
        switch (_id)
        {
            case 3:
                for (var i = _distance; i < data.Length; i++)
                {
                    data[i] += data[i - _distance];
                }

                break;
            case 4:
                X86(data);
                break;
            case 5:
                PowerPc(data);
                break;
            case 7:
                Arm(data);
                break;
            case 8:
                Thumb(data);
                break;
            case 9:
                Sparc(data);
                break;
            case 10:
                Arm64(data);
                break;
        }
    }

    /// <summary>CALL et JMP relatifs (E8, E9) dont l'adresse absolue tient sur 25 bits signés.</summary>
    private void X86(Span<byte> data)
    {
        static bool IsSign(byte value) => value is 0 or 0xFF;
        static int Rank(uint mask) => mask switch { 1 => 1, 2 or 3 => 2, _ => 3 };

        uint previousMask = 0;
        var previousPosition = -5;
        for (var i = 0; i <= data.Length - 5; i++)
        {
            if ((data[i] & 0xFE) != 0xE8)
            {
                continue;
            }

            // Octets E8 ou E9 trouvés dans les quatre qui précèdent : l'instruction pourrait être une donnée de la précédente.
            var gap = i - previousPosition;
            previousPosition = i;
            previousMask = gap > 3 ? 0 : previousMask << (gap - 1) & 7;
            if (previousMask != 0)
            {
                var allowed = previousMask is 1 or 2 or 4;
                if (!allowed || IsSign(data[i + 4 - Rank(previousMask)]))
                {
                    previousMask = previousMask << 1 | 1;
                    continue;
                }
            }

            if (!IsSign(data[i + 4]))
            {
                previousMask = previousMask << 1 | 1;
                continue;
            }

            var value = BinaryPrimitives.ReadUInt32LittleEndian(data[(i + 1)..]);
            while (true)
            {
                value = unchecked(value - (_start + (uint)i + 5));
                if (previousMask == 0)
                {
                    break;
                }

                var shift = Rank(previousMask) * 8;
                if (!IsSign((byte)(value >> (24 - shift))))
                {
                    break;
                }

                value ^= (1u << (32 - shift)) - 1;
            }

            value &= 0x01FFFFFF;
            value |= unchecked(0u - (value & 0x01000000));
            BinaryPrimitives.WriteUInt32LittleEndian(data[(i + 1)..], value);
            i += 4;
            previousMask = 0;
        }
    }

    private void PowerPc(Span<byte> data)
    {
        for (var i = 0; i <= data.Length - 4; i += 4)
        {
            var code = BinaryPrimitives.ReadUInt32BigEndian(data[i..]);
            if ((code & 0xFC000003) == 0x48000001)
            {
                BinaryPrimitives.WriteUInt32BigEndian(data[i..], (unchecked(code - (_start + (uint)i)) & 0x03FFFFFC) | 0x48000001);
            }
        }
    }

    private void Arm(Span<byte> data)
    {
        for (var i = 0; i <= data.Length - 4; i += 4)
        {
            if (data[i + 3] == 0xEB)
            {
                var code = BinaryPrimitives.ReadUInt32LittleEndian(data[i..]) & 0x00FFFFFF;
                var target = unchecked((code << 2) - (_start + (uint)i + 8)) >> 2;
                BinaryPrimitives.WriteUInt32LittleEndian(data[i..], (target & 0x00FFFFFF) | 0xEB000000);
            }
        }
    }

    private void Thumb(Span<byte> data)
    {
        for (var i = 0; i <= data.Length - 4; i += 2)
        {
            uint high = BinaryPrimitives.ReadUInt16LittleEndian(data[i..]), low = BinaryPrimitives.ReadUInt16LittleEndian(data[(i + 2)..]);
            if ((high & 0xF800) == 0xF000 && (low & 0xF800) == 0xF800)
            {
                var target = unchecked((((high & 0x7FF) << 11 | (low & 0x7FF)) << 1) - (_start + (uint)i + 4)) >> 1;
                BinaryPrimitives.WriteUInt16LittleEndian(data[i..], (ushort)(0xF000 | (target >> 11 & 0x7FF)));
                BinaryPrimitives.WriteUInt16LittleEndian(data[(i + 2)..], (ushort)(0xF800 | (target & 0x7FF)));
                i += 2;
            }
        }
    }

    private void Sparc(Span<byte> data)
    {
        for (var i = 0; i <= data.Length - 4; i += 4)
        {
            var code = BinaryPrimitives.ReadUInt32BigEndian(data[i..]);
            if (code >> 22 is 0x100 or 0x1FF)
            {
                var target = unchecked((code << 2) - (_start + (uint)i)) >> 2;
                target = unchecked(0u - (target >> 22 & 1)) << 22 & 0x3FFFFFFF | target & 0x3FFFFF | 0x40000000;
                BinaryPrimitives.WriteUInt32BigEndian(data[i..], target);
            }
        }
    }

    /// <summary>BL, et ADRP dans une fenêtre de ±512 Mio.</summary>
    private void Arm64(Span<byte> data)
    {
        for (var i = 0; i <= data.Length - 4; i += 4)
        {
            var position = unchecked(_start + (uint)i);
            var code = BinaryPrimitives.ReadUInt32LittleEndian(data[i..]);
            if (code >> 26 == 0x25)
            {
                code = 0x94000000 | unchecked(code - (position >> 2)) & 0x03FFFFFF;
            }
            else if ((code & 0x9F000000) == 0x90000000)
            {
                var source = code >> 29 & 3 | code >> 3 & 0x001FFFFC;
                if ((unchecked(source + 0x00020000) & 0x001C0000) != 0)
                {
                    continue;
                }

                var target = unchecked(source - (position >> 12));
                code = code & 0x9000001F | (target & 3) << 29 | (target & 0x0003FFFC) << 3 | unchecked(0u - (target & 0x00020000)) & 0x00E00000;
            }
            else
            {
                continue;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(data[i..], code);
        }
    }
}

/// <summary>Somme CRC-32 (IEEE), que .NET n'offre pas sans paquet.</summary>
internal static class Crc32
{
    private static readonly uint[][] Tables = Build();

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        while (data.Length >= 8)
        {
            var low = BinaryPrimitives.ReadUInt32LittleEndian(data) ^ crc;
            var high = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            crc = Tables[7][low & 0xFF] ^ Tables[6][low >> 8 & 0xFF] ^ Tables[5][low >> 16 & 0xFF] ^ Tables[4][low >> 24]
                ^ Tables[3][high & 0xFF] ^ Tables[2][high >> 8 & 0xFF] ^ Tables[1][high >> 16 & 0xFF] ^ Tables[0][high >> 24];
            data = data[8..];
        }

        foreach (var value in data)
        {
            crc = crc >> 8 ^ Tables[0][(crc ^ value) & 0xFF];
        }

        return ~crc;
    }

    private static uint[][] Build()
    {
        var tables = Enumerable.Range(0, 8).Select(_ => new uint[256]).ToArray();
        for (uint i = 0; i < 256; i++)
        {
            var crc = i;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
            }

            tables[0][i] = crc;
        }

        for (var table = 1; table < 8; table++)
        {
            for (var i = 0; i < 256; i++)
            {
                tables[table][i] = tables[table - 1][i] >> 8 ^ tables[0][tables[table - 1][i] & 0xFF];
            }
        }

        return tables;
    }
}
