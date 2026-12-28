using System.Buffers.Binary;
using System.IO.Compression;
using StbImageSharp;

namespace Ntlike.Core.Linux.Boot;

/// <summary>Images que GRUB et Plymouth savent lire : PNG non entrelacé, ou JPEG simple pour GRUB.</summary>
public static class LinuxPicture
{
    /// <summary>Au-delà, une image est refusée plutôt que d'occuper toute la mémoire.</summary>
    private const long MaxPixels = 200_000_000;

    private static readonly uint[] Crc = [.. Enumerable.Range(0, 256).Select(n => Enumerable.Range(0, 8).Aggregate((uint)n, (c, _) => (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1))];

    /// <summary>Extensions des images de l'ordinateur que <see cref="Convert"/> lit.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".png", ".jpg", ".jpeg", ".bmp", ".tga", ".gif", ".psd"];

    /// <summary>Rend l'image telle quelle si le démarrage sait la lire, sinon un PNG de même contenu, réduit à la taille donnée.</summary>
    /// <param name="content">Fichier image.</param>
    /// <param name="maxWidth">Largeur maximale, en pixels.</param>
    /// <param name="maxHeight">Hauteur maximale, en pixels.</param>
    /// <param name="onlyPng">Plymouth ne lit pas le JPEG.</param>
    /// <exception cref="InvalidDataException">Le fichier n'est pas une image lisible.</exception>
    public static byte[] Convert(byte[] content, int maxWidth, int maxHeight, bool onlyPng)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (ReadableSize(content, onlyPng) is { } size && size.Width <= maxWidth && size.Height <= maxHeight)
        {
            return content;
        }

        ImageResult image;
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            if (ImageInfo.FromStream(stream) is not { Width: > 0, Height: > 0 } info || (long)info.Width * info.Height > MaxPixels)
            {
                throw new InvalidDataException("Image illisible ou trop grande.");
            }

            image = ImageResult.FromMemory(content, ColorComponents.RedGreenBlueAlpha);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IndexOutOfRangeException or ArgumentException or EndOfStreamException or NotSupportedException or OverflowException or NullReferenceException)
        {
            throw new InvalidDataException("Image illisible.", ex);
        }

        var scale = Math.Min(1.0, Math.Min((double)maxWidth / image.Width, (double)maxHeight / image.Height));
        var (width, height) = (Math.Max(1, (int)Math.Round(image.Width * scale)), Math.Max(1, (int)Math.Round(image.Height * scale)));
        return WritePng(scale < 1 ? Reduce(image.Data, image.Width, image.Height, width, height) : image.Data, width, height);
    }

    /// <summary>Taille d'une image que le démarrage lit sans conversion ; null pour les autres.</summary>
    internal static (int Width, int Height)? ReadableSize(ReadOnlySpan<byte> content, bool onlyPng)
    {
        if (content.Length >= 29 && content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            var (depth, interlace) = (content[24], content[28]);
            return depth <= 8 && interlace == 0 ? (BinaryPrimitives.ReadInt32BigEndian(content[16..]), BinaryPrimitives.ReadInt32BigEndian(content[20..])) : null;
        }

        if (onlyPng || !content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]))
        {
            return null;
        }

        for (var offset = 2; offset + 10 <= content.Length && content[offset] == 0xFF;)
        {
            switch (content[offset + 1])
            {
                case 0xFF:
                    offset++;
                    break;

                // Simple, en couleurs ou en gris. Les autres débuts d'image (progressif, arithmétique) ne sont pas lus par GRUB.
                case 0xC0:
                    return content[offset + 9] is 1 or 3 && content[offset + 4] == 8
                        ? (BinaryPrimitives.ReadUInt16BigEndian(content[(offset + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(content[(offset + 5)..]))
                        : null;

                case >= 0xC1 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC):
                    return null;

                default:
                    offset += 2 + BinaryPrimitives.ReadUInt16BigEndian(content[(offset + 2)..]);
                    break;
            }
        }

        return null;
    }

    /// <summary>Réduction par moyenne des pixels couverts, la transparence comprise.</summary>
    private static byte[] Reduce(byte[] source, int fromWidth, int fromHeight, int width, int height)
    {
        var target = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var (top, bottom) = Span(y, fromHeight, height);
            for (var x = 0; x < width; x++)
            {
                var (left, right) = Span(x, fromWidth, width);
                long red = 0, green = 0, blue = 0, alpha = 0;
                for (var j = top; j < bottom; j++)
                {
                    for (var i = left; i < right; i++)
                    {
                        var p = ((j * (long)fromWidth) + i) * 4;
                        var a = source[p + 3];
                        red += source[p] * a;
                        green += source[p + 1] * a;
                        blue += source[p + 2] * a;
                        alpha += a;
                    }
                }

                var q = ((y * width) + x) * 4;
                if (alpha > 0)
                {
                    target[q] = (byte)(red / alpha);
                    target[q + 1] = (byte)(green / alpha);
                    target[q + 2] = (byte)(blue / alpha);
                    target[q + 3] = (byte)(alpha / ((bottom - top) * (right - left)));
                }
            }
        }

        return target;

        static (int From, int To) Span(int index, int from, int to)
        {
            var start = (int)((long)index * from / to);
            return (start, Math.Max(start + 1, (int)((long)(index + 1) * from / to)));
        }
    }

    /// <summary>PNG de 8 bits non entrelacé, sans canal de transparence s'il ne sert pas.</summary>
    private static byte[] WritePng(byte[] pixels, int width, int height)
    {
        var isOpaque = true;
        for (var i = 3; i < pixels.Length && isOpaque; i += 4)
        {
            isOpaque = pixels[i] == 255;
        }

        var depth = isOpaque ? 3 : 4;
        using var data = new MemoryStream();
        using (var zlib = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true))
        {
            // Filtre « Sub » : chaque octet moins celui du pixel de gauche.
            var line = new byte[1 + (width * depth)];
            line[0] = 1;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var p = ((y * (long)width) + x) * 4;
                    for (var c = 0; c < depth; c++)
                    {
                        line[1 + (x * depth) + c] = (byte)(pixels[p + c] - (x == 0 ? 0 : pixels[p - 4 + c]));
                    }
                }

                zlib.Write(line);
            }
        }

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = isOpaque ? (byte)2 : (byte)6;
        using var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(file, "IHDR"u8, header);
        Chunk(file, "IDAT"u8, data.ToArray());
        Chunk(file, "IEND"u8, []);
        return file.ToArray();
    }

    private static void Chunk(MemoryStream file, ReadOnlySpan<byte> type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        file.Write(number);
        file.Write(type);
        file.Write(data);
        var sum = 0xFFFFFFFF;
        foreach (var value in (byte[])[.. type, .. data])
        {
            sum = Crc[(sum ^ value) & 0xFF] ^ (sum >> 8);
        }

        BinaryPrimitives.WriteUInt32BigEndian(number, ~sum);
        file.Write(number);
    }
}
