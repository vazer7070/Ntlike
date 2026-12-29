using System.Buffers.Binary;
using System.Text;
using Ntlike.Core.Linux.Images.FileSystems;

namespace Ntlike.Core.SecureBoot.Sources;

/// <summary>Système FAT lu sans montage : image EFI d'une ISO (<c>efisys.bin</c>, <c>efiboot.img</c>).</summary>
internal sealed class FatImage
{
    private const int MaxDepth = 16;
    private const int MaxFile = 512 * 1024 * 1024;

    private readonly ImageSource _source;
    private readonly int _clusterSize;
    private readonly long _fat;
    private readonly long _root;
    private readonly int _rootSize;
    private readonly long _data;
    private readonly uint _rootCluster;
    private readonly int _width;
    private readonly uint _clusters;

    private FatImage(ImageSource source)
    {
        _source = source;
        var boot = source.Read(0, 512);
        int sector = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(11));
        int perCluster = boot[13];
        int reserved = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(14));
        int fats = boot[16];
        int entries = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(17));
        long total = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(19));
        total = total == 0 ? BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(32)) : total;
        long fatSize = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(22));
        fatSize = fatSize == 0 ? BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(36)) : fatSize;
        if (sector is not (512 or 1024 or 2048 or 4096) || perCluster == 0 || (perCluster & (perCluster - 1)) != 0 || reserved == 0 || fats is not (1 or 2) || fatSize == 0)
        {
            throw Damaged();
        }

        _clusterSize = sector * perCluster;
        _fat = (long)reserved * sector;
        _root = _fat + (fats * fatSize * sector);
        _rootSize = entries * 32;
        _data = _root + ((_rootSize + sector - 1) / sector * sector);
        var clusters = ((total * sector) - _data) / _clusterSize;
        if (clusters is <= 0 or > uint.MaxValue)
        {
            throw Damaged();
        }

        _clusters = (uint)clusters;
        _width = clusters < 4085 ? 12 : clusters < 65525 ? 16 : 32;
        _rootCluster = _width == 32 ? BinaryPrimitives.ReadUInt32LittleEndian(boot.AsSpan(44)) : 0;
    }

    /// <summary>Lit un système FAT ; null si ce n'en est pas un.</summary>
    public static FatImage? Open(ImageSource source)
    {
        try
        {
            return new FatImage(source);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>Fichiers, avec leur chemin en « / ».</summary>
    public IEnumerable<(string Path, long Size, Func<byte[]> Read)> Files() =>
        Walk(_rootCluster == 0 ? _source.Read(_root, _rootSize) : Chain(_rootCluster, null), string.Empty, 0);

    private IEnumerable<(string Path, long Size, Func<byte[]> Read)> Walk(byte[] directory, string parent, int depth)
    {
        if (depth > MaxDepth)
        {
            throw Damaged();
        }

        var longName = new SortedDictionary<int, string>();
        for (var at = 0; at + 32 <= directory.Length && directory[at] != 0; at += 32)
        {
            var entry = directory.AsMemory(at, 32);
            var attributes = entry.Span[11];
            if (entry.Span[0] == 0xE5)
            {
                longName.Clear();
                continue;
            }

            if ((attributes & 0x3F) == 0x0F)
            {
                longName[entry.Span[0] & 0x3F] = LongPart(entry.Span);
                continue;
            }

            var name = longName.Count > 0 ? string.Concat(longName.Values).Split('\0')[0] : ShortName(entry.Span);
            longName.Clear();
            if ((attributes & 0x08) != 0 || name is "." or "..")
            {
                continue;
            }

            var path = parent.Length == 0 ? name : parent + "/" + name;
            var cluster = BinaryPrimitives.ReadUInt16LittleEndian(entry.Span[26..]) | (_width == 32 ? (uint)BinaryPrimitives.ReadUInt16LittleEndian(entry.Span[20..]) << 16 : 0);
            if ((attributes & 0x10) != 0)
            {
                foreach (var file in Walk(Chain(cluster, null), path, depth + 1))
                {
                    yield return file;
                }
            }
            else
            {
                var size = BinaryPrimitives.ReadUInt32LittleEndian(entry.Span[28..]);
                yield return (path, size, () => size == 0 ? [] : Chain(cluster, size));
            }
        }
    }

    private byte[] Chain(uint cluster, long? size)
    {
        using var content = new MemoryStream();
        for (uint read = 0; cluster >= 2 && cluster < _clusters + 2 && (size is null || content.Length < size); read++)
        {
            if (read > _clusters || content.Length > MaxFile)
            {
                throw Damaged();
            }

            content.Write(_source.Read(_data + ((long)(cluster - 2) * _clusterSize), _clusterSize));
            cluster = Next(cluster);
        }

        if (size > content.Length)
        {
            throw Damaged();
        }

        return size is { } length ? content.ToArray()[..(int)length] : content.ToArray();
    }

    private uint Next(uint cluster) => _width switch
    {
        12 => (uint)(_source.ReadUInt16(_fat + cluster + (cluster / 2)) >> ((cluster & 1) != 0 ? 4 : 0)) & 0xFFF,
        16 => _source.ReadUInt16(_fat + (cluster * 2L)),
        _ => _source.ReadUInt32(_fat + (cluster * 4L)) & 0x0FFF_FFFF,
    };

    private static string LongPart(ReadOnlySpan<byte> entry) =>
        Encoding.Unicode.GetString([.. entry[1..11], .. entry[14..26], .. entry[28..32]]);

    private static string ShortName(ReadOnlySpan<byte> entry)
    {
        var name = Encoding.ASCII.GetString(entry[..8]).TrimEnd();
        var extension = Encoding.ASCII.GetString(entry[8..11]).TrimEnd();
        return extension.Length == 0 ? name : name + "." + extension;
    }

    private static InvalidDataException Damaged() => new("Système FAT illisible.");
}
