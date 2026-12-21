using System.Text;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Execution;

/// <summary>Correspondance entre <see cref="TextFileEncoding"/> et les octets écrits (préambule compris).</summary>
public static class TextFileEncodings
{
    /// <summary>Encodage .NET strict (lève une exception sur un caractère non représentable).</summary>
    public static Encoding Get(TextFileEncoding encoding) => encoding switch
    {
        TextFileEncoding.Utf8 => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
        TextFileEncoding.Utf8Bom => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true),
        TextFileEncoding.Utf16LeBom => new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
        TextFileEncoding.Ascii => Encoding.GetEncoding("us-ascii", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
        _ => throw new ArgumentOutOfRangeException(nameof(encoding), encoding, "Encodage inconnu."),
    };

    /// <summary>Libellé français (aperçu, journal).</summary>
    public static string DisplayName(TextFileEncoding encoding) => encoding switch
    {
        TextFileEncoding.Utf8 => "UTF-8",
        TextFileEncoding.Utf8Bom => "UTF-8 avec BOM",
        TextFileEncoding.Utf16LeBom => "UTF-16 LE avec BOM",
        TextFileEncoding.Ascii => "ASCII",
        _ => encoding.ToString(),
    };

    /// <summary>
    /// Octets exacts du fichier : préambule (BOM) éventuel puis contenu encodé, fins de ligne inchangées.
    /// </summary>
    /// <exception cref="InvalidDataException">Le contenu n'est pas représentable dans l'encodage (ex. caractère non ASCII).</exception>
    public static byte[] GetBytes(string content, TextFileEncoding encoding, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        EnsureEncodable(content, encoding, path);
        var target = Get(encoding);
        try
        {
            var preamble = target.GetPreamble();
            var body = target.GetBytes(content);
            if (preamble.Length == 0)
            {
                return body;
            }

            var bytes = new byte[preamble.Length + body.Length];
            preamble.CopyTo(bytes, 0);
            body.CopyTo(bytes, preamble.Length);
            return bytes;
        }
        catch (EncoderFallbackException ex)
        {
            throw new InvalidDataException(
                $"Le contenu{Target(path)} contient un caractère non représentable en {DisplayName(encoding)} (index {ex.Index}).",
                ex);
        }
    }

    /// <summary>Vérifie que le contenu est représentable (ASCII : aucun caractère au-delà de U+007F).</summary>
    /// <exception cref="InvalidDataException">Contenu non représentable.</exception>
    public static void EnsureEncodable(string content, TextFileEncoding encoding, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (encoding != TextFileEncoding.Ascii)
        {
            return;
        }

        for (var i = 0; i < content.Length; i++)
        {
            if (content[i] > '\u007F')
            {
                throw new InvalidDataException(
                    $"Le contenu{Target(path)} contient le caractère non ASCII « {content[i]} » (index {i}) : l'encodage ASCII est impossible.");
            }
        }
    }

    private static string Target(string? path) => string.IsNullOrEmpty(path) ? string.Empty : $" destiné à « {path} »";
}
