using System.Buffers.Binary;
using System.Text;
using Ntlike.Core.Linux.Images.FileSystems;

namespace Ntlike.Core.SecureBoot.Sources;

/// <summary>Fichier d'une image WIM.</summary>
/// <param name="Path">Chemin depuis la racine, avec des « / ».</param>
internal sealed record WimFile(string Path, long Size, byte[] Hash);

/// <summary>
/// Fichier WIM lu sans DISM ni montage : liste et contenu des fichiers d'une image (sans compression, XPRESS ou LZX). La compression solide des ESD
/// (LZMS) n'est pas lue. Le contenu n'est pas fiable : chaque position est contrôlée.
/// </summary>
internal sealed class WimImage : IDisposable
{
    private const int HeaderSize = 208;
    private const int BlobSize = 50;
    private const int EntrySize = 102;
    private const int MaxMetadata = 1 << 30;
    private const int MaxDepth = 128;

    private readonly ImageSource _source;
    private readonly int _chunkSize;
    private readonly WimCompression _compression;
    private readonly List<Resource> _metadata = [];
    private readonly Dictionary<string, Resource> _blobs = new(StringComparer.Ordinal);

    /// <summary>Partie d'un jeu de .swm qui n'est pas la première.</summary>
    public static bool IsLaterPart(ImageSource source) => source.Length >= HeaderSize && BinaryPrimitives.ReadUInt16LittleEndian(source.Read(40, 2)) > 1;

    /// <param name="source">Contenu ; fermé avec l'image.</param>
    /// <exception cref="InvalidDataException">Ce n'est pas un WIM, ou il est abîmé.</exception>
    /// <exception cref="NotSupportedException">Compression solide, ou fichier en plusieurs parties.</exception>
    public WimImage(ImageSource source)
    {
        _source = source;
        var header = source.Read(0, HeaderSize);
        if (!header.AsSpan().StartsWith("MSWIM\0\0\0"u8))
        {
            throw new InvalidDataException("Ce fichier n'est pas une image WIM.");
        }

        var flags = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16));
        _chunkSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(20));
        _compression = (flags & 0x2) == 0 ? WimCompression.None
            : (flags & 0x4_0000) != 0 ? WimCompression.Lzx
            : (flags & 0x2_0000) != 0 ? WimCompression.Xpress
            : throw new NotSupportedException("Image ESD (compression solide) : non lue.");
        if (_chunkSize == 0)
        {
            _chunkSize = 1 << 15;
        }

        if (_compression != WimCompression.None && (_chunkSize < 1 << 12 || _chunkSize > 1 << 21 || !System.Numerics.BitOperations.IsPow2(_chunkSize)))
        {
            throw Damaged();
        }

        if (BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(42)) > 1)
        {
            throw new NotSupportedException("Image en plusieurs parties (SWM) : non lue.");
        }

        Count = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(44));
        var table = ReadAll(Header(header.AsSpan(48)), int.MaxValue);
        for (var at = 0; at + BlobSize <= table.Length; at += BlobSize)
        {
            var resource = Header(table.AsSpan(at));
            if (resource.IsMetadata)
            {
                _metadata.Add(resource);
            }
            else
            {
                _blobs[Convert.ToHexString(table.AsSpan(at + 30, 20))] = resource;
            }
        }

        if (_metadata.Count < Count)
        {
            throw Damaged();
        }
    }

    /// <summary>Nombre d'images.</summary>
    public int Count { get; }

    /// <summary>Fichiers d'une image dont le dossier est accepté.</summary>
    /// <param name="index">Numéro de l'image, à partir de 1.</param>
    /// <param name="enters">Dossiers à parcourir (chemin avec des « / ») ; null = tous.</param>
    public IEnumerable<WimFile> Files(int index, Func<string, bool>? enters = null)
    {
        if (index < 1 || index > Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        var data = ReadAll(_metadata[index - 1], MaxMetadata);
        var security = data.Length >= 8 ? BinaryPrimitives.ReadUInt32LittleEndian(data) : throw Damaged();
        var root = (Math.Max(security, 8L) + 7) & ~7L;
        return Walk(data, UInt64(data, root + 16), string.Empty, enters, 0);
    }

    /// <summary>Contenu d'un fichier, où l'on peut se déplacer.</summary>
    public ImageSource Open(WimFile file) => file.Size == 0 ? new WimResource(_source, new Resource(0, 0, 0, 0), WimCompression.None, _chunkSize)
        : _blobs.TryGetValue(Convert.ToHexString(file.Hash), out var blob) ? Open(blob)
        : throw Damaged();

    public void Dispose() => _source.Dispose();

    internal static InvalidDataException Damaged() => new("Image WIM abîmée.");

    private IEnumerable<WimFile> Walk(byte[] data, long offset, string parent, Func<string, bool>? enters, int depth)
    {
        if (depth > MaxDepth)
        {
            throw Damaged();
        }

        while (offset > 0)
        {
            var length = UInt64(data, offset);
            if (length <= 8)
            {
                yield break;
            }

            if (length < EntrySize || offset > data.Length - EntrySize)
            {
                throw Damaged();
            }

            var entry = data.AsSpan((int)offset, EntrySize);
            var attributes = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            var children = BinaryPrimitives.ReadInt64LittleEndian(entry[16..]);
            var hash = entry.Slice(64, 20).ToArray();
            var streams = BinaryPrimitives.ReadUInt16LittleEndian(entry[96..]);
            var nameSize = BinaryPrimitives.ReadUInt16LittleEndian(entry[100..]);
            var name = Encoding.Unicode.GetString(Span(data, offset + EntrySize, nameSize));
            var path = parent.Length == 0 ? name : parent + "/" + name;
            var next = offset + ((length + 7) & ~7L);
            for (var i = 0; i < streams; i++)
            {
                // Flux supplémentaires : celui qui n'a pas de nom est le contenu, quand l'entrée ne le porte pas.
                var size = UInt64(data, next);
                if (size < 38)
                {
                    throw Damaged();
                }

                if (BinaryPrimitives.ReadUInt16LittleEndian(Span(data, next + 36, 2)) == 0 && hash.AsSpan().IndexOfAnyExcept((byte)0) < 0)
                {
                    hash = Span(data, next + 16, 20).ToArray();
                }

                next += (size + 7) & ~7L;
            }

            const uint Directory = 0x10;
            const uint ReparsePoint = 0x400;
            if ((attributes & ReparsePoint) == 0)
            {
                if ((attributes & Directory) == 0)
                {
                    yield return new WimFile(path, _blobs.TryGetValue(Convert.ToHexString(hash), out var blob) ? blob.Size : 0, hash);
                }
                else if (children > 0 && (enters is null || enters(path)))
                {
                    foreach (var file in Walk(data, children, path, enters, depth + 1))
                    {
                        yield return file;
                    }
                }
            }

            offset = next;
        }
    }

    private byte[] ReadAll(Resource resource, int limit) => resource.Size <= limit ? Open(resource).Read(0, (int)resource.Size) : throw Damaged();

    private WimResource Open(Resource resource) =>
        resource.IsSolid
            ? throw new NotSupportedException("Image ESD (compression solide) : non lue.")
            : new WimResource(_source, resource, resource.IsCompressed ? _compression : WimCompression.None, _chunkSize);

    private static Resource Header(ReadOnlySpan<byte> data)
    {
        var packed = BinaryPrimitives.ReadUInt64LittleEndian(data);
        return new Resource(
            BinaryPrimitives.ReadInt64LittleEndian(data[8..]), (long)(packed & 0x00FF_FFFF_FFFF_FFFF), BinaryPrimitives.ReadInt64LittleEndian(data[16..]), (byte)(packed >> 56));
    }

    private static long UInt64(byte[] data, long offset) => BinaryPrimitives.ReadInt64LittleEndian(Span(data, offset, 8));

    private static Span<byte> Span(byte[] data, long offset, int length) =>
        offset >= 0 && offset <= data.Length - length ? data.AsSpan((int)offset, length) : throw Damaged();

    internal sealed record Resource(long Offset, long StoredSize, long Size, byte Flags)
    {
        public bool IsMetadata => (Flags & 0x02) != 0;

        public bool IsCompressed => (Flags & 0x04) != 0;

        public bool IsSolid => (Flags & 0x10) != 0;
    }
}

/// <summary>Ressource d'un WIM, décompressée morceau par morceau : une image contenue dans une autre se lit sans copie.</summary>
internal sealed class WimResource : ImageSource
{
    private readonly ImageSource _source;
    private readonly WimImage.Resource _resource;
    private readonly WimCompression _compression;
    private readonly int _chunkSize;
    private readonly long[] _chunks;
    private readonly Lock _lock = new();
    private long _cached = -1;
    private byte[] _cache = [];

    public WimResource(ImageSource source, WimImage.Resource resource, WimCompression compression, int chunkSize)
    {
        if (resource.Size < 0 || resource.Offset < 0 || resource.StoredSize < 0 || resource.Offset > source.Length - resource.StoredSize
            || (compression == WimCompression.None && resource.StoredSize < resource.Size))
        {
            throw WimImage.Damaged();
        }

        (_source, _resource, _compression, _chunkSize) = (source, resource, compression, chunkSize);
        _chunks = [];
        if (compression == WimCompression.None || resource.Size == 0)
        {
            return;
        }

        // Table des morceaux : position de chacun après le premier, comptée depuis la fin de la table.
        var count = (resource.Size + chunkSize - 1) / chunkSize;
        var width = resource.Size > uint.MaxValue ? 8 : 4;
        var tableSize = (count - 1) * width;
        if (tableSize > resource.StoredSize)
        {
            throw WimImage.Damaged();
        }

        var table = source.Read(resource.Offset, (int)tableSize);
        var start = resource.Offset + tableSize;
        _chunks = new long[count + 1];
        _chunks[0] = start;
        for (var i = 1; i < count; i++)
        {
            var at = table.AsSpan((i - 1) * width);
            _chunks[i] = start + (width == 8 ? BinaryPrimitives.ReadInt64LittleEndian(at) : BinaryPrimitives.ReadUInt32LittleEndian(at));
        }

        _chunks[count] = resource.Offset + resource.StoredSize;
    }

    public override long Length => _resource.Size;

    public override void Read(long offset, Span<byte> buffer)
    {
        Check(offset, buffer.Length);
        if (_compression == WimCompression.None)
        {
            _source.Read(_resource.Offset + offset, buffer);
            return;
        }

        lock (_lock)
        {
            while (buffer.Length > 0)
            {
                var chunk = offset / _chunkSize;
                if (_cached != chunk)
                {
                    _cache = Chunk(chunk);
                    _cached = chunk;
                }

                var part = _cache.AsSpan((int)(offset % _chunkSize));
                part = part[..Math.Min(part.Length, buffer.Length)];
                part.CopyTo(buffer);
                buffer = buffer[part.Length..];
                offset += part.Length;
            }
        }
    }

    private byte[] Chunk(long index)
    {
        var size = (int)Math.Min(_chunkSize, _resource.Size - (index * _chunkSize));
        var stored = _chunks[index + 1] - _chunks[index];
        if (stored <= 0 || stored > size)
        {
            throw WimImage.Damaged();
        }

        var data = _source.Read(_chunks[index], (int)stored);

        // Un morceau qui ne se compresse pas est gardé tel quel.
        return stored == size ? data : WimChunk.Decompress(_compression, data, size, _chunkSize);
    }
}
