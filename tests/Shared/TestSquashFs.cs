using System.Buffers.Binary;
using System.Text;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Tests.Shared;

/// <summary>Écrit un système racine d'essai (<see cref="FakeLinuxRoot"/>) en squashfs 4.0 sans compression, lisible par NTLike et par Linux.</summary>
internal static class TestSquashFs
{
    private const int BlockSize = 131072;
    private const int Metadata = 8192;

    /// <param name="root">Contenu.</param>
    /// <param name="removed">Chemins que cette couche retire de celles du dessous.</param>
    public static byte[] Write(ILinuxRoot root, params string[] removed)
    {
        var data = new MemoryStream();
        data.Write(new byte[96]);
        var inodes = new MemoryStream();
        var directories = new MemoryStream();
        uint count = 0;

        // Comme overlayfs, une seule marque de retrait à plusieurs noms.
        (long Reference, uint Number, int Type) mark = removed.Length > 0 ? WriteInode(5, 0x2000, [.. BitConverter.GetBytes(removed.Length), .. new byte[4]]) : default;
        var (reference, _, _) = WriteDirectory("");

        var output = data;
        var inodeTable = output.Position;
        WriteMetadata(inodes.ToArray());
        var directoryTable = output.Position;
        WriteMetadata(directories.ToArray());

        // Un seul propriétaire : root.
        var ids = output.Position;
        WriteMetadata(new byte[4]);
        var idIndex = output.Position;
        output.Write(BitConverter.GetBytes(ids));
        var used = output.Position;
        output.Write(new byte[(4096 - (used % 4096)) % 4096]);

        var head = new byte[96];
        "hsqs"u8.CopyTo(head);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), count);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), BlockSize);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(22), 17);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(24), 0x0001 | 0x0002 | 0x0008 | 0x0010 | 0x0200);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(28), 4);
        BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(32), reference);
        BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(40), used);
        BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(48), idIndex);
        BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(56), -1);
        BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(64), inodeTable);
        BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(72), directoryTable);
        BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(80), directoryTable);
        BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(88), -1);
        output.Position = 0;
        output.Write(head);
        return output.ToArray();

        void WriteMetadata(byte[] content)
        {
            for (var i = 0; i < content.Length; i += Metadata)
            {
                var part = content.AsSpan(i, Math.Min(Metadata, content.Length - i));
                output.Write(BitConverter.GetBytes((ushort)(0x8000 | part.Length)));
                output.Write(part);
            }
        }

        (long Reference, uint Number, int Type) WriteDirectory(string path)
        {
            var items = root.List(path.Length == 0 ? "/" : path)
                .Select(e => (e.Name, Place: e.Type == LinuxEntryType.Directory ? WriteDirectory(path + "/" + e.Name) : WriteItem(path + "/" + e.Name, e)))
                .Concat(removed.Where(r => r[..r.LastIndexOf('/')] == path).Select(r => (Name: r[(r.LastIndexOf('/') + 1)..], Place: mark)))
                .OrderBy(i => i.Name, StringComparer.Ordinal)
                .ToList();
            var start = Place(directories);
            var from = directories.Position;
            foreach (var (name, place) in items)
            {
                var text = Encoding.UTF8.GetBytes(name);
                directories.Write(BitConverter.GetBytes(0));
                directories.Write(BitConverter.GetBytes((uint)(place.Reference >> 16)));
                directories.Write(BitConverter.GetBytes(place.Number));
                directories.Write(BitConverter.GetBytes((ushort)place.Reference));
                directories.Write(new byte[2]);
                directories.Write(BitConverter.GetBytes((ushort)place.Type));
                directories.Write(BitConverter.GetBytes((ushort)(text.Length - 1)));
                directories.Write(text);
            }

            return WriteInode(1, 0x1ED,
            [
                .. BitConverter.GetBytes((uint)(start >> 16)), .. BitConverter.GetBytes(2), .. BitConverter.GetBytes((ushort)(directories.Position - from + 3)),
                .. BitConverter.GetBytes((ushort)start), .. BitConverter.GetBytes(1),
            ]);
        }

        (long Reference, uint Number, int Type) WriteItem(string path, LinuxEntry entry)
        {
            if (entry.Type == LinuxEntryType.Link)
            {
                var target = Encoding.UTF8.GetBytes(entry.LinkTarget!);
                return WriteInode(3, 0x1FF, [.. BitConverter.GetBytes(1), .. BitConverter.GetBytes(target.Length), .. target]);
            }

            using var stream = root.OpenRead(path);
            var content = new byte[stream.Length];
            stream.ReadExactly(content);
            var start = data.Position;
            data.Write(content);
            var sizes = Enumerable.Range(0, (content.Length + BlockSize - 1) / BlockSize).SelectMany(i => BitConverter.GetBytes((uint)Math.Min(BlockSize, content.Length - (i * BlockSize)) | 1u << 24));
            return WriteInode(2, entry.Mode, [.. BitConverter.GetBytes((uint)start), .. BitConverter.GetBytes(uint.MaxValue), .. new byte[4], .. BitConverter.GetBytes(content.Length), .. sizes]);
        }

        (long Reference, uint Number, int Type) WriteInode(int type, int mode, byte[] body)
        {
            var place = Place(inodes);
            inodes.Write(BitConverter.GetBytes((ushort)type));
            inodes.Write(BitConverter.GetBytes((ushort)(mode & 0xFFF)));
            inodes.Write(new byte[4]);
            inodes.Write(BitConverter.GetBytes(1_700_000_000));
            inodes.Write(BitConverter.GetBytes(++count));
            inodes.Write(body);
            return (place, count, type);
        }
    }

    /// <summary>Position dans une table, telle que l'écrit squashfs : bloc de métadonnées, puis place dans ce bloc.</summary>
    private static long Place(Stream table) => (table.Position / Metadata * (Metadata + 2) << 16) | (table.Position % Metadata);
}
