using System.Buffers.Binary;
using System.Text;
using Ntlike.Core.Linux.Images.Compression;

namespace Ntlike.Core.Linux.Images.FileSystems;

/// <summary>Système de fichiers erofs (images live de Fedora depuis 42, paquets système de plusieurs distributions), lu sans montage.</summary>
/// <remarks>Écrit d'après la description du format dans erofs-utils (licence Apache 2.0). Lit les fichiers bruts, en blocs partagés ou compressés
/// (lz4, LZMA, deflate, zstd), les fins de fichiers regroupées et les extraits communs. Refuse les images étalées sur plusieurs fichiers.</remarks>
internal sealed class Erofs : ImageFileSystem
{
    private const int SuperBlock = 1024;
    private const uint Magic = 0xE0F5E1E2;
    private const long NoBlock = -1;
    private const long InMetaboxBit = long.MinValue;
    private const int MaxPacked = 1024 * 1024;
    private const int MaxExtent = 12 * 1024 * 1024;

    // Particularités du format (feature_incompat).
    private const uint ZeroPadding = 0x01;
    private const uint DeviceTable = 0x08;
    private const uint LongPrefixes = 0x40;
    private const uint Wide = 0x80;
    private const uint Metabox = 0x100;
    private const uint Known = 0x1FF;

    private readonly ImageSource _source;
    private readonly BlockCache<byte[]> _blocks;
    private readonly BlockCodec _codec = new();
    private readonly int _blockBits;
    private readonly int _directoryBlock;
    private readonly uint _features;
    private readonly long _metadata;
    private readonly long _sharedAttributes;
    private readonly long _epoch;
    private readonly long _packed;
    private readonly ImageSource? _metabox;
    private readonly bool[] _opaquePrefixes;
    private Node? _packedNode;

    /// <param name="source">Octets du système de fichiers ; ouverts et fermés par l'appelant.</param>
    /// <param name="blocks">Blocs de données gardés, communs aux couches d'une même racine.</param>
    public Erofs(ImageSource source, BlockCache<byte[]> blocks)
    {
        (_source, _blocks) = (source, blocks);
        if (!IsErofs(source))
        {
            throw new InvalidDataException("Ce n'est pas un système de fichiers erofs.");
        }

        var head = source.Read(SuperBlock, 128);
        _features = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(80));
        if ((_features & ~Known) != 0)
        {
            throw new NotSupportedException("Version d'erofs trop récente.");
        }

        if ((_features & DeviceTable) != 0 && BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(86)) > 0)
        {
            throw new NotSupportedException("Système erofs étalé sur plusieurs fichiers.");
        }

        _blockBits = head[12];
        if (_blockBits is < 9 or > 16 || head[90] > 4)
        {
            throw Damaged("taille de bloc impossible");
        }

        _directoryBlock = 1 << (_blockBits + head[90]);
        _epoch = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(24));
        _metadata = (long)BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(40)) << _blockBits;
        _sharedAttributes = (long)BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(44)) << _blockBits;
        _packed = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(96));
        long root = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(14));
        if ((_features & (Wide | Metabox)) != 0)
        {
            var more = source.Read(SuperBlock + 112, 32);
            root = (_features & Wide) != 0 ? BinaryPrimitives.ReadInt64LittleEndian(more) : root;
            if ((_features & Metabox) != 0)
            {
                var box = ReadNode(string.Empty, BinaryPrimitives.ReadInt64LittleEndian(more.AsSpan(16)));
                _metabox = new NodeSource(this, box);
            }
        }

        _opaquePrefixes = (_features & LongPrefixes) != 0 ? ReadPrefixes(head[91], BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(92)), (head[8] & 0x10) != 0) : [];
        Root = ReadNode(string.Empty, root);
        if (Root.Type != LinuxEntryType.Directory)
        {
            throw Damaged("racine absente");
        }
    }

    public override ImageNode Root { get; }

    public static bool IsErofs(ImageSource source) => source.Length >= SuperBlock + 128 && source.ReadUInt32(SuperBlock) == Magic;

    public override IReadOnlyList<ImageNode> List(ImageNode directory)
    {
        var node = (Node)directory;
        var result = new List<ImageNode>();
        if (node.Size > _source.Length * 1024 || node.Size > int.MaxValue)
        {
            throw Damaged("dossier trop grand");
        }

        for (long position = 0; position < node.Size; position += _directoryBlock)
        {
            var data = new byte[Math.Min(_directoryBlock, node.Size - position)];
            ReadAll(node, position, data);
            if (data.Length < 12)
            {
                throw Damaged("dossier illisible");
            }

            // Les noms suivent les entrées : la première dit où ils commencent, donc combien il y en a.
            int names = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
            if (names < 12 || names > data.Length || names % 12 != 0)
            {
                throw Damaged("dossier illisible");
            }

            for (var entry = 0; entry < names; entry += 12)
            {
                int start = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(entry + 8));
                var end = entry + 12 < names ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(entry + 20)) : data.Length;
                if (start < names || end < start || end > data.Length)
                {
                    throw Damaged("dossier illisible");
                }

                var text = data.AsSpan(start, end - start);
                if (text.IndexOf((byte)0) is >= 0 and var zero)
                {
                    text = text[..zero];
                }

                var name = Encoding.UTF8.GetString(text);
                if (name is not ("." or ".."))
                {
                    result.Add(ReadNode(name, BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(entry))));
                }
            }
        }

        return result;
    }

    public override Stream OpenRead(ImageNode file) => new SourceStream(new NodeSource(this, (Node)file));

    protected override void Dispose(bool disposing) => _codec.Dispose();

    private Node ReadNode(string name, long number)
    {
        var inMetabox = (number & InMetaboxBit) != 0;
        if (inMetabox && _metabox is null)
        {
            throw Damaged("élément introuvable");
        }

        var area = inMetabox ? _metabox! : _source;
        var position = checked((inMetabox ? 0 : _metadata) + ((number & ~InMetaboxBit) << 5));
        Span<byte> data = stackalloc byte[64];
        area.Read(position, data[..32]);
        int format = BinaryPrimitives.ReadUInt16LittleEndian(data);
        var isLong = (format & 1) != 0;
        var layout = format >> 1 & 7;
        if ((format & ~0x1F) != 0 || layout > 4)
        {
            throw Damaged("élément inconnu");
        }

        if (isLong)
        {
            area.Read(position + 32, data[32..]);
        }

        int attributes = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        int mode = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        var high = isLong || (format & 0x10) != 0 && (mode & 0xF000) != 0x4000 ? BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) : (ushort)0;
        var value = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
        var size = isLong ? BinaryPrimitives.ReadInt64LittleEndian(data[8..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        if (size < 0)
        {
            throw Damaged("taille impossible");
        }

        var node = new Node(name, mode, number, this)
        {
            Size = size,
            Owner = isLong ? BinaryPrimitives.ReadInt32LittleEndian(data[24..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[24..]),
            Group = isLong ? BinaryPrimitives.ReadInt32LittleEndian(data[28..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[26..]),
            Modified = isLong ? NodeTime(BinaryPrimitives.ReadInt64LittleEndian(data[32..])) : NodeTime(_epoch + BinaryPrimitives.ReadUInt32LittleEndian(data[12..])),
            Device = value,
            Layout = layout,
            Area = area,
            Attributes = position + (isLong ? 64 : 32),
            AttributesSize = attributes == 0 ? 0 : 12 + ((attributes - 1) * 4),
            Block = value == uint.MaxValue && (high == 0 || high == ushort.MaxValue) ? NoBlock : value | (long)high << 32,
        };
        if (node.Type != LinuxEntryType.Link)
        {
            return node;
        }

        if (size > 65536)
        {
            throw Damaged("lien trop long");
        }

        var target = new byte[size];
        ReadAll(node, 0, target);
        return node.WithLink(Encoding.UTF8.GetString(target));
    }

    private static DateTimeOffset NodeTime(long seconds) => DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(seconds, -62135596800, 253402300799));

    private void ReadAll(Node node, long position, Span<byte> buffer)
    {
        while (buffer.Length > 0)
        {
            var count = ReadData(node, position, buffer);
            position += count;
            buffer = buffer[count..];
        }
    }

    /// <summary>Lit au moins un octet de <paramref name="node"/> ; la plage demandée est dans le fichier.</summary>
    private int ReadData(Node node, long position, Span<byte> buffer)
    {
        if (node.Layout is 1 or 3)
        {
            var map = node.GetMap();
            var extent = map.Find(position);
            var inside = position - extent.Start;
            var count = (int)Math.Min(buffer.Length, extent.Length - inside);
            switch (extent.Kind)
            {
                case ExtentKind.Hole:
                    buffer[..count].Clear();
                    return count;
                case ExtentKind.Fragment:
                    if (node.Id == _packed)
                    {
                        throw Damaged("extraits en boucle");
                    }

                    _packedNode ??= ReadNode(string.Empty, _packed);
                    if (extent.Physical < 0 || extent.Physical + inside > _packedNode.Size - count)
                    {
                        throw Damaged("extrait introuvable");
                    }

                    return ReadData(_packedNode, extent.Physical + inside, buffer[..count]);
                default:
                    var data = _blocks.Get(map, extent.Start, _ => Decode(node, extent));
                    data.AsSpan((int)inside, count).CopyTo(buffer);
                    return count;
            }
        }

        var (area, start, length) = Locate(node, position);
        var wanted = (int)Math.Min(buffer.Length, length);
        if (area is null)
        {
            buffer[..wanted].Clear();
        }
        else
        {
            area.Read(start, buffer[..wanted]);
        }

        return wanted;
    }

    /// <summary>Place d'un octet d'un fichier non compressé, et nombre d'octets qui le suivent ; sans source pour un trou.</summary>
    private (ImageSource? Area, long Start, long Length) Locate(Node node, long position)
    {
        var rest = node.Size - position;
        var after = node.Attributes + node.AttributesSize;
        switch (node.Layout)
        {
            case 0 when node.Block == NoBlock:
                return (null, 0, rest);
            case 0:
                return (_source, (node.Block << _blockBits) + position, rest);
            case 2:
                // Le dernier bloc, incomplet, suit l'élément.
                var tail = (node.Size - 1) >> _blockBits << _blockBits;
                return position >= tail ? (node.Area, after + position - tail, rest) : (_source, (node.Block << _blockBits) + position, tail - position);
            default:
                var format = (int)(node.Block & 0xFFFF);
                var bits = _blockBits + (format & 0x1F);
                if (bits > 62)
                {
                    throw Damaged("bloc impossible");
                }

                var isWide = (format & 0x20) != 0;
                var unit = isWide ? 8 : 4;
                var entry = ((after + unit - 1) / unit + (position >> bits)) * unit;
                long block;
                if (isWide)
                {
                    long value = node.Area.ReadUInt32(entry + 4);
                    var high = (format & 0x40) != 0 ? node.Area.ReadUInt16(entry) : 0;
                    block = value == uint.MaxValue && high is 0 or ushort.MaxValue ? NoBlock : value | (long)high << 32;
                }
                else
                {
                    var value = node.Area.ReadUInt32(entry);
                    block = value == uint.MaxValue ? NoBlock : value;
                }

                var inside = position & ((1L << bits) - 1);
                var length = Math.Min(rest, (1L << bits) - inside);
                return block == NoBlock ? (null, 0, length) : (_source, (block << _blockBits) + inside, length);
        }
    }

    private byte[] Decode(Node node, Extent extent)
    {
        if (extent.PackedSize is <= 0 or > MaxPacked || extent.Length > MaxExtent)
        {
            throw Damaged("extrait trop grand");
        }

        var data = extent.IsInline ? node.Area.Read(extent.Physical, extent.PackedSize) : _source.Read(extent.Physical, extent.PackedSize);
        var output = new byte[extent.Length];
        if (extent.Kind == ExtentKind.Stored)
        {
            if (output.Length > data.Length)
            {
                throw Damaged("extrait trop court");
            }

            // Un bloc « entrelacé » garde chaque octet à sa place dans le bloc : il commence au milieu et finit au début.
            var from = extent.IsInterlaced ? (int)(extent.Start & (data.Length - 1)) : 0;
            var first = Math.Min(output.Length, data.Length - from);
            data.AsSpan(from, first).CopyTo(output);
            data.AsSpan(0, output.Length - first).CopyTo(output.AsSpan(first));
            return output;
        }

        // Le contenu est calé sur la fin du bloc : les zéros de tête ne comptent pas.
        var compression = extent.Algorithm switch
        {
            0 => BlockCompression.Lz4,
            1 => BlockCompression.MicroLzma,
            2 => BlockCompression.Deflate,
            3 => BlockCompression.Zstd,
            _ => throw new NotSupportedException("Compression erofs inconnue."),
        };
        var hasPadding = compression != BlockCompression.Lz4 || (_features & ZeroPadding) != 0;
        var start = hasPadding ? data.AsSpan().IndexOfAnyExcept((byte)0) : 0;
        if (start < 0)
        {
            throw Damaged("extrait vide");
        }

        var truncate = extent.IsPartial || !hasPadding || compression == BlockCompression.Deflate;
        return _codec.Decode(compression, data, start, data.Length - start, output, truncate) == output.Length ? output : throw Damaged("extrait trop court");
    }

    /// <summary>Attribut <c>trusted.overlay.opaque</c> d'un dossier.</summary>
    private bool IsOpaque(Node node)
    {
        if (node.AttributesSize < 12)
        {
            return false;
        }

        var data = node.Area.Read(node.Attributes, node.AttributesSize);
        int shared = data[4];
        var position = 12 + (shared * 4);
        if (position > data.Length)
        {
            throw Damaged("attributs illisibles");
        }

        for (var i = 0; i < shared; i++)
        {
            var entry = _sharedAttributes + (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12 + (i * 4))) * 4L);
            var head = _source.Read(entry, 4);
            if (IsOpaque(_source.Read(entry, 4 + head[0] + Math.Min(1, (int)BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(2)))), 0))
            {
                return true;
            }
        }

        while (position + 4 <= data.Length && data[position] != 0)
        {
            if (IsOpaque(data, position))
            {
                return true;
            }

            position += (4 + data[position] + BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position + 2)) + 3) & ~3;
        }

        return false;
    }

    private bool IsOpaque(byte[] data, int position)
    {
        const int Trusted = 4;
        int length = data[position], index = data[position + 1];
        if (position + 4 + length >= data.Length || data[position + 4 + length] != (byte)'y')
        {
            return false;
        }

        var name = data.AsSpan(position + 4, length);
        return index == Trusted
            ? name.SequenceEqual("overlay.opaque"u8)
            : index >= 0x80 && index - 0x80 < _opaquePrefixes.Length && _opaquePrefixes[index - 0x80] && name.SequenceEqual("opaque"u8);
    }

    /// <summary>Débuts de noms d'attributs écrits une seule fois : vrai pour <c>trusted.overlay.</c>.</summary>
    private bool[] ReadPrefixes(int count, long start, bool isPlain)
    {
        var area = isPlain ? _source : _metabox ?? (_packed != 0 ? new NodeSource(this, _packedNode = ReadNode(string.Empty, _packed)) : _source);
        var result = new bool[count];
        var position = start * 4;
        for (var i = 0; i < count; i++)
        {
            int length = area.ReadUInt16(position);
            var data = area.Read(position + 2, Math.Min(length, 256));
            result[i] = data.Length > 0 && data[0] == 4 && data.AsSpan(1).SequenceEqual("overlay."u8);
            position = (position + 2 + length + 3) & ~3L;
        }

        return result;
    }

    private enum ExtentKind
    {
        Compressed,
        Stored,
        Fragment,
        Hole,
    }

    /// <summary>Extrait d'un fichier compressé d'un seul tenant.</summary>
    /// <param name="Kind">Nature.</param>
    /// <param name="Start">Position dans le fichier.</param>
    /// <param name="Length">Longueur décompressée.</param>
    /// <param name="Physical">Position dans l'image, ou dans le fichier des extraits communs.</param>
    /// <param name="PackedSize">Longueur dans l'image.</param>
    private readonly record struct Extent(ExtentKind Kind, long Start, long Length, long Physical, int PackedSize)
    {
        public int Algorithm { get; init; }

        /// <summary>L'extrait n'est que le début de ce que donne le bloc.</summary>
        public bool IsPartial { get; init; }

        public bool IsInline { get; init; }

        public bool IsInterlaced { get; init; }
    }

    private sealed class Node(string name, int mode, long number, Erofs owner) : ImageNode(name, mode, number)
    {
        private CompressedMap? _map;

        public int Layout { get; init; }

        /// <summary>Où lire l'élément et ses attributs.</summary>
        public required ImageSource Area { get; init; }

        public long Attributes { get; init; }

        public int AttributesSize { get; init; }

        public long Block { get; init; }

        public override bool IsOpaque => Type == LinuxEntryType.Directory && owner.IsOpaque(this);

        public CompressedMap GetMap() => _map ??= new CompressedMap(owner, this);

        public Node WithLink(string target) => new(Name, FileMode, Id, owner)
        {
            Size = Size, Owner = Owner, Group = Group, Modified = Modified, Device = Device, LinkTarget = target,
            Layout = Layout, Area = Area, Attributes = Attributes, AttributesSize = AttributesSize, Block = Block,
        };
    }

    /// <summary>Contenu d'un fichier de ce système.</summary>
    private sealed class NodeSource(Erofs owner, Node node) : ImageSource
    {
        public override long Length => node.Size;

        public override void Read(long offset, Span<byte> buffer)
        {
            Check(offset, buffer.Length);
            owner.ReadAll(node, offset, buffer);
        }
    }

    /// <summary>Table qui dit, pour chaque position d'un fichier compressé, dans quel extrait la trouver.</summary>
    private sealed class CompressedMap
    {
        private const int Plain = 0;
        private const int Head1 = 1;
        private const int Inside = 2;

        /// <summary>Marque, dans une distance, d'un nombre de blocs.</summary>
        private const int BlockCount = 1 << 11;

        private const int Compacted = 0x01;
        private const int BigFirst = 0x02;
        private const int BigSecond = 0x04;
        private const int InlineTail = 0x08;
        private const int Interlaced = 0x10;
        private const int FragmentTail = 0x20;

        private readonly Erofs _fs;
        private readonly Node _node;
        private readonly long _header;
        private readonly bool _isFull;
        private readonly bool _isWhole;
        private readonly int _advice;
        private readonly int _bits;
        private readonly int _algorithms;
        private readonly long _extents;
        private readonly long _fragment;
        private readonly int _inlineSize;
        private readonly long _inline;
        private readonly long _tail = -1;

        public CompressedMap(Erofs fs, Node node)
        {
            (_fs, _node, _isFull) = (fs, node, node.Layout == 1);
            _header = (node.Attributes + node.AttributesSize + 7) & ~7L;
            var head = node.Area.Read(_header, 8);
            if ((head[7] & 0x80) != 0)
            {
                // Fichier rangé en entier parmi les extraits communs.
                _isWhole = true;
                _fragment = BinaryPrimitives.ReadInt64LittleEndian(head) & long.MaxValue;
                return;
            }

            _advice = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(4));
            if (_isFull && (_advice & Compacted) != 0)
            {
                _bits = fs._blockBits + (head[7] & 15);
                _extents = BinaryPrimitives.ReadUInt32LittleEndian(head) | (long)BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(6)) << 32;
                return;
            }

            _bits = fs._blockBits + (head[7] & 15);
            _algorithms = head[6];
            if (!_isFull && _bits > 14)
            {
                throw Damaged("table des extraits illisible");
            }

            var hasFragment = (_advice & FragmentTail) != 0;
            _fragment = hasFragment ? BinaryPrimitives.ReadUInt32LittleEndian(head) : 0;
            _inlineSize = !hasFragment && (_advice & InlineTail) != 0 ? BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(2)) : 0;
            if (hasFragment || _inlineSize > 0)
            {
                // La fin du fichier n'est pas dans un bloc à elle : le dernier extrait est particulier.
                var last = LoadAt(node.Size - 1, out var index);
                (_tail, _inline) = (last.Number, index);
                _fragment |= hasFragment && _isFull ? last.Block << 32 : 0;
            }
        }

        public Extent Find(long position)
        {
            if (_isWhole || (_advice & FragmentTail) != 0 && _tail == 0)
            {
                return new Extent(ExtentKind.Fragment, 0, _node.Size, _fragment, 0);
            }

            if (_isFull && (_advice & Compacted) != 0)
            {
                return FindListed(position);
            }

            var head = LoadAt(position, out _);
            var start = (head.Number << _bits) + head.Offset;
            var length = Next(head.Number) - start;
            if (length <= position - start)
            {
                throw Damaged("extraits en désordre");
            }

            if (head.Number == _tail && _inlineSize == 0)
            {
                return new Extent(ExtentKind.Fragment, start, _node.Size - start, _fragment, 0);
            }

            var isTail = head.Number == _tail;
            return new Extent(
                head.Type == Plain ? ExtentKind.Stored : ExtentKind.Compressed,
                start,
                length,
                isTail ? _inline : head.Block << _fs._blockBits,
                isTail ? _inlineSize : checked(Blocks(head) << _fs._blockBits))
            {
                Algorithm = head.Type == Head1 ? _algorithms & 15 : _algorithms >> 4,
                IsPartial = head.IsPartial,
                IsInline = isTail,
                IsInterlaced = (_advice & Interlaced) != 0 && !isTail,
            };
        }

        /// <summary>Début de l'extrait qui contient une position, et place de l'enregistrement qui suit le sien dans la table.</summary>
        private Cluster LoadAt(long position, out long next)
        {
            var number = position >> _bits;
            var cluster = Load(number, false);
            next = cluster.Next;
            var back = cluster.Type == Inside ? cluster.Back : (position & ((1L << _bits) - 1)) >= cluster.Offset ? 0 : 1;
            while (back > 0)
            {
                number -= back;
                if (number < 0)
                {
                    throw Damaged("table des extraits illisible");
                }

                cluster = Load(number, false);
                back = cluster.Type == Inside ? cluster.Back : 0;
                if (cluster.Type == Inside && back == 0)
                {
                    throw Damaged("table des extraits illisible");
                }
            }

            return cluster;
        }

        /// <summary>Position dans le fichier de l'extrait qui suit.</summary>
        private long Next(long number)
        {
            for (number++; number << _bits < _node.Size;)
            {
                var cluster = Load(number, true);
                if (cluster.Type != Inside)
                {
                    return Math.Min(_node.Size, (number << _bits) + cluster.Offset);
                }

                // D'anciennes versions de mkfs écrivent 0 au lieu de 1.
                number += Math.Max(1, cluster.Forward);
            }

            return _node.Size;
        }

        /// <summary>Nombre de blocs d'un extrait.</summary>
        private int Blocks(Cluster head)
        {
            if ((_advice & (head.Type == Head1 ? BigFirst : BigSecond)) == 0 || (head.Number + 1) << _bits >= _node.Size)
            {
                return 1;
            }

            var next = Load(head.Number + 1, false);
            return next.Type != Inside ? 1 : next.Blocks > 0 ? next.Blocks : throw Damaged("table des extraits illisible");
        }

        /// <param name="Number">Rang dans le fichier.</param>
        /// <param name="Type">Nature : début d'un extrait, ou suite.</param>
        /// <param name="Next">Position de l'enregistrement suivant dans l'image.</param>
        private readonly record struct Cluster(long Number, int Type, long Next)
        {
            /// <summary>Début de l'extrait dans cette part du fichier.</summary>
            public int Offset { get; init; }

            public long Block { get; init; }

            public bool IsPartial { get; init; }

            /// <summary>Distance du début de l'extrait.</summary>
            public int Back { get; init; }

            /// <summary>Distance de l'extrait suivant.</summary>
            public int Forward { get; init; }

            public int Blocks { get; init; }
        }

        private Cluster Load(long number, bool forward) => _isFull ? LoadFull(number) : LoadCompact(number, forward);

        private Cluster LoadFull(long number)
        {
            var position = _header + 16 + (number * 8);
            Span<byte> data = stackalloc byte[8];
            _node.Area.Read(position, data);
            int advice = BinaryPrimitives.ReadUInt16LittleEndian(data);
            var type = advice & 3;
            if (type == Inside)
            {
                int back = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
                var hasBlocks = (back & BlockCount) != 0;
                return new Cluster(number, type, position + 8)
                {
                    Back = hasBlocks ? 1 : back,
                    Blocks = hasBlocks ? back & ~BlockCount : 0,
                    Forward = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]),
                };
            }

            int offset = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
            return offset < 1 << _bits
                ? new Cluster(number, type, position + 8) { Offset = offset, Block = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]), IsPartial = (advice & 0x8000) != 0 }
                : throw Damaged("table des extraits illisible");
        }

        /// <summary>Table serrée : groupes de 2 parts sur 8 octets ou de 16 sur 32, terminés par le numéro du premier bloc.</summary>
        private Cluster LoadCompact(long number, bool forward)
        {
            var start = _header + 8;
            var total = (_node.Size + (1L << _fs._blockBits) - 1) >> _fs._blockBits;
            var before = ((32 - (start % 32)) / 4) & 7;
            var dense = (_advice & Compacted) != 0 && before < total ? (total - before) / 16 * 16 : 0;
            if (number >= total || dense > 0 && _bits > 12)
            {
                throw Damaged("table des extraits illisible");
            }

            var position = start;
            var width = 4;
            var index = number;
            if (index >= before)
            {
                position += before * 4;
                index -= before;
                if (index < dense)
                {
                    width = 2;
                }
                else
                {
                    position += dense * 2;
                    index -= dense;
                }
            }

            position += index * width;
            var count = width == 2 ? 16 : 2;
            var size = count * width;
            position -= position % size;
            var rank = (int)((index * width + (width == 4 && number >= before ? before * 4 + (dense * 2) + start : width == 4 ? start : start + (before * 4))) % size / width);
            Span<byte> pack = stackalloc byte[36];
            pack.Clear();
            _node.Area.Read(position, pack[..size]);
            var low = Math.Max(_bits, 12);
            var bits = (size - 4) * 8 / count;
            var (type, value) = Entry(pack, rank);
            var next = position + size;
            if (type == Inside)
            {
                var result = new Cluster(number, type, next) { Forward = forward ? Ahead(pack) : 0 };
                if ((value & BlockCount) != 0)
                {
                    return result with { Blocks = value & ~BlockCount, Back = 1 };
                }

                if (rank + 1 != count)
                {
                    return result with { Back = value };
                }

                // La dernière part du groupe donne la distance vers l'avant : celle vers l'arrière se déduit de la précédente.
                var (previousType, previous) = Entry(pack, rank - 1);
                return result with { Back = previousType != Inside ? 1 : (previous & BlockCount) != 0 ? 2 : previous + 1 };
            }

            // Bloc = numéro du groupe + blocs des extraits qui précèdent dans ce groupe.
            var isBig = (_advice & BigFirst) != 0;
            var blocks = isBig ? 0 : 1;
            for (var i = rank; i > 0;)
            {
                var (kind, distance) = Entry(pack, --i);
                if (kind != Inside)
                {
                    blocks++;
                }
                else if (!isBig)
                {
                    i -= distance;
                    blocks += i >= 0 ? 1 : 0;
                }
                else if ((distance & BlockCount) != 0)
                {
                    i--;
                    blocks += distance & ~BlockCount;
                }
                else
                {
                    i -= distance > 1 ? distance - 2 : throw Damaged("table des extraits illisible");
                }
            }

            return new Cluster(number, type, next) { Offset = value, Block = BinaryPrimitives.ReadUInt32LittleEndian(pack[(size - 4)..]) + (long)blocks };

            (int Type, int Value) Entry(ReadOnlySpan<byte> pack, int i)
            {
                var at = bits * i;
                var raw = BinaryPrimitives.ReadUInt32LittleEndian(pack[(at / 8)..]) >> (at & 7);
                return ((int)(raw >> low) & 3, (int)(raw & ((1u << low) - 1)));
            }

            int Ahead(ReadOnlySpan<byte> pack)
            {
                var distance = 0;
                var value = 0;
                for (var i = rank; i < count; i++)
                {
                    (var kind, value) = Entry(pack, i);
                    if (kind != Inside)
                    {
                        return distance;
                    }

                    distance++;
                }

                return (value & BlockCount) == 0 ? distance + value - 1 : distance;
            }
        }

        /// <summary>Extraits énumérés un par un, au lieu d'une table par part de fichier.</summary>
        private Extent FindListed(long position)
        {
            var size = 4 << (_advice >> 1 & 3);
            var table = (_header + 8 + size - 1) / size * size;
            long low = 0, high = _extents;
            if (size < 16)
            {
                // Extraits de longueur égale ; avec 4 octets, ils se suivent aussi dans l'image.
                var number = position >> _bits;
                long physical;
                if (size == 4)
                {
                    physical = BinaryPrimitives.ReadInt64LittleEndian(_node.Area.Read(table, 8));
                    table += 8;
                    for (long i = 0; i < number; i++)
                    {
                        physical += _node.Area.ReadUInt32(table + (i * 4)) & ((MaxPacked << 1) - 1);
                    }
                }
                else
                {
                    physical = _node.Area.ReadUInt32(table + (number * 8) + 4);
                }

                var start = number << _bits;
                return Listed(_node.Area.ReadUInt32(table + (number * size)), physical, start, Math.Min(_node.Size, start + (1L << _bits)), size > 4);
            }

            while (high - low > 1)
            {
                var middle = low + ((high - low) / 2);
                (low, high) = StartOf(middle) <= position ? (middle, high) : (low, middle);
            }

            if (_extents == 0 || StartOf(low) > position)
            {
                throw Damaged("table des extraits illisible");
            }

            var data = _node.Area.Read(table + (low * size), 16);
            var end = low + 1 < _extents ? StartOf(low + 1) : _node.Size;
            return Listed(BinaryPrimitives.ReadUInt32LittleEndian(data), BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(4)), StartOf(low), Math.Min(end, _node.Size), true);

            long StartOf(long number)
            {
                var at = table + (number * size) + 12;
                return _node.Area.ReadUInt32(at) | (size > 16 ? (long)_node.Area.ReadUInt32(at + 4) << 32 : 0);
            }
        }

        private Extent Listed(uint packed, long physical, long start, long end, bool hasPhysical)
        {
            if (end <= start)
            {
                throw Damaged("extraits en désordre");
            }

            if (end == _node.Size && (_advice & FragmentTail) != 0)
            {
                return new Extent(ExtentKind.Fragment, start, end - start, packed | (hasPhysical ? physical << 32 : 0), 0);
            }

            var size = (int)(packed & ((MaxPacked << 1) - 1));
            var format = (int)(packed >> 28);
            var block = (1L << _fs._blockBits) - 1;
            return size == 0
                ? new Extent(ExtentKind.Hole, start, end - start, 0, 0)
                : new Extent(format == 0 ? ExtentKind.Stored : ExtentKind.Compressed, start, end - start, physical, size)
                {
                    Algorithm = format - 1,
                    IsPartial = (packed & 1 << 27) != 0,
                    IsInterlaced = (_advice & Interlaced) != 0 && ((physical | (long)size) & block) == 0,
                };
        }
    }
}
