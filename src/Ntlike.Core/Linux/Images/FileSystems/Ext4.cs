using System.Buffers.Binary;
using System.Text;

namespace Ntlike.Core.Linux.Images.FileSystems;

/// <summary>Système de fichiers ext2, ext3 ou ext4 : racine d'une image live ou d'un disque de machine virtuelle.</summary>
/// <remarks>Le journal n'est pas rejoué : l'image d'un disque arrêté proprement n'en a pas besoin.</remarks>
internal sealed class Ext4 : ImageFileSystem
{
    private const int SuperBlock = 1024;
    private const int RootInode = 2;
    private const uint ExtentsFlag = 0x80000;
    private const uint InlineFlag = 0x10000000;
    private const uint EncryptedFlag = 0x800;

    /// <summary>filetype, recover, extents, 64bit, mmp, flex_bg, ea_inode, csum_seed, largedir, inline_data, casefold.</summary>
    private const uint Known = 0x2 | 0x4 | 0x40 | 0x80 | 0x100 | 0x200 | 0x400 | 0x2000 | 0x4000 | 0x8000 | 0x20000;

    private const int MaxExtents = 4 * 1024 * 1024;

    private readonly ImageSource _source;
    private readonly BlockCache<byte[]> _blocks;
    private readonly int _blockSize;
    private readonly long _descriptors;
    private readonly int _descriptorSize;
    private readonly uint _inodesPerGroup;
    private readonly uint _inodeCount;
    private readonly int _inodeSize;

    /// <param name="source">Octets du système de fichiers ; ouverts et fermés par l'appelant.</param>
    /// <param name="blocks">Blocs gardés, communs aux couches d'une même racine.</param>
    public Ext4(ImageSource source, BlockCache<byte[]> blocks)
    {
        (_source, _blocks) = (source, blocks);
        if (!IsExt(source))
        {
            throw new InvalidDataException("Ce n'est pas un système de fichiers ext4.");
        }

        var head = source.Read(SuperBlock, 1024);
        _inodeCount = UInt32(head, 0);
        var bits = UInt32(head, 24);
        _inodesPerGroup = UInt32(head, 40);
        var isDynamic = UInt32(head, 76) > 0;
        _inodeSize = isDynamic ? BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(88)) : 128;
        var features = isDynamic ? UInt32(head, 96) : 0;
        if ((features & ~Known) != 0)
        {
            throw new NotSupportedException("Particularité d'ext4 non prise en charge.");
        }

        _descriptorSize = (features & 0x80) != 0 ? BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(254)) : 32;
        if (bits > 6 || _inodesPerGroup == 0 || _inodeSize is < 128 or > 65536 || _descriptorSize is < 32 or > 4096)
        {
            throw Damaged("en-tête illisible");
        }

        _blockSize = 1024 << (int)bits;
        _descriptors = (UInt32(head, 20) + 1L) * _blockSize;
        Label = Encoding.UTF8.GetString(head, 120, 16).TrimEnd('\0');
        Root = ReadInode("", RootInode);
        if (Root.Type != LinuxEntryType.Directory)
        {
            throw Damaged("racine absente");
        }
    }

    public string Label { get; }

    public override ImageNode Root { get; }

    public static bool IsExt(ImageSource source) => source.Length >= 2 * SuperBlock && source.ReadUInt16(SuperBlock + 56) == 0xEF53;

    public override IReadOnlyList<ImageNode> List(ImageNode directory)
    {
        var node = (Node)directory;
        var result = new List<ImageNode>();
        if (node.Size > int.MaxValue)
        {
            throw Damaged("dossier trop grand");
        }

        using var stream = new FileStream(this, node);
        var data = new byte[Math.Min(_blockSize, node.Size)];
        for (long position = 0; position + data.Length <= node.Size && data.Length > 0; position += data.Length)
        {
            stream.ReadExactly(data);

            // Un dossier rangé dans l'inode commence par le numéro du parent, sans enregistrement.
            for (var offset = node.IsInline ? 4 : 0; offset + 8 <= data.Length;)
            {
                var inode = UInt32(data, offset);
                int length = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 4));
                length = length is 0 or 0xFFFF && data.Length == 65536 ? 65536 : length;
                int nameLength = data[offset + 6];
                if (length < 8 || length % 4 != 0 || offset + length > data.Length || nameLength > length - 8)
                {
                    throw Damaged("dossier illisible");
                }

                if (inode != 0 && nameLength > 0 && Encoding.UTF8.GetString(data, offset + 8, nameLength) is not ("." or "..") and var name)
                {
                    result.Add(ReadInode(name, inode));
                }

                offset += length;
            }
        }

        return result;
    }

    public override Stream OpenRead(ImageNode file) => new FileStream(this, (Node)file);

    private Node ReadInode(string name, uint number)
    {
        if (number == 0 || number > _inodeCount)
        {
            throw Damaged("élément inconnu");
        }

        var descriptor = Read(_descriptors + ((number - 1) / _inodesPerGroup * (long)_descriptorSize), _descriptorSize);
        long table = UInt32(descriptor, 8) | (_descriptorSize >= 64 ? (long)UInt32(descriptor, 40) << 32 : 0);
        var data = Read((table * _blockSize) + ((number - 1) % _inodesPerGroup * (long)_inodeSize), _inodeSize);
        int mode = BinaryPrimitives.ReadUInt16LittleEndian(data);
        var flags = UInt32(data, 32);
        var size = UInt32(data, 4) | ((mode & 0xF000) is 0x8000 or 0x4000 ? (long)UInt32(data, 108) << 32 : 0);
        if (size < 0)
        {
            throw Damaged("taille impossible");
        }

        long seconds = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16));
        if (_inodeSize >= 140 && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(128)) >= 12)
        {
            // Deux bits de plus pour les dates après 2038.
            seconds += (long)(UInt32(data, 136) & 3) << 32;
        }

        var device = UInt32(data, 40);
        string? link = null;
        var node = new Node(name, mode, number, (flags & InlineFlag) != 0 ? ReadInline(data) : data.AsSpan(40, 60).ToArray(), flags, (mode & 0xF000) == 0xA000 && size < 60 && (flags & ExtentsFlag) == 0 || (flags & InlineFlag) != 0)
        {
            Size = size,
            Owner = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2)) | BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(120)) << 16,
            Group = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(24)) | BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(122)) << 16,
            Modified = DateTimeOffset.FromUnixTimeSeconds(seconds),
            Device = device != 0 ? device : UInt32(data, 44),
        };
        if (node.Type == LinuxEntryType.Link)
        {
            if (size > 65536)
            {
                throw Damaged("lien trop long");
            }

            using var stream = new FileStream(this, node);
            var target = new byte[size];
            stream.ReadExactly(target);
            link = Encoding.UTF8.GetString(target);
        }

        return link is null ? node : node.WithLink(link);
    }

    /// <summary>Contenu rangé dans l'élément : 60 octets, puis la suite dans son attribut <c>system.data</c>.</summary>
    private static byte[] ReadInline(byte[] inode)
    {
        const int SystemIndex = 7;
        var data = inode.AsSpan(40, 60).ToArray();
        var start = inode.Length > 130 ? 132 + BinaryPrimitives.ReadUInt16LittleEndian(inode.AsSpan(128)) : inode.Length;
        if (start > inode.Length - 4 || UInt32(inode, start - 4) != 0xEA020000)
        {
            return data;
        }

        for (var position = start; position <= inode.Length - 16 && UInt32(inode, position) != 0;)
        {
            int nameLength = inode[position];
            var name = inode.AsSpan(position + 16, Math.Min(nameLength, inode.Length - position - 16));
            if (inode[position + 1] == SystemIndex && name.SequenceEqual("data"u8))
            {
                var offset = start + BinaryPrimitives.ReadUInt16LittleEndian(inode.AsSpan(position + 2));
                var size = UInt32(inode, position + 8);
                return size <= inode.Length - offset ? [.. data, .. inode.AsSpan(offset, (int)size)] : throw Damaged("attribut impossible");
            }

            position += (16 + nameLength + 3) & ~3;
        }

        return data;
    }

    /// <summary>Petite lecture, dans les blocs gardés.</summary>
    private byte[] Read(long position, int count)
    {
        var data = new byte[count];
        for (var done = 0; done < count;)
        {
            var block = Block((position + done) / _blockSize);
            var inside = (int)((position + done) % _blockSize);
            var step = Math.Min(count - done, _blockSize - inside);
            block.AsSpan(inside, step).CopyTo(data.AsSpan(done));
            done += step;
        }

        return data;
    }

    private byte[] Block(long number) => _blocks.Get(this, number, n => n is >= 0 and < long.MaxValue / 65536 ? _source.Read(n * _blockSize, _blockSize) : throw Damaged("bloc impossible"));

    /// <summary>Extraits d'un fichier, dans l'ordre ; ce qui manque entre eux est à zéro.</summary>
    private List<Extent> ReadExtents(Node node)
    {
        var result = new List<Extent>();
        if ((node.Flags & EncryptedFlag) != 0)
        {
            throw new NotSupportedException("Fichier chiffré.");
        }

        if ((node.Flags & ExtentsFlag) != 0)
        {
            ReadTree(node.Map, result, 0);
        }
        else
        {
            var count = (node.Size + _blockSize - 1) / _blockSize;
            long logical = 0;
            for (var i = 0; i < 15 && logical < count; i++)
            {
                ReadPointer(UInt32(node.Map, i * 4), i < 12 ? 0 : i - 11, ref logical, count, result);
            }
        }

        return result;
    }

    private void ReadTree(byte[] data, List<Extent> result, int level)
    {
        int count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2)), depth = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6));
        if (BinaryPrimitives.ReadUInt16LittleEndian(data) != 0xF30A || (count + 1) * 12 > data.Length || depth + level > 6 || result.Count > MaxExtents)
        {
            throw Damaged("arbre d'extraits illisible");
        }

        for (var i = 1; i <= count; i++)
        {
            var entry = data.AsSpan(i * 12, 12);
            var logical = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            if (depth > 0)
            {
                ReadTree(Block(BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]) | (long)BinaryPrimitives.ReadUInt16LittleEndian(entry[8..]) << 32), result, level + 1);
                continue;
            }

            // Au-delà de 32768, l'extrait est réservé mais jamais écrit.
            int length = BinaryPrimitives.ReadUInt16LittleEndian(entry[4..]);
            if (length <= 32768)
            {
                Add(result, logical, BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]) | (long)BinaryPrimitives.ReadUInt16LittleEndian(entry[6..]) << 32, length);
            }
        }
    }

    private void ReadPointer(uint block, int depth, ref long logical, long count, List<Extent> result)
    {
        if (depth == 0)
        {
            if (block != 0)
            {
                Add(result, logical, block, 1);
            }

            logical++;
            return;
        }

        var width = _blockSize / 4;
        if (block == 0)
        {
            logical += (long)Math.Pow(width, depth);
            return;
        }

        var data = Block(block);
        for (var i = 0; i < width && logical < count; i++)
        {
            ReadPointer(UInt32(data, i * 4), depth - 1, ref logical, count, result);
        }
    }

    private static void Add(List<Extent> result, long logical, long physical, long length)
    {
        if (result.Count > 0 && result[^1] is var last)
        {
            if (logical < last.Logical + last.Length || result.Count > MaxExtents)
            {
                throw Damaged("extraits en désordre");
            }

            if (logical == last.Logical + last.Length && physical == last.Physical + last.Length)
            {
                result[^1] = last with { Length = last.Length + length };
                return;
            }
        }

        result.Add(new Extent(logical, physical, length));
    }

    private static uint UInt32(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));

    private readonly record struct Extent(long Logical, long Physical, long Length);

    private sealed class Node(string name, int mode, uint number, byte[] map, uint flags, bool isInline) : ImageNode(name, mode, number)
    {
        /// <summary>Zone de 60 octets : arbre d'extraits, blocs, ou contenu lui-même.</summary>
        public byte[] Map { get; } = map;

        public uint Flags { get; } = flags;

        public bool IsInline { get; } = isInline;

        public Node WithLink(string target) => new(Name, FileMode, (uint)Id, Map, Flags, IsInline)
        {
            Size = Size, Owner = Owner, Group = Group, Modified = Modified, Device = Device, LinkTarget = target,
        };
    }

    private sealed class FileStream : ReadOnlySeekableStream
    {
        private readonly Ext4 _fs;
        private readonly Node _node;
        private readonly List<Extent> _extents = [];

        public FileStream(Ext4 fs, Node node)
        {
            (_fs, _node) = (fs, node);
            if (!node.IsInline)
            {
                _extents = fs.ReadExtents(node);
            }
            else if (node.Size > node.Map.Length)
            {
                throw Damaged("contenu incomplet");
            }
        }

        public override long Length => _node.Size;

        protected override int ReadAt(long position, Span<byte> buffer)
        {
            if (_node.IsInline)
            {
                var inline = _node.Map.AsSpan((int)position, Math.Min(buffer.Length, _node.Map.Length - (int)position));
                inline.CopyTo(buffer);
                return inline.Length;
            }

            var block = position / _fs._blockSize;
            int low = 0, high = _extents.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                (low, high) = _extents[middle].Logical + _extents[middle].Length <= block ? (middle + 1, high) : (low, middle);
            }

            if (low == _extents.Count || _extents[low].Logical > block)
            {
                var end = low == _extents.Count ? _node.Size : _extents[low].Logical * _fs._blockSize;
                var hole = (int)Math.Min(buffer.Length, end - position);
                buffer[..hole].Clear();
                return hole;
            }

            var extent = _extents[low];
            var start = extent.Logical * _fs._blockSize;
            var count = (int)Math.Min(buffer.Length, (extent.Length * _fs._blockSize) - (position - start));
            _fs._source.Read((extent.Physical * _fs._blockSize) + position - start, buffer[..count]);
            return count;
        }
    }
}
