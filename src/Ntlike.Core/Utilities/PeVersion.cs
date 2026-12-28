using System.Buffers.Binary;

namespace Ntlike.Core.Utilities;

/// <summary>Version d'un fichier exécutable Windows, lue sans l'aide du système (l'image peut être montée ailleurs que sous Windows).</summary>
public static class PeVersion
{
    private static ReadOnlySpan<byte> Signature => [0xBD, 0x04, 0xEF, 0xFE, 0x00, 0x00, 0x01, 0x00];

    /// <summary>Version de la ressource <c>VS_FIXEDFILEINFO</c> ; null si le fichier n'en a pas, ou n'est pas un exécutable.</summary>
    public static Version? Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        return Read(stream);
    }

    /// <inheritdoc cref="Read(string)"/>
    public static Version? Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        const int Needed = 16;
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
            if (data.IndexOf(Signature) is >= 0 and var at && at + Needed <= data.Length)
            {
                var high = BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 8)..]);
                var low = BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 12)..]);
                return new Version((int)(high >> 16), (int)(high & 0xFFFF), (int)(low >> 16), (int)(low & 0xFFFF));
            }

            if (data.Length < buffer.Length)
            {
                return null;
            }

            kept = Needed;
            data[^kept..].CopyTo(buffer);
        }

        return null;
    }
}
