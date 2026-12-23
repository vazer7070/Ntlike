using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using ZstdSharp;

namespace Ntlike.Core.Linux.Images.Compression;

/// <summary>Compression des blocs d'un système de fichiers, avec les numéros de squashfs.</summary>
internal enum BlockCompression
{
    None = 0,
    Gzip = 1,
    Lzma = 2,
    Lzo = 3,
    Xz = 4,
    Lz4 = 5,
    Zstd = 6,

    /// <summary>Deflate sans en-tête (erofs).</summary>
    Deflate = 100,

    /// <summary>LZMA dont le premier octet porte les réglages (erofs).</summary>
    MicroLzma = 101,
}

/// <summary>Décompression de petits blocs entiers, depuis plusieurs fils à la fois.</summary>
internal sealed class BlockCodec : IDisposable
{
    private readonly ConcurrentBag<XzBlockDecoder> _xz = [];
    private readonly ConcurrentBag<LzmaDecoder> _lzma = [];
    private readonly ConcurrentBag<Decompressor> _zstd = [];

    /// <summary>Décompresse un bloc et rend le nombre d'octets écrits au début de <paramref name="output"/>.</summary>
    /// <param name="compression">Compression.</param>
    /// <param name="input">Bloc.</param>
    /// <param name="offset">Début du bloc dans <paramref name="input"/>.</param>
    /// <param name="count">Taille du bloc.</param>
    /// <param name="output">Sortie ; un bloc plus long est refusé, ou coupé avec <paramref name="truncate"/>.</param>
    /// <param name="truncate">Ne décode que le début du bloc.</param>
    /// <exception cref="InvalidDataException">Bloc abîmé.</exception>
    public int Decode(BlockCompression compression, byte[] input, int offset, int count, byte[] output, bool truncate = false)
    {
        var data = input.AsSpan(offset, count);
        try
        {
            return compression switch
            {
                BlockCompression.Gzip => Inflate(new ZLibStream(new MemoryStream(input, offset, count), CompressionMode.Decompress), output, truncate),
                BlockCompression.Deflate => Inflate(new DeflateStream(new MemoryStream(input, offset, count), CompressionMode.Decompress), output, truncate),
                BlockCompression.Xz => With(_xz, () => new XzBlockDecoder(), data, output, static (decoder, input, output) => decoder.Decode(input, output)),
                BlockCompression.Lzma => With(_lzma, () => new LzmaDecoder(), data, output, DecodeLzma),
                BlockCompression.MicroLzma => With(_lzma, () => new LzmaDecoder(), data, output, DecodeMicroLzma),
                BlockCompression.Lz4 => Lz4.Decode(data, output, truncate),
                BlockCompression.Lzo => Lzo.Decode(data, output),
                BlockCompression.Zstd when truncate => Inflate(new DecompressionStream(new MemoryStream(input, offset, count)), output, truncate),
                BlockCompression.Zstd => With(_zstd, () => new Decompressor(), data, output, static (decoder, input, output) => decoder.Unwrap(input, output)),
                _ => throw new NotSupportedException($"Compression inconnue : {(int)compression}."),
            };
        }
        catch (Exception ex) when (ex is ZstdException or IndexOutOfRangeException or ArgumentException)
        {
            throw new InvalidDataException("Données compressées abîmées.", ex);
        }
    }

    public void Dispose()
    {
        while (_zstd.TryTake(out var decoder))
        {
            decoder.Dispose();
        }
    }

    private delegate int BlockDecoder<in T>(T decoder, ReadOnlySpan<byte> input, byte[] output);

    private static int With<T>(ConcurrentBag<T> pool, Func<T> create, ReadOnlySpan<byte> input, byte[] output, BlockDecoder<T> decode)
    {
        var decoder = pool.TryTake(out var known) ? known : create();
        var length = decode(decoder, input, output);
        pool.Add(decoder);
        return length;
    }

    private static int Inflate(Stream stream, byte[] output, bool truncate)
    {
        using (stream)
        {
            var length = stream.ReadAtLeast(output, output.Length, throwOnEndOfStream: false);
            return truncate || length < output.Length || stream.ReadByte() < 0 ? length : throw LzmaDecoder.Damaged();
        }
    }

    /// <summary>Format « .lzma » : réglages, taille du dictionnaire, taille du contenu.</summary>
    private static int DecodeLzma(LzmaDecoder decoder, ReadOnlySpan<byte> input, byte[] output)
    {
        if (input.Length < 18 || BinaryPrimitives.ReadUInt64LittleEndian(input[5..]) is var size && size > (ulong)output.Length)
        {
            throw LzmaDecoder.Damaged();
        }

        decoder.SetProperties(input[0]);
        decoder.Decode(input[13..], output, 0, 0, (int)size);
        return (int)size;
    }

    private static int DecodeMicroLzma(LzmaDecoder decoder, ReadOnlySpan<byte> input, byte[] output)
    {
        if (input.Length == 0)
        {
            throw LzmaDecoder.Damaged();
        }

        decoder.SetProperties((byte)~input[0]);
        decoder.Decode(input, output, 0, 0, output.Length);
        return output.Length;
    }
}
