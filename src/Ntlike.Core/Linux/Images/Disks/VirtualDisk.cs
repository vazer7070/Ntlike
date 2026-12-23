using System.Buffers.Binary;
using System.Text;
using Ntlike.Core.Linux.Images.Compression;
using Ntlike.Core.Linux.Images.FileSystems;

namespace Ntlike.Core.Linux.Images.Disks;

/// <summary>Format d'un disque de machine virtuelle.</summary>
public enum DiskFormat
{
    Raw,
    Qcow2,
    Vhdx,
    Vhd,
    Vmdk,
    Vdi,
}

/// <summary>Octets d'un disque, lus dans le fichier qui le contient, quel que soit son format.</summary>
internal static class VirtualDisk
{
    /// <summary>Format annoncé par l'en-tête du fichier ; <see cref="DiskFormat.Raw"/> si rien ne l'annonce.</summary>
    public static DiskFormat FormatOf(ImageSource file)
    {
        if (file.Length < 1024)
        {
            return DiskFormat.Raw;
        }

        var head = file.Read(0, 512).AsSpan();
        return head.StartsWith("QFI\u00fb"u8[..3]) && head[3] == 0xFB ? DiskFormat.Qcow2
            : head.StartsWith("vhdxfile"u8) ? DiskFormat.Vhdx
            : head.StartsWith("KDMV"u8) || head.StartsWith("# Disk DescriptorFile"u8) ? DiskFormat.Vmdk
            : BinaryPrimitives.ReadUInt32LittleEndian(head[64..]) == 0xBEDA107F ? DiskFormat.Vdi
            : head.StartsWith("conectix"u8) || file.Read(file.Length - 512, 8).AsSpan().SequenceEqual("conectix"u8) ? DiskFormat.Vhd
            : DiskFormat.Raw;
    }

    /// <summary>Contenu du disque ; <paramref name="file"/> reste ouvert par l'appelant.</summary>
    /// <exception cref="NotSupportedException">Disque dépendant d'un autre fichier, chiffré, ou d'une variante inconnue.</exception>
    public static ImageSource Open(ImageSource file) => FormatOf(file) switch
    {
        DiskFormat.Qcow2 => new Qcow2(file),
        DiskFormat.Vhdx => new Vhdx(file),
        DiskFormat.Vmdk => new Vmdk(file),
        DiskFormat.Vdi => new Vdi(file),
        DiskFormat.Vhd => Vhd.Open(file),
        _ => file.Slice(0, file.Length),
    };

    internal static NotSupportedException NeedsParent() => new("Ce disque dépend d'un autre fichier : il faut d'abord les fusionner.");

    internal static InvalidDataException Damaged() => new("Disque abîmé : en-tête illisible.");
}

/// <summary>Disque découpé en blocs de même taille, chacun quelque part dans le fichier, ou absent et donc à zéro.</summary>
internal abstract class BlockDisk : ImageSource
{
    private readonly BlockCache<byte[]> _tables = new(8 * 1024 * 1024, b => b.Length);

    protected BlockDisk(ImageSource file, long length, long blockSize)
    {
        if (length <= 0 || blockSize < 512 || !long.IsPow2(blockSize))
        {
            throw VirtualDisk.Damaged();
        }

        (File, Length, BlockSize) = (file, length, blockSize);
    }

    public override long Length { get; }

    protected ImageSource File { get; }

    protected long BlockSize { get; }

    public override void Read(long offset, Span<byte> buffer)
    {
        Check(offset, buffer.Length);
        while (buffer.Length > 0)
        {
            var inside = offset % BlockSize;
            var part = buffer[..(int)Math.Min(buffer.Length, BlockSize - inside)];
            ReadBlock(offset / BlockSize, inside, part);
            offset += part.Length;
            buffer = buffer[part.Length..];
        }
    }

    /// <summary>Position du bloc dans le fichier, ou -1 s'il est absent.</summary>
    protected abstract long Locate(long block);

    protected virtual void ReadBlock(long block, long inside, Span<byte> buffer)
    {
        var position = Locate(block);
        if (position < 0)
        {
            buffer.Clear();
        }
        else
        {
            File.Read(position + inside, buffer);
        }
    }

    /// <summary>Nombre d'une table du fichier, lue et gardée par morceaux.</summary>
    protected ulong ReadEntry(long table, long index, int size, bool bigEndian = false)
    {
        const int Page = 4096;
        var position = checked(table + (index * size));
        var page = _tables.Get(this, position / Page, n => File.Read(n * Page, (int)Math.Min(Page, File.Length - (n * Page))));
        var data = page.AsSpan((int)(position % Page));
        if (data.Length < size)
        {
            throw Truncated();
        }

        return (size, bigEndian) switch
        {
            (8, true) => BinaryPrimitives.ReadUInt64BigEndian(data),
            (8, false) => BinaryPrimitives.ReadUInt64LittleEndian(data),
            (_, true) => BinaryPrimitives.ReadUInt32BigEndian(data),
            _ => BinaryPrimitives.ReadUInt32LittleEndian(data),
        };
    }
}

/// <summary>qcow2 (QEMU, images de cloud), blocs compressés compris.</summary>
internal sealed class Qcow2 : BlockDisk
{
    private const ulong OffsetMask = 0x00FF_FFFF_FFFF_FE00;

    private readonly BlockCache<byte[]> _clusters = new(32 * 1024 * 1024, b => b.Length);
    private readonly BlockCodec _codec = new();
    private readonly BlockCompression _compression;
    private readonly int _bits;
    private readonly long _table;
    private readonly long _tableLength;

    public Qcow2(ImageSource file)
        : this(file, file.Read(0, 112))
    {
    }

    private Qcow2(ImageSource file, byte[] head)
        : base(file, BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(24)), head[23] is >= 9 and <= 21 ? 1L << head[23] : 0)
    {
        _bits = head[23];
        var version = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(4));
        if (BinaryPrimitives.ReadUInt64BigEndian(head.AsSpan(8)) != 0)
        {
            throw VirtualDisk.NeedsParent();
        }

        // Bits 0 à 3 : arrêt brutal, dégât, données dans un autre fichier, autre compression.
        var features = version >= 3 ? BinaryPrimitives.ReadUInt64BigEndian(head.AsSpan(72)) : 0;
        if (version is < 2 or > 3 || BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(32)) != 0 || (features & ~0b1011UL) != 0)
        {
            throw new NotSupportedException("Variante de qcow2 non prise en charge.");
        }

        _compression = (features & 8) != 0 && head[104] == 1 ? BlockCompression.Zstd : BlockCompression.Deflate;
        _tableLength = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(36));
        _table = BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(40));
    }

    protected override long Locate(long block) => (long)(Entry(block) & OffsetMask);

    protected override void ReadBlock(long block, long inside, Span<byte> buffer)
    {
        var entry = Entry(block);
        if ((entry & (1UL << 62)) != 0)
        {
            var data = _clusters.Get(this, block, _ => Decompress(entry));
            data.AsSpan((int)inside, buffer.Length).CopyTo(buffer);
        }
        else if ((entry & 1) != 0 || (entry & OffsetMask) == 0)
        {
            buffer.Clear();
        }
        else
        {
            File.Read((long)(entry & OffsetMask) + inside, buffer);
        }
    }

    protected override void Dispose(bool disposing) => _codec.Dispose();

    private ulong Entry(long block)
    {
        var first = block >> (_bits - 3);
        var table = first < _tableLength ? (long)(ReadEntry(_table, first, 8, bigEndian: true) & OffsetMask) : throw VirtualDisk.Damaged();
        return table == 0 ? 0 : ReadEntry(table, block & ((1L << (_bits - 3)) - 1), 8, bigEndian: true);
    }

    private byte[] Decompress(ulong entry)
    {
        var shift = 62 - (_bits - 8);
        var position = (long)(entry & ((1UL << shift) - 1));
        var sectors = (int)(entry >> shift & ((1UL << (_bits - 8)) - 1)) + 1;
        var length = (int)Math.Min((sectors * 512) - (position & 511), File.Length - position);
        var output = new byte[1 << _bits];
        return length > 0 && _codec.Decode(_compression, File.Read(position, length), 0, length, output, truncate: true) == output.Length ? output : throw VirtualDisk.Damaged();
    }
}

/// <summary>VHDX (Hyper-V, WSL). Le journal n'est pas rejoué : un disque détaché proprement n'en a pas besoin.</summary>
internal sealed class Vhdx : BlockDisk
{
    private readonly long _table;
    private readonly long _ratio;

    public Vhdx(ImageSource file)
        : this(file, ReadLayout(file))
    {
    }

    private Vhdx(ImageSource file, (long Table, long Length, uint BlockSize, uint Sector) layout)
        : base(file, layout.Length, layout.BlockSize)
    {
        _table = layout.Table;
        _ratio = ((long)layout.Sector << 23) / layout.BlockSize is var ratio && layout.Sector is 512 or 4096 && ratio > 0 ? ratio : throw VirtualDisk.Damaged();
    }

    protected override long Locate(long block)
    {
        // Un plan de secteurs s'intercale après chaque groupe de blocs.
        var entry = ReadEntry(_table, block + (block / _ratio), 8);
        return (entry & 7) is 6 or 7 ? (long)(entry & ~0xFFFFFUL) : -1;
    }

    private static (long Table, long Length, uint BlockSize, uint Sector) ReadLayout(ImageSource file)
    {
        long table = 0, metadata = 0;
        var regions = file.Read(192 * 1024, 64 * 1024);
        for (var i = 0; i < Math.Min(2047, BinaryPrimitives.ReadUInt32LittleEndian(regions.AsSpan(8))); i++)
        {
            var entry = regions.AsSpan(16 + (i * 32), 32);
            var offset = BinaryPrimitives.ReadInt64LittleEndian(entry[16..]);
            table = new Guid(entry[..16]) == new Guid("2DC27766-F623-4200-9D64-115E9BFD4A08") ? offset : table;
            metadata = new Guid(entry[..16]) == new Guid("8B7CA206-4790-4B9A-B8FE-575F050F886E") ? offset : metadata;
        }

        if (!regions.AsSpan().StartsWith("regi"u8) || table <= 0 || metadata <= 0)
        {
            throw VirtualDisk.Damaged();
        }

        long length = 0;
        uint blockSize = 0, sector = 0;
        var items = file.Read(metadata, 64 * 1024);
        for (var i = 0; i < Math.Min(2047, (int)BinaryPrimitives.ReadUInt16LittleEndian(items.AsSpan(10))); i++)
        {
            var entry = items.AsSpan(32 + (i * 32), 32);
            var position = metadata + BinaryPrimitives.ReadUInt32LittleEndian(entry[16..]);
            switch (new Guid(entry[..16]).ToString())
            {
                case "caa16737-fa36-4d43-b3b6-33f0aa44e76b":
                    blockSize = file.ReadUInt32(position);
                    if ((file.ReadUInt32(position + 4) & 2) != 0)
                    {
                        throw VirtualDisk.NeedsParent();
                    }

                    break;
                case "2fa54224-cd1b-4876-b211-5dbed83bf4b8":
                    length = BinaryPrimitives.ReadInt64LittleEndian(file.Read(position, 8));
                    break;
                case "8141bf1d-a96f-4709-ba47-f233a8faab5f":
                    sector = file.ReadUInt32(position);
                    break;
            }
        }

        return (table, length, blockSize, sector);
    }
}

/// <summary>VHD dynamique (Virtual PC, Azure) ; un VHD fixe est un disque brut suivi de 512 octets.</summary>
internal sealed class Vhd : BlockDisk
{
    private readonly long _table;
    private readonly long _entries;
    private readonly long _bitmap;

    private Vhd(ImageSource file, long length, byte[] head)
        : base(file, length, BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(32)))
    {
        _table = BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(16));
        _entries = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(28));
        _bitmap = ((BlockSize / 512 / 8) + 511) / 512 * 512;
    }

    public static ImageSource Open(ImageSource file)
    {
        var footer = file.Read(file.Length - 512, 512);
        var length = BinaryPrimitives.ReadInt64BigEndian(footer.AsSpan(48));
        switch (BinaryPrimitives.ReadUInt32BigEndian(footer.AsSpan(60)))
        {
            case 2:
                return file.Slice(0, Math.Min(length, file.Length - 512));
            case 3:
                var head = file.Read(BinaryPrimitives.ReadInt64BigEndian(footer.AsSpan(16)), 1024);
                return head.AsSpan().StartsWith("cxsparse"u8) ? new Vhd(file, length, head) : throw VirtualDisk.Damaged();
            case 4:
                throw VirtualDisk.NeedsParent();
            default:
                throw VirtualDisk.Damaged();
        }
    }

    protected override long Locate(long block)
    {
        var sector = block < _entries ? ReadEntry(_table, block, 4, bigEndian: true) : throw VirtualDisk.Damaged();
        return sector == uint.MaxValue ? -1 : ((long)sector * 512) + _bitmap;
    }
}

/// <summary>VDI (VirtualBox).</summary>
internal sealed class Vdi : BlockDisk
{
    private readonly long _table;
    private readonly long _data;
    private readonly long _extra;
    private readonly long _entries;

    public Vdi(ImageSource file)
        : this(file, file.Read(0, 512))
    {
    }

    private Vdi(ImageSource file, byte[] head)
        : base(file, BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(368)), BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(376)))
    {
        if (BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(76)) is not (1 or 2))
        {
            throw VirtualDisk.NeedsParent();
        }

        _table = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(340));
        _data = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(344));
        _extra = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(380));
        _entries = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(384));
    }

    protected override long Locate(long block)
    {
        var number = block < _entries ? ReadEntry(_table, block, 4) : throw VirtualDisk.Damaged();
        return number >= 0xFFFF_FFFE ? -1 : _data + ((long)number * (BlockSize + _extra)) + _extra;
    }
}

/// <summary>VMDK en un seul fichier : disque creux, ou compressé pour l'échange (OVA).</summary>
internal sealed class Vmdk : BlockDisk
{
    private readonly BlockCache<byte[]> _grains = new(32 * 1024 * 1024, b => b.Length);
    private readonly BlockCodec _codec = new();
    private readonly long _directory;
    private readonly long _tableLength;
    private readonly bool _isCompressed;

    public Vmdk(ImageSource file)
        : this(file, ReadHeader(file))
    {
    }

    private Vmdk(ImageSource file, byte[] head)
        : base(file, Sectors(head, 12), Sectors(head, 20))
    {
        _tableLength = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(44));
        _directory = Sectors(head, 56);
        _isCompressed = (BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(8)) & 0x10000) != 0;
        if (_tableLength is 0 or > 65536 || BlockSize > 16 * 1024 * 1024)
        {
            throw VirtualDisk.Damaged();
        }

        var descriptor = Sectors(head, 28);
        var length = (int)Math.Min(Sectors(head, 36), 64 * 1024);
        if (descriptor > 0 && length > 0 && ParentOf(Encoding.ASCII.GetString(file.Read(descriptor, length))) is not "ffffffff")
        {
            throw VirtualDisk.NeedsParent();
        }
    }

    protected override long Locate(long block)
    {
        var table = (long)ReadEntry(_directory, block / _tableLength, 4) * 512;
        var grain = table == 0 ? 0 : (long)ReadEntry(table, block % _tableLength, 4) * 512;
        return grain <= 512 ? -1 : grain;
    }

    protected override void ReadBlock(long block, long inside, Span<byte> buffer)
    {
        if (!_isCompressed || Locate(block) is < 0)
        {
            base.ReadBlock(block, inside, buffer);
            return;
        }

        _grains.Get(this, block, b => Decompress(Locate(b))).AsSpan((int)inside, buffer.Length).CopyTo(buffer);
    }

    protected override void Dispose(bool disposing) => _codec.Dispose();

    private byte[] Decompress(long position)
    {
        // Chaque bloc commence par son numéro (8 octets) et sa taille (4 octets). Le dernier d'un disque peut être incomplet.
        var length = File.ReadUInt32(position + 8);
        if (length > BlockSize * 2)
        {
            throw VirtualDisk.Damaged();
        }

        var output = new byte[BlockSize];
        _codec.Decode(BlockCompression.Gzip, File.Read(position + 12, (int)length), 0, (int)length, output);
        return output;
    }

    private static string? ParentOf(string descriptor) =>
        descriptor.Split('\n').FirstOrDefault(l => l.StartsWith("parentCID=", StringComparison.Ordinal))?[10..].Trim().ToLowerInvariant() ?? "ffffffff";

    private static long Sectors(byte[] head, int offset) => checked(BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(offset)) * 512);

    private static byte[] ReadHeader(ImageSource file)
    {
        var head = file.Read(0, 512);
        if (!head.AsSpan().StartsWith("KDMV"u8))
        {
            throw new NotSupportedException("Ce fichier .vmdk ne fait que décrire un disque rangé dans d'autres fichiers.");
        }

        // Un disque écrit d'une traite a sa table à la fin : l'en-tête utile est répété 1024 octets avant la fin.
        return BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(56)) == -1 ? file.Read(file.Length - 1024, 512) : head;
    }
}
