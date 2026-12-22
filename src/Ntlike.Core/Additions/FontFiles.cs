using System.Buffers.Binary;
using System.Text;

namespace Ntlike.Core.Additions;

/// <summary>Nom d'une police tel que Windows l'inscrit au registre, lu dans la table <c>name</c> (OpenType).</summary>
internal static class FontFiles
{
    public const string Key = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts";

    public static readonly string[] Extensions = [".ttf", ".otf", ".ttc", ".otc"];

    /// <summary>Nom complet suivi du format (<c>Arial Bold (TrueType)</c>), noms d'une collection joints par « &amp; » ; null si le fichier n'est pas une police.</summary>
    public static string? RegistryName(ReadOnlySpan<byte> file)
    {
        try
        {
            var tag = Encoding.Latin1.GetString(file[..4]);
            var offsets = new List<int>();
            if (tag == "ttcf")
            {
                var count = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(file[8..]), 256);
                for (var i = 0; i < count; i++)
                {
                    offsets.Add(checked((int)BinaryPrimitives.ReadUInt32BigEndian(file[(12 + (4 * i))..])));
                }
            }
            else if (tag is "\0\u0001\0\0" or "OTTO" or "true")
            {
                offsets.Add(0);
            }

            var names = new List<string>();
            var format = "TrueType";
            foreach (var offset in offsets)
            {
                if (FullName(file, offset) is not { } name)
                {
                    return null;
                }

                names.Add(name);
                if (Encoding.Latin1.GetString(file.Slice(offset, 4)) == "OTTO")
                {
                    format = "OpenType";
                }
            }

            return names.Count == 0 ? null : string.Join(" & ", names.Distinct()) + $" ({format})";
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            return null;
        }
    }

    private static string? FullName(ReadOnlySpan<byte> file, int offset)
    {
        var tables = BinaryPrimitives.ReadUInt16BigEndian(file[(offset + 4)..]);
        for (var i = 0; i < tables; i++)
        {
            var record = file.Slice(offset + 12 + (16 * i), 16);
            if (record[..4].SequenceEqual("name"u8))
            {
                return ReadName(file[checked((int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]))..]);
            }
        }

        return null;
    }

    private static string? ReadName(ReadOnlySpan<byte> table)
    {
        var count = BinaryPrimitives.ReadUInt16BigEndian(table[2..]);
        var storage = table[BinaryPrimitives.ReadUInt16BigEndian(table[4..])..];
        string? best = null;
        var bestScore = 0;
        for (var i = 0; i < count; i++)
        {
            var record = table.Slice(6 + (12 * i), 12);
            var platform = BinaryPrimitives.ReadUInt16BigEndian(record);
            var language = BinaryPrimitives.ReadUInt16BigEndian(record[4..]);
            if (BinaryPrimitives.ReadUInt16BigEndian(record[6..]) != 4)
            {
                continue;
            }

            // Windows en anglais des États-Unis, puis Windows dans une autre langue, Unicode, Macintosh.
            var score = platform switch { 3 when language == 0x409 => 4, 3 => 3, 0 => 2, 1 => 1, _ => 0 };
            if (score <= bestScore)
            {
                continue;
            }

            var bytes = storage.Slice(BinaryPrimitives.ReadUInt16BigEndian(record[10..]), BinaryPrimitives.ReadUInt16BigEndian(record[8..]));
            var name = (platform == 1 ? Encoding.Latin1 : Encoding.BigEndianUnicode).GetString(bytes).Trim('\0', ' ');
            if (name.Length > 0)
            {
                best = name;
                bestScore = score;
            }
        }

        return best;
    }
}
