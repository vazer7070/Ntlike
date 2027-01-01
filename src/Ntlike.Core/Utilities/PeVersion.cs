using System.Buffers.Binary;

namespace Ntlike.Core.Utilities;

/// <summary>Version d'un fichier exécutable Windows, lue sans l'aide du système (l'image peut être montée ailleurs que sous Windows).</summary>
public static class PeVersion
{
    private const int MaxSections = 96;

    /// <summary>« VS_VERSION_INFO » en UTF-16 : la structure le suit, alignée sur quatre octets.</summary>
    private static readonly byte[] Name = System.Text.Encoding.Unicode.GetBytes("VS_VERSION_INFO\0");

    private static ReadOnlySpan<byte> Signature => [0xBD, 0x04, 0xEF, 0xFE, 0x00, 0x00, 0x01, 0x00];

    /// <summary>Version de la ressource <c>VS_FIXEDFILEINFO</c> ; null si le fichier n'en a pas, ou n'est pas un exécutable.</summary>
    public static Version? Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 12);
        return Read(stream);
    }

    /// <inheritdoc cref="Read(string)"/>
    /// <remarks>
    /// Un programme peut en contenir d'autres, avec leur version : le moteur de l'antivirus porte celles des bibliothèques qu'il imite. Seule compte
    /// celle que les en-têtes désignent ; le fichier n'est parcouru que s'ils ne se lisent pas.
    /// </remarks>
    public static Version? Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek)
        {
            return Search(stream);
        }

        var start = stream.Position;
        try
        {
            return new Resources(stream, start).ReadVersion();
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            stream.Position = start;
            return Search(stream);
        }
    }

    /// <summary>Première version trouvée en parcourant le fichier.</summary>
    private static Version? Search(Stream stream)
    {
        const int Padding = 4;
        var needed = Name.Length + Padding + 16;
        var buffer = new byte[1 << 20];
        var kept = 0;
        var isFirst = true;
        int read;
        while ((read = stream.ReadAtLeast(buffer.AsSpan(kept), buffer.Length - kept, throwOnEndOfStream: false)) > 0)
        {
            var data = buffer.AsSpan(0, kept + read);
            if (isFirst && !data.StartsWith("MZ"u8))
            {
                return null;
            }

            isFirst = false;
            if (Find(data, Padding) is { } version)
            {
                return version;
            }

            if (data.Length < buffer.Length)
            {
                return null;
            }

            kept = needed;
            data[^kept..].CopyTo(buffer);
        }

        return null;
    }

    private static Version? Find(ReadOnlySpan<byte> data, int padding)
    {
        for (var start = 0; data[start..].IndexOf(Name) is >= 0 and var found; start += found + Name.Length)
        {
            var after = data[(start + found + Name.Length)..];
            if (after[..Math.Min(after.Length, padding + Signature.Length)].IndexOf(Signature) is >= 0 and var at && at + 16 <= after.Length)
            {
                var high = BinaryPrimitives.ReadUInt32LittleEndian(after[(at + 8)..]);
                var low = BinaryPrimitives.ReadUInt32LittleEndian(after[(at + 12)..]);
                return new Version((int)(high >> 16), (int)(high & 0xFFFF), (int)(low >> 16), (int)(low & 0xFFFF));
            }
        }

        return null;
    }

    /// <summary>Ressources d'un exécutable, lues sans charger le fichier : les définitions de l'antivirus dépassent cent mégaoctets.</summary>
    private sealed class Resources(Stream stream, long start)
    {
        /// <summary>Version du fichier ; null s'il n'en donne pas.</summary>
        /// <exception cref="InvalidDataException">Le fichier n'est pas un exécutable, ou il est abîmé.</exception>
        /// <exception cref="EndOfStreamException">Le fichier est coupé.</exception>
        public Version? ReadVersion()
        {
            const int VersionType = 16;
            const int MaxVersionSize = 1 << 16;
            long pe = Number(0x3C);
            var header = Bytes(pe, 26);
            if (!Bytes(0, 2).AsSpan().SequenceEqual("MZ"u8) || !header.AsSpan(0, 4).SequenceEqual("PE\0\0"u8))
            {
                throw new InvalidDataException();
            }

            var optional = pe + 24;
            var directories = optional + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(24)) switch
            {
                0x10B => 96,
                0x20B => 112,
                _ => throw new InvalidDataException(),
            };
            if (Number(directories - 4) <= 2 || Number(directories + 16) is not (> 0 and var address))
            {
                return null;
            }

            var count = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6));
            if (count > MaxSections)
            {
                throw new InvalidDataException();
            }

            var sections = Bytes(optional + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(20)), count * 40);
            var root = Offset(sections, address);

            // Type, puis nom, puis langue : la première de chaque.
            var entry = Child(root, 0, VersionType);
            for (var level = 0; level < 2 && entry is { } folder; level++)
            {
                entry = (folder & 0x8000_0000) == 0 ? throw new InvalidDataException() : Child(root, folder & 0x7FFF_FFFF, null);
            }

            return entry is { } data
                ? Find(Bytes(Offset(sections, Number(root + data)), (int)Math.Min(Number(root + data + 4), MaxVersionSize)), 4)
                : null;
        }

        private uint? Child(long root, uint folder, uint? type)
        {
            var head = Bytes(root + folder, 16);
            var count = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(12)) + BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(14));
            var entries = Bytes(root + folder + 16, count * 8);
            for (var at = 0; at < entries.Length; at += 8)
            {
                if (type is null || BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(at)) == type)
                {
                    return BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(at + 4));
                }
            }

            return null;
        }

        private static long Offset(byte[] sections, uint address)
        {
            for (var at = 0; at < sections.Length; at += 40)
            {
                var (size, first) = (BinaryPrimitives.ReadUInt32LittleEndian(sections.AsSpan(at + 8)), BinaryPrimitives.ReadUInt32LittleEndian(sections.AsSpan(at + 12)));
                var (raw, offset) = (BinaryPrimitives.ReadUInt32LittleEndian(sections.AsSpan(at + 16)), BinaryPrimitives.ReadUInt32LittleEndian(sections.AsSpan(at + 20)));
                if (address >= first && address - first < Math.Max(size, raw))
                {
                    return (long)offset + (address - first);
                }
            }

            throw new InvalidDataException();
        }

        private uint Number(long offset) => BinaryPrimitives.ReadUInt32LittleEndian(Bytes(offset, 4));

        private byte[] Bytes(long offset, int count)
        {
            if (offset > stream.Length - start - count)
            {
                throw new EndOfStreamException();
            }

            stream.Position = start + offset;
            var bytes = new byte[count];
            stream.ReadExactly(bytes);
            return bytes;
        }
    }
}
