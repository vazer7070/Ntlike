using System.Buffers.Binary;
using System.Text;

namespace Ntlike.Core.Downloads;

/// <summary>Nature d'un fichier d'image, lue dans son en-tête (sans DISM ni montage).</summary>
public enum WindowsImageFileKind
{
    /// <summary>Contenu non reconnu.</summary>
    Unknown,

    /// <summary>Image de disque ISO 9660 ou UDF.</summary>
    Iso,

    /// <summary>Fichier WIM, ESD ou SWM.</summary>
    Wim,

    /// <summary>Fichier ESD chiffré par Microsoft.</summary>
    EncryptedEsd,

    /// <summary>Disque virtuel VHD ou VHDX.</summary>
    VirtualDisk,
}

/// <summary>Reconnaissance des fichiers d'image Windows.</summary>
public static class WindowsImageFile
{
    private const int WimHeaderSize = 208;
    private const int XmlResourceOffset = 72;
    private const int MaxXmlSize = 16 * 1024 * 1024;
    private const int FirstVolumeDescriptor = 0x8000;

    private const int WimFlagsOffset = 16;
    private const uint WimSpanned = 0x8;
    private const uint WimLzms = 0x80000;
    private const int VhdFooterSize = 512;

    private static readonly string[] WimExtensions = [".wim", ".esd", ".swm"];

    private static readonly string[] VolumeIdentifiers = ["CD001", "BEA01", "NSR02", "NSR03"];

    /// <summary>Lit la nature d'un fichier.</summary>
    /// <exception cref="IOException">Lecture impossible.</exception>
    public static WindowsImageFileKind Identify(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[WimHeaderSize];
        if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length && header.StartsWith("MSWIM\0\0\0"u8))
        {
            return IsEncrypted(stream, header) ? WindowsImageFileKind.EncryptedEsd : WindowsImageFileKind.Wim;
        }

        if (header.StartsWith("vhdxfile"u8) || HasVhdFooter(stream))
        {
            return WindowsImageFileKind.VirtualDisk;
        }

        Span<byte> descriptor = stackalloc byte[6];
        for (var sector = 0; sector < 4; sector++)
        {
            stream.Position = Math.Min(stream.Length, FirstVolumeDescriptor + (sector * 2048));
            if (stream.ReadAtLeast(descriptor, descriptor.Length, throwOnEndOfStream: false) == descriptor.Length
                && VolumeIdentifiers.Contains(Encoding.ASCII.GetString(descriptor[1..])))
            {
                return WindowsImageFileKind.Iso;
            }
        }

        return WindowsImageFileKind.Unknown;
    }

    /// <summary>Extension qui convient au contenu d'un fichier ; celle déclarée reste si elle convient, ou si le contenu n'est pas reconnu.</summary>
    /// <param name="path">Fichier.</param>
    /// <param name="declared">Extension déclarée.</param>
    /// <param name="serverName">Nom donné par le serveur, s'il est connu.</param>
    /// <exception cref="IOException">Lecture impossible.</exception>
    public static string ExtensionOf(string path, string declared, string? serverName = null)
    {
        ArgumentNullException.ThrowIfNull(declared);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[WimHeaderSize];
        stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        switch (Identify(path))
        {
            case WindowsImageFileKind.Iso:
                return Fits(declared, ".iso") ? declared : ".iso";
            case WindowsImageFileKind.VirtualDisk:
                var disk = header.StartsWith("vhdxfile"u8) ? ".vhdx" : ".vhd";
                return Fits(declared, disk) ? declared : disk;
            case WindowsImageFileKind.Wim when !WimExtensions.Contains(declared, StringComparer.OrdinalIgnoreCase):
                var flags = BinaryPrimitives.ReadUInt32LittleEndian(header[WimFlagsOffset..]);
                var named = Path.GetExtension(serverName ?? string.Empty).ToLowerInvariant();
                return (flags & WimLzms) != 0 ? ".esd" : (flags & WimSpanned) != 0 ? ".swm" : WimExtensions.Contains(named) ? named : ".wim";
            default:
                return declared;
        }

        static bool Fits(string declared, string expected) => declared.Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasVhdFooter(Stream stream)
    {
        if (stream.Length < VhdFooterSize)
        {
            return false;
        }

        Span<byte> cookie = stackalloc byte[8];
        stream.Position = stream.Length - VhdFooterSize;
        stream.ReadExactly(cookie);
        return cookie.SequenceEqual("conectix"u8);
    }

    /// <summary>Le XML d'un ESD chiffré décrit son chiffrement dans un élément <c>ENCRYPTED</c>.</summary>
    private static bool IsEncrypted(Stream stream, ReadOnlySpan<byte> header)
    {
        // Ressource XML : taille sur 7 octets, 1 octet d'indicateurs, puis position sur 8 octets.
        var size = BinaryPrimitives.ReadInt64LittleEndian(header[XmlResourceOffset..]) & 0x00FF_FFFF_FFFF_FFFF;
        var offset = BinaryPrimitives.ReadInt64LittleEndian(header[(XmlResourceOffset + 8)..]);
        if (size <= 0 || size > MaxXmlSize || offset < WimHeaderSize || offset > stream.Length - size)
        {
            return false;
        }

        var xml = new byte[size];
        stream.Position = offset;
        stream.ReadExactly(xml);
        return Encoding.Unicode.GetString(xml).Contains("<ENCRYPTED", StringComparison.OrdinalIgnoreCase);
    }
}
