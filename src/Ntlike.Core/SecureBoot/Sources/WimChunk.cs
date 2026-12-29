using System.Buffers.Binary;

namespace Ntlike.Core.SecureBoot.Sources;

/// <summary>Compression des morceaux d'un WIM.</summary>
internal enum WimCompression
{
    None,

    /// <summary>LZ77 et Huffman ([MS-XCA] 2.1) : « compression rapide » de DISM.</summary>
    Xpress,

    /// <summary>LZX ([MS-PATCH]) avec les en-têtes de blocs propres aux WIM : « compression maximale », celle des images de Microsoft.</summary>
    Lzx,
}

/// <summary>Décompression d'un morceau de WIM, chacun indépendant des autres.</summary>
internal static class WimChunk
{
    public static byte[] Decompress(WimCompression compression, byte[] data, int size, int windowSize)
    {
        var output = new byte[size];
        if (compression == WimCompression.Xpress)
        {
            Xpress(data, output);
        }
        else
        {
            new LzxDecoder(data, output, windowSize).Run();
        }

        return output;
    }

    /// <summary>Recopie d'un passage déjà écrit, qui peut se chevaucher lui-même.</summary>
    internal static int Copy(byte[] output, int at, int distance, int length)
    {
        if (distance <= 0 || distance > at || length > output.Length - at)
        {
            throw WimImage.Damaged();
        }

        for (var i = 0; i < length; i++, at++)
        {
            output[at] = output[at - distance];
        }

        return at;
    }

    private static void Xpress(byte[] data, byte[] output)
    {
        const int Symbols = 512;
        if (data.Length < Symbols / 2)
        {
            throw WimImage.Damaged();
        }

        var lengths = new byte[Symbols];
        for (var i = 0; i < Symbols; i++)
        {
            lengths[i] = (byte)((data[i / 2] >> ((i & 1) * 4)) & 0xF);
        }

        var tree = new PrefixTree(lengths);
        var bits = new WimBits(data, Symbols / 2);
        for (var at = 0; at < output.Length;)
        {
            var symbol = tree.Read(ref bits);
            if (symbol < 256)
            {
                output[at++] = (byte)symbol;
                continue;
            }

            bits.Ensure(16);
            var width = (symbol >> 4) & 0xF;
            var distance = (1 << width) | bits.Read(width);
            var length = symbol & 0xF;
            if (length == 0xF)
            {
                var more = bits.ReadByte();
                length = more == 0xFF ? bits.ReadUInt16() : length + more;
            }

            at = Copy(output, at, distance, length + 3);
        }
    }
}

/// <summary>Suite de bits par mots de 16 bits, le bit de poids fort d'abord, où des octets entiers s'intercalent. Des zéros suivent la fin.</summary>
internal ref struct WimBits(ReadOnlySpan<byte> data, int start)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private int _at = start;
    private uint _buffer;
    private int _count;

    public void Ensure(int count)
    {
        while (_count < count)
        {
            var word = _at + 2 <= _data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(_data[_at..]) : 0u;
            _at += 2;
            if (_at > _data.Length + 8)
            {
                throw WimImage.Damaged();
            }

            _buffer |= word << (16 - _count);
            _count += 16;
        }
    }

    /// <summary>Lit jusqu'à 16 bits.</summary>
    public int Read(int count)
    {
        if (count == 0)
        {
            return 0;
        }

        Ensure(count);
        var value = (int)(_buffer >> (32 - count));
        _buffer <<= count;
        _count -= count;
        return value;
    }

    public byte ReadByte() => _at < _data.Length ? _data[_at++] : throw WimImage.Damaged();

    public int ReadUInt16()
    {
        var low = ReadByte();
        return low | (ReadByte() << 8);
    }

    /// <summary>Passe au mot suivant ; s'il est déjà entamé jusqu'au bout, un mot entier est perdu (blocs LZX sans compression).</summary>
    public void Align()
    {
        if (_count == 0)
        {
            _at += 2;
        }
        else if (_count >= 16)
        {
            // Un mot d'avance dans le tampon : il revient au flux.
            _at -= 2 * ((_count - 1) / 16);
        }

        _buffer = 0;
        _count = 0;
    }

    public ReadOnlySpan<byte> ReadBytes(int count)
    {
        if (count > _data.Length - _at || _at < 0)
        {
            throw WimImage.Damaged();
        }

        var bytes = _data.Slice(_at, count);
        _at += count;
        return bytes;
    }
}

/// <summary>Code de Huffman canonique, décodé longueur par longueur.</summary>
internal sealed class PrefixTree
{
    private const int MaxLength = 16;

    private readonly int[] _counts = new int[MaxLength + 1];
    private readonly ushort[] _symbols;

    public PrefixTree(ReadOnlySpan<byte> lengths)
    {
        foreach (var length in lengths)
        {
            _counts[length <= MaxLength ? length : throw WimImage.Damaged()]++;
        }

        _symbols = new ushort[lengths.Length - _counts[0]];
        _counts[0] = 0;
        var starts = new int[MaxLength + 2];
        for (var i = 1; i <= MaxLength; i++)
        {
            starts[i + 1] = starts[i] + _counts[i];
        }

        for (var i = 0; i < lengths.Length; i++)
        {
            if (lengths[i] > 0)
            {
                _symbols[starts[lengths[i]]++] = (ushort)i;
            }
        }
    }

    public int Read(ref WimBits bits)
    {
        int code = 0, first = 0, index = 0;
        for (var length = 1; length <= MaxLength; length++)
        {
            code |= bits.Read(1);
            var count = _counts[length];
            if (code - count < first)
            {
                return _symbols[index + (code - first)];
            }

            index += count;
            first = (first + count) << 1;
            code <<= 1;
        }

        throw WimImage.Damaged();
    }
}

/// <summary>LZX des WIM : fenêtre d'un morceau, taille de bloc sur un ou dix-sept bits, sauts x86 toujours traduits.</summary>
internal sealed class LzxDecoder(byte[] data, byte[] output, int windowSize)
{
    private const int Literals = 256;
    private const int LengthSymbols = 249;
    private const int DefaultBlock = 32768;
    private const int TranslationSize = 12_000_000;

    private static readonly (int Base, int Bits)[] Slots = CreateSlots();

    private readonly byte[] _mainLengths = new byte[Literals + (8 * SlotCount(windowSize))];
    private readonly byte[] _lengthLengths = new byte[LengthSymbols];

    public void Run()
    {
        var bits = new WimBits(data, 0);
        Span<int> recent = [1, 1, 1];
        for (var at = 0; at < output.Length;)
        {
            var type = bits.Read(3);
            var size = bits.Read(1) == 1 ? DefaultBlock : windowSize >= 65536 ? (bits.Read(8) << 16) | bits.Read(16) : bits.Read(16);
            if (size == 0 || size > output.Length - at)
            {
                throw WimImage.Damaged();
            }

            if (type == 3)
            {
                bits.Align();
                for (var i = 0; i < 3; i++)
                {
                    recent[i] = BinaryPrimitives.ReadInt32LittleEndian(bits.ReadBytes(4));
                }

                bits.ReadBytes(size).CopyTo(output.AsSpan(at));
                if ((size & 1) != 0)
                {
                    bits.ReadBytes(1);
                }

                at += size;
            }
            else if (type is 1 or 2)
            {
                at = Block(ref bits, at, size, recent, isAligned: type == 2);
            }
            else
            {
                throw WimImage.Damaged();
            }
        }

        TranslateCalls();
    }

    private static int SlotCount(int window) => System.Numerics.BitOperations.Log2((uint)window) switch
    {
        <= 15 => 30,
        16 => 32,
        17 => 34,
        18 => 36,
        19 => 38,
        20 => 42,
        _ => 50,
    };

    private static (int Base, int Bits)[] CreateSlots()
    {
        var slots = new (int, int)[50];
        for (int i = 0, position = 0; i < slots.Length; i++)
        {
            var width = i < 4 ? 0 : Math.Min((i / 2) - 1, 17);
            slots[i] = (position, width);
            position += 1 << width;
        }

        return slots;
    }

    private int Block(ref WimBits bits, int at, int size, scoped Span<int> recent, bool isAligned)
    {
        PrefixTree? aligned = null;
        if (isAligned)
        {
            Span<byte> lengths = stackalloc byte[8];
            for (var i = 0; i < lengths.Length; i++)
            {
                lengths[i] = (byte)bits.Read(3);
            }

            aligned = new PrefixTree(lengths);
        }

        ReadLengths(ref bits, _mainLengths.AsSpan(0, Literals));
        ReadLengths(ref bits, _mainLengths.AsSpan(Literals));
        ReadLengths(ref bits, _lengthLengths);
        var main = new PrefixTree(_mainLengths);
        var lengthTree = new PrefixTree(_lengthLengths);
        for (var end = at + size; at < end;)
        {
            var symbol = main.Read(ref bits);
            if (symbol < Literals)
            {
                output[at++] = (byte)symbol;
                continue;
            }

            symbol -= Literals;
            var length = (symbol & 7) + 2;
            if (length == 9)
            {
                length += lengthTree.Read(ref bits);
            }

            var slot = symbol >> 3;
            int distance;
            if (slot < 3)
            {
                distance = recent[slot];
                recent[slot] = recent[0];
            }
            else
            {
                var (position, width) = Slots[slot];
                distance = position - 2;
                if (aligned is not null && width >= 3)
                {
                    distance += (width > 3 ? bits.Read(width - 3) << 3 : 0) + aligned.Read(ref bits);
                }
                else
                {
                    distance += width > 16 ? (bits.Read(width - 16) << 16) | bits.Read(16) : bits.Read(width);
                }

                recent[2] = recent[1];
                recent[1] = recent[0];
            }

            recent[0] = distance;
            at = length > end - at ? throw WimImage.Damaged() : WimChunk.Copy(output, at, distance, length);
        }

        return at;
    }

    /// <summary>Longueurs d'un code, écrites comme différences avec celles du bloc précédent.</summary>
    private static void ReadLengths(ref WimBits bits, Span<byte> lengths)
    {
        Span<byte> pre = stackalloc byte[20];
        for (var i = 0; i < pre.Length; i++)
        {
            pre[i] = (byte)bits.Read(4);
        }

        var tree = new PrefixTree(pre);
        for (var i = 0; i < lengths.Length;)
        {
            var symbol = tree.Read(ref bits);
            int count = 1, value;
            switch (symbol)
            {
                case 17:
                    (count, value) = (4 + bits.Read(4), 0);
                    break;
                case 18:
                    (count, value) = (20 + bits.Read(5), 0);
                    break;
                case 19:
                    count = 4 + bits.Read(1);
                    var delta = tree.Read(ref bits);
                    value = delta <= 16 ? (lengths[i] - delta + 17) % 17 : throw WimImage.Damaged();
                    break;
                default:
                    value = (lengths[i] - symbol + 17) % 17;
                    break;
            }

            // Une répétition peut dépasser la fin : le reste ne compte pas.
            for (; count > 0 && i < lengths.Length; count--)
            {
                lengths[i++] = (byte)value;
            }
        }
    }

    /// <summary>Rend relatives les adresses des appels x86, que la compression avait rendues absolues.</summary>
    private void TranslateCalls()
    {
        for (var i = 0; i < output.Length - 10; i++)
        {
            if (output[i] != 0xE8)
            {
                continue;
            }

            var target = output.AsSpan(i + 1, 4);
            var value = BinaryPrimitives.ReadInt32LittleEndian(target);
            if (value >= -i && value < TranslationSize)
            {
                BinaryPrimitives.WriteInt32LittleEndian(target, value >= 0 ? value - i : value + TranslationSize);
            }

            i += 4;
        }
    }
}
