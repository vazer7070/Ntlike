using System.Globalization;
using System.Text;

namespace Ntlike.Core.Execution;

/// <summary>Fins de ligne d'un texte.</summary>
internal enum NewLineStyle
{
    /// <summary>Aucune fin de ligne.</summary>
    None,

    /// <summary>Uniquement CRLF.</summary>
    CrLf,

    /// <summary>Uniquement LF.</summary>
    Lf,

    /// <summary>Mélange, ou CR isolé : seul un encodage Base64 restitue le contenu exact.</summary>
    Mixed,
}

/// <summary>Écriture de code Windows PowerShell 5.1 : chaînes littérales, tableaux, commentaires, ici-chaînes.</summary>
internal static class PowerShellCode
{
    /// <summary>Caractères que PowerShell traite comme une apostrophe (délimiteur de chaîne entre apostrophes).</summary>
    private const string SingleQuotes = "'\u2018\u2019\u201A\u201B";

    /// <summary>Caractères que PowerShell traite comme un guillemet (délimiteur de chaîne entre guillemets).</summary>
    private const string DoubleQuotes = "\"\u201C\u201D\u201E";

    /// <summary>Longueur des lignes Base64 dans le script.</summary>
    private const int Base64LineLength = 76;

    /// <summary>
    /// Chaîne littérale : entre apostrophes (apostrophes, y compris typographiques, doublées) ; entre guillemets avec
    /// séquences d'échappement si le texte contient des caractères de contrôle (fins de ligne, tabulations…).
    /// </summary>
    public static string Literal(string? value)
    {
        value ??= string.Empty;
        if (!value.Any(NeedsEscape))
        {
            var sb = new StringBuilder(value.Length + 2).Append('\'');
            foreach (var c in value)
            {
                sb.Append(c);
                if (SingleQuotes.Contains(c, StringComparison.Ordinal))
                {
                    sb.Append(c);
                }
            }

            return sb.Append('\'').ToString();
        }

        var escaped = new StringBuilder(value.Length + 8).Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '`':
                    escaped.Append("``");
                    break;
                case '$':
                    escaped.Append("`$");
                    break;
                case '\r':
                    escaped.Append("`r");
                    break;
                case '\n':
                    escaped.Append("`n");
                    break;
                case '\t':
                    escaped.Append("`t");
                    break;
                case '\0':
                    escaped.Append("`0");
                    break;
                default:
                    if (DoubleQuotes.Contains(c, StringComparison.Ordinal))
                    {
                        escaped.Append('`').Append(c);
                    }
                    else if (NeedsEscape(c))
                    {
                        // `u{…} n'existe pas en Windows PowerShell 5.1.
                        escaped.Append("$([char]0x").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)).Append(')');
                    }
                    else
                    {
                        escaped.Append(c);
                    }

                    break;
            }
        }

        return escaped.Append('"').ToString();
    }

    /// <summary>Tableau de chaînes : <c>@('a', 'b')</c>.</summary>
    public static string StringArray(IEnumerable<string> values) => "@(" + string.Join(", ", values.Select(Literal)) + ")";

    /// <summary>Tableau d'entiers : <c>@(0, 3010)</c>.</summary>
    public static string IntArray(IEnumerable<int> values) =>
        "@(" + string.Join(", ", values.Select(v => v.ToString(CultureInfo.InvariantCulture))) + ")";

    /// <summary>Booléen : <c>$true</c> ou <c>$false</c>.</summary>
    public static string Bool(bool value) => value ? "$true" : "$false";

    /// <summary>Texte de commentaire sur une ligne (caractères de contrôle remplacés par des espaces).</summary>
    public static string CommentText(string text)
    {
        var oneLine = ActionText.OneLine(text);
        var sb = new StringBuilder(oneLine.Length);
        foreach (var c in oneLine)
        {
            sb.Append(NeedsEscape(c) ? ' ' : c);
        }

        return sb.ToString();
    }

    /// <summary>Texte d'aide (bloc <c>&lt;# … #&gt;</c>) : une ligne, sans fin de bloc <c>#&gt;</c>.</summary>
    public static string HelpText(string text) => CommentText(text).Replace("#>", "# >", StringComparison.Ordinal);

    /// <summary>Fins de ligne utilisées par un texte.</summary>
    public static NewLineStyle DetectNewLines(string text)
    {
        var crlf = false;
        var lf = false;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    crlf = true;
                    i++;
                    continue;
                }

                return NewLineStyle.Mixed;
            }

            if (text[i] == '\n')
            {
                lf = true;
            }
        }

        return (crlf, lf) switch
        {
            (true, true) => NewLineStyle.Mixed,
            (true, false) => NewLineStyle.CrLf,
            (false, true) => NewLineStyle.Lf,
            _ => NewLineStyle.None,
        };
    }

    /// <summary>
    /// Lignes d'une ici-chaîne entre apostrophes (<c>@'</c> … <c>'@</c>) restituant <paramref name="text"/> (fins de ligne
    /// <paramref name="style"/>), ou null si le texte ne peut pas y figurer tel quel : ligne commençant par un terminateur
    /// <c>'@</c>, caractère de contrôle, séparateur de ligne Unicode, indicateur d'ordre des octets.
    /// </summary>
    public static IReadOnlyList<string>? HereStringLines(string text, NewLineStyle style)
    {
        if (style == NewLineStyle.Mixed)
        {
            return null;
        }

        var lines = style switch
        {
            NewLineStyle.CrLf => text.Split("\r\n"),
            NewLineStyle.Lf => text.Split('\n'),
            _ => [text],
        };
        foreach (var line in lines)
        {
            if (line.Any(c => c != '\t' && (NeedsEscape(c) || c == '\uFEFF')))
            {
                return null;
            }

            var trimmed = line.TrimStart();
            if (trimmed.Length >= 2 && SingleQuotes.Contains(trimmed[0], StringComparison.Ordinal) && trimmed[1] == '@')
            {
                return null;
            }
        }

        return lines;
    }

    /// <summary>Lignes d'un texte quelconque (script) pour une ici-chaîne : toutes fins de ligne acceptées, ou null.</summary>
    public static IReadOnlyList<string>? HereStringLinesAnyNewLine(string text)
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return HereStringLines(normalized, normalized.Contains('\n', StringComparison.Ordinal) ? NewLineStyle.Lf : NewLineStyle.None);
    }

    /// <summary>Octets en Base64, en lignes de 76 caractères (au moins une ligne, éventuellement vide).</summary>
    public static IReadOnlyList<string> Base64Lines(byte[] bytes)
    {
        var text = Convert.ToBase64String(bytes);
        var lines = new List<string>();
        for (var i = 0; i < text.Length; i += Base64LineLength)
        {
            lines.Add(text.Substring(i, Math.Min(Base64LineLength, text.Length - i)));
        }

        if (lines.Count == 0)
        {
            lines.Add(string.Empty);
        }

        return lines;
    }

    /// <summary>Caractère de contrôle ou séparateur de ligne/paragraphe Unicode (à échapper hors ici-chaîne).</summary>
    private static bool NeedsEscape(char c) => char.IsControl(c) || c is '\u2028' or '\u2029';
}
