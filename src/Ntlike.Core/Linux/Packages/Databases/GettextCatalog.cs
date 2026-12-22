using System.Buffers.Binary;
using System.Text;

namespace Ntlike.Core.Linux.Packages.Databases;

/// <summary>Traductions d'un fichier <c>.mo</c> de gettext.</summary>
internal static class GettextCatalog
{
    /// <summary>Textes traduits, par texte d'origine ; vide si le fichier est abîmé. Les textes avec contexte ou pluriel gardent leur première forme.</summary>
    public static IReadOnlyDictionary<string, string> Read(ReadOnlySpan<byte> file)
    {
        var messages = new Dictionary<string, string>(StringComparer.Ordinal);
        if (file.Length < 28)
        {
            return messages;
        }

        bool isLittle;
        switch (BinaryPrimitives.ReadUInt32LittleEndian(file))
        {
            case 0x950412de:
                isLittle = true;
                break;
            case 0xde120495:
                isLittle = false;
                break;
            default:
                return messages;
        }

        var count = Number(file, 8, isLittle);
        var originals = Number(file, 12, isLittle);
        var translations = Number(file, 16, isLittle);
        if (originals + (8L * count) > file.Length || translations + (8L * count) > file.Length)
        {
            return messages;
        }

        for (var i = 0; i < count; i++)
        {
            if (Text(file, (int)originals + (8 * i), isLittle) is { Length: > 0 } original && Text(file, (int)translations + (8 * i), isLittle) is { Length: > 0 } translation)
            {
                messages.TryAdd(original.Split('\0')[0], translation.Split('\0')[0]);
            }
        }

        return messages;
    }

    private static uint Number(ReadOnlySpan<byte> file, int position, bool isLittle) =>
        isLittle ? BinaryPrimitives.ReadUInt32LittleEndian(file[position..]) : BinaryPrimitives.ReadUInt32BigEndian(file[position..]);

    private static string? Text(ReadOnlySpan<byte> file, int position, bool isLittle)
    {
        var length = Number(file, position, isLittle);
        var start = Number(file, position + 4, isLittle);
        return (long)start + length <= file.Length ? Encoding.UTF8.GetString(file.Slice((int)start, (int)length)) : null;
    }
}
