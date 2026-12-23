using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;

namespace Ntlike.Core.Deployment;

/// <summary>
/// Aides de génération de texte pour les fichiers produits par le module Déploiement : littéraux PowerShell 5.1,
/// valeurs de fichiers .cmd (ASCII, CRLF), fins de ligne et modèles intégrés (<c>Templates/Deployment</c>).
/// </summary>
internal static partial class ScriptText
{
    /// <summary>Apostrophes reconnues par PowerShell comme délimiteurs de chaîne (doublées dans un littéral).</summary>
    private static readonly char[] PowerShellQuotes = ['\'', '\u2018', '\u2019', '\u201A', '\u201B'];

    /// <summary>Littéral PowerShell entre apostrophes ; les apostrophes (y compris typographiques) sont doublées.</summary>
    public static string PsQuote(string? value)
    {
        var text = value ?? string.Empty;
        var builder = new StringBuilder(text.Length + 2).Append('\'');
        foreach (var c in text)
        {
            if (Array.IndexOf(PowerShellQuotes, c) >= 0)
            {
                builder.Append(c);
            }

            builder.Append(c);
        }

        return builder.Append('\'').ToString();
    }

    /// <summary>Booléen PowerShell (<c>$true</c> / <c>$false</c>).</summary>
    public static string PsBool(bool value) => value ? "$true" : "$false";

    /// <summary>Entier invariant.</summary>
    public static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Tableau PowerShell d'entiers (<c>@(0, 3010)</c>).</summary>
    public static string PsIntArray(IEnumerable<int> values) => "@(" + string.Join(", ", values.Select(Int)) + ")";

    /// <summary>Fins de ligne CRLF (scripts Windows).</summary>
    public static string Crlf(string text) => text.ReplaceLineEndings("\r\n");

    /// <summary>Fins de ligne LF (scripts iPXE).</summary>
    public static string Lf(string text) => text.ReplaceLineEndings("\n");

    /// <summary>Indique si le texte ne contient que des caractères ASCII.</summary>
    public static bool IsAscii(string text) => text.All(c => c <= 0x7F);

    /// <summary>
    /// Indique si une valeur peut être écrite dans un fichier .cmd ASCII, entre guillemets : caractères imprimables ASCII,
    /// sans guillemet double.
    /// </summary>
    public static bool IsBatchSafe(string? value) => value is not null && value.All(c => c is >= ' ' and <= '~' && c != '"');

    /// <summary>Valeur pour <c>set "VARIABLE=valeur"</c> dans un fichier .cmd : les <c>%</c> sont doublés.</summary>
    public static string BatchSetValue(string value) => value.Replace("%", "%%", StringComparison.Ordinal);

    /// <summary>
    /// Argument entre guillemets d'un programme Windows : ses guillemets, et les barres obliques inverses qui précèdent un guillemet
    /// ou la fin, sont protégés selon les règles du C (sinon <c>\"</c> ne ferme pas l'argument).
    /// </summary>
    public static string QuotedArgument(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        var backslashes = 0;
        foreach (var c in value)
        {
            if (c == '"')
            {
                builder.Append('\\', backslashes + 1);
            }

            backslashes = c == '\\' ? backslashes + 1 : 0;
            builder.Append(c);
        }

        return builder.Append('\\', backslashes).ToString();
    }

    /// <summary>Valeur pour <c>set VARIABLE=valeur</c>, sans guillemets autour : elle peut en contenir.</summary>
    public static string BatchUnquotedValue(string value)
    {
        var builder = new StringBuilder(value.Length * 2);
        foreach (var c in value)
        {
            if (c is '"' or '^' or '&' or '<' or '>' or '|' or '(' or ')')
            {
                builder.Append('^');
            }

            builder.Append(c);
        }

        return BatchSetValue(builder.ToString());
    }

    /// <summary>
    /// Translittération ASCII (accents retirés, autres caractères remplacés par <c>?</c>) pour les messages des fichiers
    /// .cmd et des scripts iPXE.
    /// </summary>
    public static string ToAscii(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            builder.Append(c switch
            {
                '\u2019' or '\u2018' => '\'',
                '\u00AB' or '\u00BB' or '\u201C' or '\u201D' => '"',
                '\u2013' or '\u2014' => '-',
                '\u00A0' or '\u202F' => ' ',
                '\u0153' => 'o',
                '\u0152' => 'O',
                _ when c <= 0x7F => c,
                _ => '?',
            });
        }

        return builder.ToString();
    }

    /// <summary>Nom de fichier ou de dossier sûr (lettres et chiffres ASCII, <c>-</c>, <c>_</c>, <c>.</c>), non vide.</summary>
    public static string SafeFileName(string? name, string fallback = "ntlike")
    {
        var ascii = ToAscii(name ?? string.Empty).Trim();
        var builder = new StringBuilder(ascii.Length);
        foreach (var c in ascii)
        {
            builder.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-');
        }

        var result = CollapseDashes().Replace(builder.ToString(), "-").Trim('-', '.');
        return result.Length == 0 ? fallback : result;
    }

    /// <summary>En-tête commun des fichiers générés (<c>Templates/Common/GeneratedHeader.txt</c>).</summary>
    public static string GeneratedHeader() => EmbeddedTemplates.ReadText("Common/GeneratedHeader.txt").Trim();

    /// <summary>
    /// Lit le modèle <c>Templates/Deployment/<paramref name="name"/></c> et remplace les jetons <c>@@NOM@@</c> (une seule
    /// passe : les valeurs insérées ne sont pas réinterprétées). Fins de ligne LF.
    /// </summary>
    /// <exception cref="InvalidOperationException">Un jeton du modèle n'a pas de valeur.</exception>
    public static string Render(string name, IReadOnlyDictionary<string, string> values)
    {
        var template = EmbeddedTemplates.ReadText("Deployment/" + name).ReplaceLineEndings("\n");
        return TemplateToken().Replace(template, match =>
        {
            var key = match.Value[2..^2];
            return values.TryGetValue(key, out var value)
                ? value.ReplaceLineEndings("\n")
                : throw new InvalidOperationException($"Jeton de modèle sans valeur : {match.Value} ({name}).");
        });
    }

    [GeneratedRegex("@@[A-Z0-9_]+@@", RegexOptions.CultureInvariant)]
    private static partial Regex TemplateToken();

    [GeneratedRegex("-{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex CollapseDashes();
}
