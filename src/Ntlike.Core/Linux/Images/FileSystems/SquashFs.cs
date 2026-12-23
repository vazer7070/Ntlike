using System.Buffers.Binary;
using System.Text;
using Ntlike.Core.Linux.Images.Compression;

namespace Ntlike.Core.Linux.Images.FileSystems;

/// <summary>Système de fichiers squashfs 4.0, lu dans une image sans montage.</summary>
/// <remarks>L'image n'est pas fiable : positions, tailles et boucles sont contrôlées, et rien n'est alloué d'après une valeur non vérifiée.</remarks>
internal sealed class SquashFs : ImageFileSystem
{
    private const int SuperBlockSize = 96;
    /// <summary>Un dossier peut avoir plus de noms que l'image n'a d'éléments : overlayfs lie toutes ses marques de retrait entre elles.</summary>
    private const int MaxNames = 8_000_000;

    private const int MetadataSize = 8192;
    private const uint StoredBlock = 1 << 24;
    private const uint NoFragment = uint.MaxValue;
    private const uint NoAttributes = uint.MaxValue;
    private const long NoTable = -1;

    private readonly ImageSource _source;
    private readonly BlockCache<byte[]> _blocks;
    private readonly BlockCache<Metadata> _metadata = new(16 * 1024 * 1024, m => m.Data.Length);
    private readonly BlockCodec _codec = new();
    private readonly int _blockSize;
    private readonly long _inodes;
    private readonly long _directories;
    private readonly long[] _fragments;
    private readonly uint _fragmentCount;
    private readonly uint[] _ids;
    private readonly long _attributes = NoTable;
    private readonly long[] _attributeIndex = [];
    private readonly uint _attributeCount;

    /// <param name="source">Octets du système de fichiers ; ouverts et fermés par l'appelant.</param>
    /// <param name="blocks">Blocs de données gardés, communs aux couches d'une même racine.</param>
    public SquashFs(ImageSource source, BlockCache<byte[]> blocks)
    {
        (_source, _blocks) = (source, blocks);
        var info = SquashFsInfo.Read(source) ?? throw new InvalidDataException("Ce n'est pas un système de fichiers squashfs 4.");
        var head = source.Read(0, SuperBlockSize);
        Compression = info.Compression;
        _blockSize = info.BlockSize;
        if (info.UsedBytes > source.Length)
        {
            throw ImageSource.Truncated();
        }

        _fragmentCount = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(16));
        int idCount = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(26));
        var root = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(32));
        var ids = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(48));
        var attributes = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(56));
        _inodes = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(64));
        _directories = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(72));
        var fragments = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(80));

        _ids = new uint[idCount];
        var idData = ReadTable(ReadIndex(ids, idCount * 4L), idCount * 4);
        Buffer.BlockCopy(idData, 0, _ids, 0, idData.Length);
        _fragments = _fragmentCount == 0 ? [] : ReadIndex(fragments, _fragmentCount * 16L);
        if (attributes != NoTable)
        {
            var header = source.Read(attributes, 16);
            _attributes = BinaryPrimitives.ReadInt64LittleEndian(header);
            _attributeCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
            _attributeIndex = ReadIndex(attributes + 16, _attributeCount * 16L);
        }

        Root = ReadInode(string.Empty, root);
        if (Root.Type != LinuxEntryType.Directory)
        {
            throw Damaged("racine absente");
        }
    }

    public BlockCompression Compression { get; }

    public override ImageNode Root { get; }

    public override IReadOnlyList<ImageNode> List(ImageNode directory)
    {
        var node = (Node)directory;

        // Une taille de 3 octets est celle d'un dossier vide : « . » et « .. » comptent, sans être écrits.
        var remaining = node.Size - 3;
        var result = new List<ImageNode>();
        if (node.Type != LinuxEntryType.Directory || remaining <= 0)
        {
            return result;
        }

        var reader = new MetadataReader(this, _directories + node.Start, node.Offset);
        Span<byte> buffer = stackalloc byte[256];
        while (remaining > 0)
        {
            reader.Read(buffer[..12]);
            remaining -= 12;
            var count = BinaryPrimitives.ReadUInt32LittleEndian(buffer) + 1L;
            long block = BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]);
            if (count > 256 || result.Count > MaxNames)
            {
                throw Damaged("dossier illisible");
            }

            for (; count > 0; count--)
            {
                reader.Read(buffer[..8]);
                int offset = BinaryPrimitives.ReadUInt16LittleEndian(buffer);
                var length = BinaryPrimitives.ReadUInt16LittleEndian(buffer[6..]) + 1;
                if (length > 256)
                {
                    throw Damaged("nom trop long");
                }

                reader.Read(buffer[..length]);
                remaining -= 8 + length;
                result.Add(ReadInode(Encoding.UTF8.GetString(buffer[..length]), (block << 16) | (uint)offset));
            }
        }

        return result;
    }

    public override Stream OpenRead(ImageNode file) => new FileStream(this, (Node)file);

    protected override void Dispose(bool disposing) => _codec.Dispose();

    private Node ReadInode(string name, long reference)
    {
        var reader = new MetadataReader(this, _inodes + (reference >> 16), (int)(reference & 0xFFFF));
        Span<byte> data = stackalloc byte[40];
        reader.Read(data[..16]);
        int type = BinaryPrimitives.ReadUInt16LittleEndian(data);
        var mode = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]) & 0xFFF;
        var owner = Id(BinaryPrimitives.ReadUInt16LittleEndian(data[4..]));
        var group = Id(BinaryPrimitives.ReadUInt16LittleEndian(data[6..]));
        var modified = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        long size = 0, start = 0;
        var offset = 0;
        uint fragment = NoFragment, attributes = NoAttributes, device = 0;
        string? link = null;
        switch (type)
        {
            case 1:
                reader.Read(data[..16]);
                start = BinaryPrimitives.ReadUInt32LittleEndian(data);
                size = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
                offset = BinaryPrimitives.ReadUInt16LittleEndian(data[10..]);
                break;
            case 8:
                reader.Read(data[..24]);
                size = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
                start = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
                offset = BinaryPrimitives.ReadUInt16LittleEndian(data[18..]);
                attributes = BinaryPrimitives.ReadUInt32LittleEndian(data[20..]);
                break;
            case 2:
                reader.Read(data[..16]);
                start = BinaryPrimitives.ReadUInt32LittleEndian(data);
                fragment = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
                offset = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
                size = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
                break;
            case 9:
                reader.Read(data[..40]);
                start = BinaryPrimitives.ReadInt64LittleEndian(data);
                size = BinaryPrimitives.ReadInt64LittleEndian(data[8..]);
                fragment = BinaryPrimitives.ReadUInt32LittleEndian(data[28..]);
                offset = BinaryPrimitives.ReadInt32LittleEndian(data[32..]);
                break;
            case 3 or 10:
                reader.Read(data[..8]);
                var length = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
                if (length > 65536)
                {
                    throw Damaged("lien trop long");
                }

                var target = new byte[length];
                reader.Read(target);
                link = Encoding.UTF8.GetString(target);
                break;
            case 4 or 5 or 11 or 12:
                reader.Read(data[..8]);
                device = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
                break;
            case 6 or 7 or 13 or 14:
                break;
            default:
                throw Damaged("élément inconnu");
        }

        if (size < 0)
        {
            throw Damaged("taille impossible");
        }

        var kind = type > 7 ? type - 7 : type;
        mode |= kind switch { 1 => 0x4000, 2 => 0x8000, 3 => 0xA000, 4 => 0x6000, 5 => 0x2000, 6 => 0x1000, _ => 0xC000 };
        return new Node(name, mode, reference, this)
        {
            Size = size,
            Owner = owner,
            Group = group,
            Modified = DateTimeOffset.FromUnixTimeSeconds(modified),
            LinkTarget = link,
            Device = device,
            Start = start,
            Offset = offset,
            Fragment = fragment,
            Attributes = attributes,
            Blocks = kind == 2 ? reader.Position : default,
        };
    }

    private int Id(int index) => index < _ids.Length ? unchecked((int)_ids[index]) : throw Damaged("propriétaire inconnu");

    /// <summary>Positions des blocs de métadonnées d'une table de <paramref name="size"/> octets.</summary>
    private long[] ReadIndex(long position, long size)
    {
        var count = (size + MetadataSize - 1) / MetadataSize;
        if (count > int.MaxValue / 8)
        {
            throw Damaged("table trop grande");
        }

        var data = _source.Read(position, (int)count * 8);
        var index = new long[count];
        for (var i = 0; i < index.Length; i++)
        {
            index[i] = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(i * 8));
        }

        return index;
    }

    private byte[] ReadTable(long[] index, int size)
    {
        var data = new byte[size];
        for (var i = 0; i < index.Length; i++)
        {
            var start = i * MetadataSize;
            new MetadataReader(this, index[i], 0).Read(data.AsSpan(start, Math.Min(MetadataSize, size - start)));
        }

        return data;
    }

    /// <summary>Attribut <c>trusted.overlay.opaque</c> d'un dossier.</summary>
    private bool IsOpaque(uint attributes)
    {
        if (attributes >= _attributeCount)
        {
            return false;
        }

        Span<byte> data = stackalloc byte[16];
        new MetadataReader(this, _attributeIndex[attributes / 512], (int)(attributes % 512) * 16).Read(data);
        var list = BinaryPrimitives.ReadInt64LittleEndian(data);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        var reader = new MetadataReader(this, _attributes + (list >> 16), (int)(list & 0xFFFF));
        for (; count > 0; count--)
        {
            reader.Read(data[..4]);
            var type = BinaryPrimitives.ReadUInt16LittleEndian(data);
            var name = new byte[BinaryPrimitives.ReadUInt16LittleEndian(data[2..])];
            reader.Read(name);
            reader.Read(data[..4]);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(data);
            if (type == 1 && name.AsSpan().SequenceEqual("overlay.opaque"u8))
            {
                reader.Read(data[..1]);
                return length == 1 && data[0] == (byte)'y';
            }

            reader.Skip(length);
        }

        return false;
    }

    private Metadata ReadMetadata(long position) => _metadata.Get(this, position, position =>
    {
        int header = _source.ReadUInt16(position);
        var size = header & 0x7FFF;
        if (size is 0 or > MetadataSize)
        {
            throw Damaged("métadonnées illisibles");
        }

        var data = _source.Read(position + 2, size);
        if ((header & 0x8000) == 0)
        {
            var output = new byte[MetadataSize];
            var length = _codec.Decode(Compression, data, 0, data.Length, output);
            data = length == output.Length ? output : output[..length];
        }

        return data.Length == 0 ? throw Damaged("métadonnées vides") : new Metadata(data, position + 2 + size);
    });

    /// <summary>Bloc de données ou de fragments, décompressé.</summary>
    private byte[] ReadBlock(long position, uint size) => _blocks.Get(this, position, position =>
    {
        var length = (int)(size & (StoredBlock - 1));
        if (length > _blockSize)
        {
            throw Damaged("bloc trop grand");
        }

        var data = _source.Read(position, length);
        if ((size & StoredBlock) != 0)
        {
            return data;
        }

        var output = new byte[_blockSize];
        var count = _codec.Decode(Compression, data, 0, data.Length, output);
        return count == output.Length ? output : output[..count];
    });

    private byte[] ReadFragment(uint number)
    {
        if (number >= _fragmentCount)
        {
            throw Damaged("fragment inconnu");
        }

        Span<byte> data = stackalloc byte[16];
        new MetadataReader(this, _fragments[number / 512], (int)(number % 512) * 16).Read(data);
        return ReadBlock(BinaryPrimitives.ReadInt64LittleEndian(data), BinaryPrimitives.ReadUInt32LittleEndian(data[8..]));
    }

    /// <param name="Data">Contenu décompressé.</param>
    /// <param name="Next">Position du bloc suivant.</param>
    private sealed record Metadata(byte[] Data, long Next);

    private sealed class Node(string name, int mode, long reference, SquashFs owner) : ImageNode(name, mode, reference)
    {
        public long Start { get; init; }

        public int Offset { get; init; }

        public uint Fragment { get; init; }

        public uint Attributes { get; init; }

        /// <summary>Place de la liste des tailles de blocs.</summary>
        public (long Block, int Offset) Blocks { get; init; }

        public override bool IsOpaque => Attributes != NoAttributes && Type == LinuxEntryType.Directory && owner.IsOpaque(Attributes);
    }

    /// <summary>Lecture suivie de métadonnées, d'un bloc de 8 Kio au suivant.</summary>
    private struct MetadataReader(SquashFs fs, long block, int offset)
    {
        private long _block = block;
        private int _offset = offset;

        public readonly (long Block, int Offset) Position => (_block, _offset);

        public void Read(Span<byte> output)
        {
            while (output.Length > 0)
            {
                var data = Current();
                var count = Math.Min(output.Length, data.Length - _offset);
                data.AsSpan(_offset, count).CopyTo(output);
                _offset += count;
                output = output[count..];
            }
        }

        public void Skip(long count)
        {
            while (count > 0)
            {
                var step = (int)Math.Min(count, Current().Length - _offset);
                _offset += step;
                count -= step;
            }
        }

        private byte[] Current()
        {
            var metadata = fs.ReadMetadata(_block);
            if (_offset == metadata.Data.Length)
            {
                (_block, _offset) = (metadata.Next, 0);
                metadata = fs.ReadMetadata(_block);
            }

            return _offset < metadata.Data.Length ? metadata.Data : throw Damaged("position impossible");
        }
    }

    /// <summary>Contenu d'un fichier ; la liste de ses blocs est lue au fur et à mesure.</summary>
    private sealed class FileStream : ReadOnlySeekableStream
    {
        private readonly SquashFs _fs;
        private readonly Node _node;
        private readonly long _blockCount;
        private readonly List<uint> _sizes = [];
        private readonly List<long> _positions = [];
        private MetadataReader _reader;
        private long _next;

        public FileStream(SquashFs fs, Node node)
        {
            (_fs, _node, _next) = (fs, node, node.Start);
            _blockCount = node.Fragment == NoFragment ? (node.Size + fs._blockSize - 1) / fs._blockSize : node.Size / fs._blockSize;
            _reader = new MetadataReader(fs, node.Blocks.Block, node.Blocks.Offset);
        }

        public override long Length => _node.Size;

        protected override int ReadAt(long position, Span<byte> buffer)
        {
            var number = position / _fs._blockSize;
            var offset = (int)(position % _fs._blockSize);
            var expected = (int)Math.Min(_fs._blockSize, _node.Size - number * _fs._blockSize);
            ReadOnlySpan<byte> data;
            if (number >= _blockCount)
            {
                var fragment = _fs.ReadFragment(_node.Fragment);
                if (_node.Offset < 0 || _node.Offset > fragment.Length - expected)
                {
                    throw Damaged("fragment trop court");
                }

                data = fragment.AsSpan(_node.Offset, expected);
            }
            else
            {
                Locate(number);
                var size = _sizes[(int)number];
                if ((size & (StoredBlock - 1)) == 0)
                {
                    // Bloc entièrement à zéro : rien n'est écrit dans l'image.
                    var empty = Math.Min(buffer.Length, expected - offset);
                    buffer[..empty].Clear();
                    return empty;
                }

                var block = _fs.ReadBlock(_positions[(int)number], size);
                data = block.Length >= expected ? block.AsSpan(0, expected) : throw Damaged("bloc trop court");
            }

            var count = Math.Min(buffer.Length, data.Length - offset);
            data.Slice(offset, count).CopyTo(buffer);
            return count;
        }

        private void Locate(long number)
        {
            Span<byte> entry = stackalloc byte[4];
            while (_sizes.Count <= number)
            {
                _reader.Read(entry);
                var size = BinaryPrimitives.ReadUInt32LittleEndian(entry);
                _sizes.Add(size);
                _positions.Add(_next);
                _next += size & (StoredBlock - 1);
            }
        }
    }
}

/// <summary>En-tête d'un squashfs.</summary>
internal sealed record SquashFsInfo(BlockCompression Compression, int BlockSize, long UsedBytes, uint Inodes, DateTimeOffset Created)
{
    /// <summary>En-tête, ou null si ce n'est pas un squashfs 4.</summary>
    public static SquashFsInfo? Read(ImageSource source)
    {
        if (source.Length < 96)
        {
            return null;
        }

        var head = source.Read(0, 96);
        var blockSize = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(12));
        return head.AsSpan().StartsWith("hsqs"u8) && BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(28)) == 4 && blockSize is >= 4096 and <= 1 << 20 && uint.IsPow2(blockSize)
            ? new SquashFsInfo(
                (BlockCompression)BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(20)),
                (int)blockSize,
                BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(40)),
                BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4)),
                DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(8))))
            : null;
    }
}
