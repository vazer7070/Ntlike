using System.Buffers.Binary;

namespace Ntlike.App.Services.Desktop;

/// <summary>Dimensions d'une image, lues dans son en-tête.</summary>
public static class PictureSize
{
    /// <summary>Largeur et hauteur en pixels, ou null si le contenu n'est ni JPEG, ni PNG, ni BMP.</summary>
    public static (int Width, int Height)? Read(ReadOnlySpan<byte> content)
    {
        if (content.Length >= 24 && content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return (BinaryPrimitives.ReadInt32BigEndian(content[16..]), BinaryPrimitives.ReadInt32BigEndian(content[20..]));
        }

        if (content.Length >= 26 && content.StartsWith("BM"u8))
        {
            // Une hauteur négative désigne une image écrite de haut en bas.
            return BinaryPrimitives.ReadInt32LittleEndian(content[14..]) == 12
                ? (BinaryPrimitives.ReadUInt16LittleEndian(content[18..]), BinaryPrimitives.ReadUInt16LittleEndian(content[20..]))
                : (BinaryPrimitives.ReadInt32LittleEndian(content[18..]), Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(content[22..])));
        }

        return content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]) ? ReadJpeg(content) : null;
    }

    private static (int Width, int Height)? ReadJpeg(ReadOnlySpan<byte> content)
    {
        var offset = 2;
        while (offset + 9 <= content.Length && content[offset] == 0xFF)
        {
            var marker = content[offset + 1];
            if (marker == 0xFF)
            {
                offset++;
            }
            else if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                // Début d'image : longueur (2), précision (1), hauteur (2), largeur (2).
                return (BinaryPrimitives.ReadUInt16BigEndian(content[(offset + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(content[(offset + 5)..]));
            }
            else
            {
                offset += 2 + BinaryPrimitives.ReadUInt16BigEndian(content[(offset + 2)..]);
            }
        }

        return null;
    }
}
