using System.Buffers.Binary;

namespace Ntlike.Core.Linux.Images.Compression;

/// <summary>Décodeur de blocs LZO1X, écrit d'après la description du flux dans la documentation du noyau Linux.</summary>
internal static class Lzo
{
    /// <summary>Décode un bloc et rend le nombre d'octets écrits.</summary>
    public static int Decode(ReadOnlySpan<byte> input, Span<byte> output)
    {
        int read = 0, written = 0;

        // Littéraux copiés par l'instruction précédente : 0 à 3, ou 4 pour une longue suite.
        var state = 0;
        if (input.Length > 0 && input[0] > 17)
        {
            var count = input[read++] - 17;
            Copy(input, ref read, output, ref written, count);
            state = Math.Min(count, 4);
        }

        while (true)
        {
            int code = Byte(input, ref read);
            int length, distance, next;
            switch (code)
            {
                case < 16 when state == 0:
                    Copy(input, ref read, output, ref written, 3 + (code != 0 ? code : 15 + Extra(input, ref read)));
                    state = 4;
                    continue;
                case < 16:
                    length = state == 4 ? 3 : 2;
                    distance = (Byte(input, ref read) << 2) + (code >> 2) + (state == 4 ? 2049 : 1);
                    next = code & 3;
                    break;
                case < 64:
                    var mask = code < 32 ? 7 : 31;
                    length = 2 + ((code & mask) != 0 ? code & mask : mask + Extra(input, ref read));
                    int word = Byte(input, ref read) | Byte(input, ref read) << 8;
                    distance = (word >> 2) + (code < 32 ? 16384 + ((code & 8) << 11) : 1);
                    next = word & 3;
                    if (distance == 16384 && code < 32)
                    {
                        return written;
                    }

                    break;
                default:
                    length = code < 128 ? 3 + (code >> 5 & 1) : 5 + (code >> 5 & 3);
                    distance = (Byte(input, ref read) << 3) + (code >> 2 & 7) + 1;
                    next = code & 3;
                    break;
            }

            Lz4.Repeat(output, ref written, distance, length);
            Copy(input, ref read, output, ref written, next);
            state = next;
        }
    }

    private static byte Byte(ReadOnlySpan<byte> input, ref int read) => read < input.Length ? input[read++] : throw LzmaDecoder.Damaged();

    private static int Extra(ReadOnlySpan<byte> input, ref int read)
    {
        var length = 0;
        while (true)
        {
            var value = Byte(input, ref read);
            if (value != 0)
            {
                return length + value;
            }

            length += 255;
        }
    }

    private static void Copy(ReadOnlySpan<byte> input, ref int read, Span<byte> output, ref int written, int count)
    {
        if (count > input.Length - read || count > output.Length - written)
        {
            throw LzmaDecoder.Damaged();
        }

        input.Slice(read, count).CopyTo(output[written..]);
        read += count;
        written += count;
    }
}
