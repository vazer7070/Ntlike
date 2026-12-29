using System.Buffers.Binary;
using System.Text;
using Ntlike.Core.Linux.Images.FileSystems;

namespace Ntlike.Core.Languages.Sources;

/// <summary>Fichier d'une image UDF.</summary>
/// <param name="Path">Chemin depuis la racine, séparé par « \ ».</param>
/// <param name="Size">Taille.</param>
internal sealed record UdfFile(string Path, long Size)
{
    /// <summary>Morceaux : position dans l'image (négative = zéros) et longueur.</summary>
    internal IReadOnlyList<(long Offset, long Length)> Extents { get; init; } = [];

    /// <summary>Contenu rangé dans le descripteur du fichier.</summary>
    internal byte[]? Inline { get; init; }
}

/// <summary>
/// Lecture d'une image UDF (ECMA-167, OSTA UDF 1.02 à 2.01, partition simple), le format des ISO de Microsoft : leur partie ISO 9660 ne contient
/// qu'un fichier LISEZMOI. Sans montage, sans droits.
/// </summary>
/// <remarks>Le contenu vient d'un fichier non fiable : positions, longueurs, profondeur et boucles sont contrôlées.</remarks>
internal sealed class UdfImage : IDisposable
{
    private const int Sector = 2048;
    private const int MaxDirectorySize = 64 * 1024 * 1024;
    private const int MaxDepth = 64;
    private const int MaxExtents = 1_000_000;

    private const ushort AnchorTag = 2;
    private const ushort PartitionTag = 5;
    private const ushort LogicalVolumeTag = 6;
    private const ushort TerminatingTag = 8;
    private const ushort FileSetTag = 256;
    private const ushort FileIdentifierTag = 257;
    private const ushort FileEntryTag = 261;
    private const ushort ExtendedFileEntryTag = 266;

    private readonly ImageSource _source;
    private readonly int _block;
    private readonly long[] _partitions;
    private readonly (uint Block, ushort Partition) _root;

    private UdfImage(ImageSource source)
    {
        _source = source;
        var (location, length) = Anchor();
        var starts = new Dictionary<ushort, long>();
        byte[]? volume = null;
        for (var i = 0; i < Math.Min(length / Sector, 64); i++)
        {
            var descriptor = source.Read((location + i) * Sector, Sector);
            switch (Tag(descriptor))
            {
                case PartitionTag:
                    starts[U16(descriptor, 22)] = (long)U32(descriptor, 188) * Sector;
                    break;
                case LogicalVolumeTag:
                    volume = descriptor;
                    break;
                case TerminatingTag:
                    i = int.MaxValue - 1;
                    break;
            }
        }

        if (volume is null)
        {
            throw Unreadable();
        }

        _block = (int)U32(volume, 212);
        if (_block is not (512 or 1024 or 2048 or 4096))
        {
            throw Unreadable();
        }

        VolumeId = Dstring(volume.AsSpan(84, 128));
        var maps = new List<long>();
        var end = Math.Min(440 + U32(volume, 264), Sector);
        for (var at = 440; at + 6 <= end && maps.Count < U32(volume, 268);)
        {
            if (volume[at] != 1 || !starts.TryGetValue(U16(volume, at + 4), out var start))
            {
                throw new InvalidDataException("Image UDF d'un type non pris en charge.");
            }

            maps.Add(start);
            at += Math.Max((int)volume[at + 1], 6);
        }

        _partitions = [.. maps];
        var fileSet = source.Read(At(U32(volume, 252), U16(volume, 256)), Sector);
        if (Tag(fileSet) != FileSetTag)
        {
            throw Unreadable();
        }

        _root = (U32(fileSet, 404), U16(fileSet, 408));
    }

    /// <summary>Nom du volume.</summary>
    public string VolumeId { get; }

    /// <exception cref="InvalidDataException">Le fichier n'est pas une image UDF lisible.</exception>
    public static UdfImage Open(string path)
    {
        var source = new FileSource(path);
        try
        {
            return Open(source);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    /// <summary>Ouvre une source ; l'image la ferme.</summary>
    internal static UdfImage Open(ImageSource source)
    {
        try
        {
            return new UdfImage(source);
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("Image UDF incomplète.", ex);
        }
    }

    /// <summary>Tous les fichiers, dossier par dossier.</summary>
    public IEnumerable<UdfFile> Walk() => Walk(_root, string.Empty, [], 0);

    public Stream OpenRead(UdfFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file.Inline is { } inline ? new MemoryStream(inline, writable: false) : new ExtentStream(_source, file);
    }

    public void Dispose() => _source.Dispose();

    private IEnumerable<UdfFile> Walk((uint Block, ushort Partition) icb, string path, HashSet<(uint, ushort)> parents, int depth)
    {
        if (depth > MaxDepth || !parents.Add(icb))
        {
            throw Unreadable();
        }

        var folder = ReadEntry(icb, path);
        if (folder.Size > MaxDirectorySize)
        {
            throw Unreadable();
        }

        var data = new byte[folder.Size];
        using (var stream = OpenRead(folder))
        {
            stream.ReadExactly(data);
        }

        var children = new List<(string Name, bool IsFolder, (uint, ushort) Icb)>();
        for (var at = 0; at + 38 <= data.Length;)
        {
            if (Tag(data.AsSpan(at)) != FileIdentifierTag)
            {
                break;
            }

            var kind = data[at + 18];
            int nameLength = data[at + 19];
            var start = at + 38 + U16(data, at + 36);
            if (start + nameLength > data.Length)
            {
                throw Unreadable();
            }

            // Supprimé (0x04) ou dossier parent (0x08).
            if ((kind & 0x0C) == 0 && nameLength > 1)
            {
                var name = Characters(data.AsSpan(start, nameLength));
                if (name.Length > 0 && name.IndexOfAny(['\\', '/', '\0']) < 0 && name is not ("." or ".."))
                {
                    children.Add((name, (kind & 0x02) != 0, (U32(data, at + 24), U16(data, at + 28))));
                }
            }

            at = (start + nameLength + 3) & ~3;
        }

        foreach (var (name, isFolder, child) in children)
        {
            var childPath = path.Length == 0 ? name : path + "\\" + name;
            if (!isFolder)
            {
                yield return ReadEntry(child, childPath);
                continue;
            }

            foreach (var file in Walk(child, childPath, parents, depth + 1))
            {
                yield return file;
            }
        }

        parents.Remove(icb);
    }

    private UdfFile ReadEntry((uint Block, ushort Partition) icb, string path)
    {
        var entry = _source.Read(At(icb.Block, icb.Partition), _block);
        var tag = Tag(entry);
        if (tag is not (FileEntryTag or ExtendedFileEntryTag))
        {
            throw Unreadable();
        }

        var header = tag == FileEntryTag ? 176 : 216;
        var size = (long)BinaryPrimitives.ReadUInt64LittleEndian(entry.AsSpan(56));
        var attributes = U32(entry, header - 8);
        var length = U32(entry, header - 4);
        if (size < 0 || header + (long)attributes + length > entry.Length)
        {
            throw Unreadable();
        }

        var descriptors = entry.AsSpan(header + (int)attributes, (int)length).ToArray();
        var form = U16(entry, 34) & 7;
        if (form == 3)
        {
            return new UdfFile(path, size) { Inline = size <= descriptors.Length ? descriptors[..(int)size] : throw Unreadable() };
        }

        return form is 0 or 1 ? new UdfFile(path, size) { Extents = Extents(descriptors, form == 1, icb.Partition, size) } : throw Unreadable();
    }

    private List<(long, long)> Extents(byte[] descriptors, bool isLong, ushort partition, long size)
    {
        var extents = new List<(long, long)>();
        var width = isLong ? 16 : 8;
        var rest = size;
        var chained = 0;
        for (var at = 0; at + width <= descriptors.Length && rest > 0; at += width)
        {
            var raw = U32(descriptors, at);
            var length = raw & 0x3FFFFFFF;
            if (length == 0)
            {
                break;
            }

            var reference = isLong ? U16(descriptors, at + 8) : partition;
            var block = U32(descriptors, at + 4);
            if (raw >> 30 == 3)
            {
                // Suite des descripteurs dans un autre bloc, après son en-tête (24 octets).
                var next = _source.Read(At(block, reference), _block);
                descriptors = next.AsSpan(24, (int)Math.Min(U32(next, 20), (uint)(_block - 24))).ToArray();
                at = -width;
                if (++chained > MaxExtents / 100)
                {
                    throw Unreadable();
                }

                continue;
            }

            var used = Math.Min(length, rest);
            extents.Add((raw >> 30 == 0 ? At(block, reference) : -1, used));
            rest -= used;
            if (extents.Count > MaxExtents)
            {
                throw Unreadable();
            }
        }

        return rest == 0 ? extents : throw Unreadable();
    }

    private (long Location, long Length) Anchor()
    {
        foreach (var sector in new[] { 256L, (_source.Length / Sector) - 1, (_source.Length / Sector) - 257, 512 })
        {
            if (sector > 0 && (sector + 1) * Sector <= _source.Length && _source.Read(sector * Sector, Sector) is var data && Tag(data) == AnchorTag)
            {
                return (U32(data, 20), U32(data, 16));
            }
        }

        throw new InvalidDataException("Ce fichier n'est pas une image UDF.");
    }

    private long At(uint block, ushort partition) =>
        partition < _partitions.Length ? _partitions[partition] + ((long)block * _block) : throw Unreadable();

    /// <summary>Type d'un descripteur ; 0 si la somme de contrôle de son étiquette est fausse.</summary>
    private static ushort Tag(ReadOnlySpan<byte> descriptor)
    {
        var sum = 0;
        for (var i = 0; i < 16; i++)
        {
            sum += i == 4 ? 0 : descriptor[i];
        }

        return (byte)sum == descriptor[4] ? BinaryPrimitives.ReadUInt16LittleEndian(descriptor) : (ushort)0;
    }

    private static ushort U16(byte[] data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));

    private static uint U32(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));

    /// <summary>Texte OSTA : un octet (8 : un octet par caractère, 16 : deux, gros-boutiste), puis les caractères.</summary>
    private static string Characters(ReadOnlySpan<byte> text) => text.Length < 2 ? string.Empty : text[0] switch
    {
        8 => Encoding.Latin1.GetString(text[1..]),
        16 => Encoding.BigEndianUnicode.GetString(text[1..]),
        _ => string.Empty,
    };

    private static string Dstring(ReadOnlySpan<byte> field) => field[^1] is var length && length > 1 && length < field.Length ? Characters(field[..length]) : string.Empty;

    private static InvalidDataException Unreadable() => new("Image UDF illisible.");

    private sealed class ExtentStream(ImageSource source, UdfFile file) : ReadOnlySeekableStream
    {
        public override long Length => file.Size;

        protected override int ReadAt(long position, Span<byte> buffer)
        {
            foreach (var (offset, length) in file.Extents)
            {
                if (position >= length)
                {
                    position -= length;
                    continue;
                }

                var count = (int)Math.Min(buffer.Length, length - position);
                if (offset < 0)
                {
                    buffer[..count].Clear();
                }
                else
                {
                    source.Read(offset + position, buffer[..count]);
                }

                return count;
            }

            throw ImageSource.Truncated();
        }
    }
}
