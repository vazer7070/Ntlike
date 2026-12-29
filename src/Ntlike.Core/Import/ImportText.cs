using System.Text;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Import;

/// <summary>Texte d'un fichier importé, quel que soit son encodage.</summary>
internal static partial class ImportText
{
    /// <summary>
    /// Décode d'après la marque d'ordre des octets, la déclaration XML, puis la forme des octets : UTF-8 s'ils en sont, sinon
    /// Windows-1252, l'encodage des anciens fichiers <c>.ini</c> et <c>.reg</c>.
    /// </summary>
    public static string Decode(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return Encoding.UTF8.GetString(content, 3, content.Length - 3);
        }

        if (content.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return Encoding.Unicode.GetString(content, 2, content.Length - 2);
        }

        if (content.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return Encoding.BigEndianUnicode.GetString(content, 2, content.Length - 2);
        }

        if (content.Length >= 4 && content[1] == 0 && content[3] == 0 && content[0] != 0)
        {
            return Encoding.Unicode.GetString(content);
        }

        var head = Encoding.ASCII.GetString(content, 0, Math.Min(content.Length, 200));
        if (XmlEncoding().Match(head) is { Success: true } match && !match.Groups[1].Value.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return Encoding.GetEncoding(match.Groups[1].Value).GetString(content);
            }
            catch (ArgumentException)
            {
                // Encodage inconnu de ce poste : la suite le devine.
            }
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            return Windows1252(content);
        }
    }

    /// <summary>Caractères de Windows-1252 entre 0x80 et 0x9F ; les autres octets sont ceux de Latin-1.</summary>
    private const string High = "\u20AC\u0081\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\u008D\u017D\u008F\u0090\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\u009D\u017E\u0178";

    private static string Windows1252(byte[] content) =>
        string.Create(content.Length, content, static (target, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                target[i] = source[i] is >= 0x80 and <= 0x9F ? High[source[i] - 0x80] : (char)source[i];
            }
        });

    [GeneratedRegex("^\\s*<\\?xml[^>]*encoding\\s*=\\s*[\"']([A-Za-z0-9._-]+)[\"']", RegexOptions.CultureInvariant)]
    private static partial Regex XmlEncoding();
}
