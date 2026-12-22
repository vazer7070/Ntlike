using System.Buffers.Binary;

namespace Ntlike.Core.Linux.Images.Compression;

/// <summary>Décodeur de blocs LZ4, écrit d'après la description du format.</summary>
internal static class Lz4
{
    /// <summary>Décode un bloc et rend le nombre d'octets écrits.</summary>
    /// <param name="input">Bloc.</param>
    /// <param name="output">Sortie.</param>
    /// <param name="truncate">S'arrête sans erreur quand la sortie est pleine.</param>
    public static int Decode(ReadOnlySpan<byte> input, Span<byte> output, bool truncate = false)
    {
        int read = 0, written = 0;
        while (read < input.Length)
        {
            int token = input[read++];
            var literals = Length(input, ref read, token >> 4);
            if (literals > input.Length - read)
            {
                throw LzmaDecoder.Damaged();
            }

            if (literals > output.Length - written)
            {
                if (!truncate)
                {
                    throw LzmaDecoder.Damaged();
                }

                input.Slice(read, output.Length - written).CopyTo(output[written..]);
                return output.Length;
            }

            input.Slice(read, literals).CopyTo(output[written..]);
            read += literals;
            written += literals;
            if (read == input.Length || truncate && written == output.Length)
            {
                return written;
            }

            if (input.Length - read < 2)
            {
                throw LzmaDecoder.Damaged();
            }

            int distance = BinaryPrimitives.ReadUInt16LittleEndian(input[read..]);
            read += 2;
            var length = Length(input, ref read, token & 15) + 4;
            if (length > output.Length - written)
            {
                if (!truncate)
                {
                    throw LzmaDecoder.Damaged();
                }

                length = output.Length - written;
            }

            Repeat(output, ref written, distance, length);
        }

        return written;
    }

    private static int Length(ReadOnlySpan<byte> input, ref int read, int length)
    {
        if (length == 15)
        {
            byte more;
            do
            {
                if (read >= input.Length)
                {
                    throw LzmaDecoder.Damaged();
                }

                more = input[read++];
                length += more;
            }
            while (more == 255);
        }

        return length;
    }

    /// <summary>Recopie <paramref name="length"/> octets pris <paramref name="distance"/> plus tôt ; les deux zones peuvent se recouvrir.</summary>
    internal static void Repeat(Span<byte> output, ref int written, int distance, int length)
    {
        if (distance == 0 || distance > written || length > output.Length - written)
        {
            throw LzmaDecoder.Damaged();
        }

        var source = written - distance;
        if (distance >= length)
        {
            output.Slice(source, length).CopyTo(output[written..]);
            written += length;
            return;
        }

        for (; length > 0; length--)
        {
            output[written++] = output[source++];
        }
    }
}
