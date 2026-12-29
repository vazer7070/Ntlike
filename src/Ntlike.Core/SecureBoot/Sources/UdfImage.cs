using System.Buffers.Binary;
using System.Text;
using Ntlike.Core.Linux.Images.FileSystems;

namespace Ntlike.Core.SecureBoot.Sources;

/// <summary>
/// Image UDF en lecture seule, sans montage (ECMA-167, une partition physique) : les ISO de Windows y rangent tous leurs fichiers, et rien dans leur
/// partie ISO 9660. Les partitions virtuelles ou de métadonnées des disques gravés ne sont pas lues.
/// </summary>
internal sealed class UdfImage
{
    private const int Block = 2048;
    private const int MaxDepth = 64;
    private const int MaxDirectory = 64 * 1024 * 1024;
    private const int MaxExtents = 1 << 20;

    private readonly ImageSource _source;
    private readonly long _partition;
    private readonly Address _root;

    private UdfImage(ImageSource source)
    {
        _source = source;
        var anchor = source.Read(256L * Block, Block);
        if (Tag(anchor) != 2)
        {
            throw Damaged();
        }

        var size = BinaryPrimitives.ReadUInt32LittleEndian(anchor.AsSpan(16));
        var start = BinaryPrimitives.ReadUInt32LittleEndian(anchor.AsSpan(20));
        long? partition = null;
        Address? files = null;
        for (var i = 0; i < Math.Min(size / Block, 64) && (partition is null || files is null); i++)
        {
            var descriptor = source.Read((start + (long)i) * Block, Block);
            switch (Tag(descriptor))
            {
                case 5:
                    partition ??= BinaryPrimitives.ReadUInt32LittleEndian(descriptor.AsSpan(188));
                    break;
                case 6 when BinaryPrimitives.ReadUInt32LittleEndian(descriptor.AsSpan(212)) == Block && descriptor[440] == 1:
                    files ??= Long(descriptor.AsSpan(248));
                    break;
                case 6:
                    throw new NotSupportedException("Disque UDF à partition virtuelle : non lu.");
                case 8:
                    i = 64;
                    break;
            }
        }

        _partition = partition ?? throw Damaged();
        var set = ReadBlock((files ?? throw Damaged()).Block);
        if (Tag(set) != 256)
        {
            throw Damaged();
        }

        _root = Long(set.AsSpan(400));
    }

    /// <summary>Lit une image UDF ; null si le fichier n'en est pas une.</summary>
    /// <exception cref="NotSupportedException">Forme d'UDF qui n'est pas lue.</exception>
    public static UdfImage? Open(ImageSource source)
    {
        try
        {
            return new UdfImage(source);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>Fichiers, avec leur chemin en « / ».</summary>
    public IEnumerable<(string Path, long Size, Func<ImageSource> Open)> Files(Func<string, bool>? enters = null) => Walk(_root, string.Empty, enters, 0);

    private IEnumerable<(string Path, long Size, Func<ImageSource> Open)> Walk(Address folder, string parent, Func<string, bool>? enters, int depth)
    {
        var content = Entry(folder);
        if (depth > MaxDepth || content.Length > MaxDirectory)
        {
            throw Damaged();
        }

        var data = content.Read(0, (int)content.Length);
        for (var at = 0; at + 38 <= data.Length;)
        {
            if (Tag(data.AsSpan(at)) != 257)
            {
                throw Damaged();
            }

            var kind = data[at + 18];
            int nameSize = data[at + 19];
            var icb = Long(data.AsSpan(at + 20));
            int use = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 36));
            var nameAt = at + 38 + use;
            if (nameAt + nameSize > data.Length)
            {
                throw Damaged();
            }

            const int Directory = 2;
            const int DeletedOrParent = 4 | 8;
            if ((kind & DeletedOrParent) == 0 && nameSize > 1)
            {
                var text = data.AsSpan(nameAt + 1, nameSize - 1);
                var name = data[nameAt] == 16 ? Encoding.BigEndianUnicode.GetString(text) : Encoding.Latin1.GetString(text);
                var path = parent.Length == 0 ? name : parent + "/" + name;
                if ((kind & Directory) == 0)
                {
                    var file = Entry(icb);
                    yield return (path, file.Length, () => file);
                }
                else if (enters is null || enters(path))
                {
                    foreach (var file in Walk(icb, path, enters, depth + 1))
                    {
                        yield return file;
                    }
                }
            }

            at += (38 + use + nameSize + 3) & ~3;
        }
    }

    /// <summary>Contenu décrit par une entrée de fichier.</summary>
    private ImageSource Entry(Address address)
    {
        var entry = ReadBlock(address.Block);
        var (attributes, allocation) = Tag(entry) switch
        {
            261 => (168, 176),
            266 => (208, 216),
            _ => throw Damaged(),
        };
        var length = BinaryPrimitives.ReadInt64LittleEndian(entry.AsSpan(56));
        var at = allocation + BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(attributes));
        var size = BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(attributes + 4));
        if (at < allocation || size < 0 || at > entry.Length - size || length < 0)
        {
            throw Damaged();
        }

        var form = BinaryPrimitives.ReadUInt16LittleEndian(entry.AsSpan(34)) & 7;
        if (form == 3)
        {
            return length <= size ? _source.Slice(((_partition + address.Block) * Block) + at, length) : throw Damaged();
        }

        var width = form switch { 0 => 8, 1 => 16, _ => throw Damaged() };
        var extents = new List<(long Offset, long Length)>();
        var list = entry.AsMemory(at, size);
        for (long read = 0; list.Length >= width && read < length;)
        {
            var item = list.Span;
            var value = BinaryPrimitives.ReadUInt32LittleEndian(item);
            var part = (long)(value & 0x3FFF_FFFF);
            var block = BinaryPrimitives.ReadUInt32LittleEndian(item[4..]);
            if (part == 0)
            {
                break;
            }

            // Type 3 : la suite de la liste est dans un autre bloc, après un en-tête de 24 octets.
            if (value >> 30 == 3)
            {
                var next = ReadBlock(block);
                list = next.AsMemory(24, Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(next.AsSpan(20)), 0, Block - 24));
                if (extents.Count > MaxExtents || list.Length < width)
                {
                    throw Damaged();
                }

                extents.EnsureCapacity(extents.Count + 1);
                continue;
            }

            extents.Add(((_partition + block) * Block, Math.Min(part, length - read)));
            read += part;
            list = list[width..];
            if (extents.Count > MaxExtents)
            {
                throw Damaged();
            }
        }

        return extents.Sum(e => e.Length) == length ? new Extents(_source, extents, length) : throw Damaged();
    }

    private byte[] ReadBlock(long block) => _source.Read((_partition + block) * Block, Block);

    private static Address Long(ReadOnlySpan<byte> data) => new(BinaryPrimitives.ReadUInt32LittleEndian(data[4..]));

    private static int Tag(ReadOnlySpan<byte> descriptor) => BinaryPrimitives.ReadUInt16LittleEndian(descriptor);

    private static InvalidDataException Damaged() => new("Image UDF abîmée.");

    private sealed record Address(long Block);

    private sealed class Extents(ImageSource source, IReadOnlyList<(long Offset, long Length)> parts, long length) : ImageSource
    {
        public override long Length => length;

        public override void Read(long offset, Span<byte> buffer)
        {
            Check(offset, buffer.Length);
            foreach (var (start, size) in parts)
            {
                if (buffer.Length == 0)
                {
                    return;
                }

                if (offset >= size)
                {
                    offset -= size;
                    continue;
                }

                var count = (int)Math.Min(buffer.Length, size - offset);
                source.Read(start + offset, buffer[..count]);
                buffer = buffer[count..];
                offset = 0;
            }
        }
    }
}
