using System.Text;

namespace Ntlike.Core.Linux.Files;

/// <summary>Remplacement de <c>linux.files.edit</c> dans la syntaxe de « sed -E », celle qu'emploie <c>ntl_file_edit</c>.</summary>
public static class LinuxTextPattern
{
    /// <summary>Défaut d'une expression régulière étendue, ou null.</summary>
    public static string? Problem(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var depth = 0;
        for (var i = 0; i < expression.Length; i++)
        {
            switch (expression[i])
            {
                case '\\' when i == expression.Length - 1:
                    return "« \\ » final";
                case '\\':
                    i++;
                    break;
                case '[' when BracketEnd(expression, i) is var end:
                    if (end < 0)
                    {
                        return "« [ » sans « ] »";
                    }

                    i = end;
                    break;
                case '(':
                    depth++;
                    break;
                case ')' when --depth < 0:
                    return "« ) » sans « ( »";
                case '*' or '+' or '?' when i == 0 || expression[i - 1] is '(' or '|':
                    return $"« {expression[i]} » ne répète rien";
            }
        }

        return depth > 0 ? "« ( » sans « ) »" : null;
    }

    /// <summary>Vrai si l'expression s'étend sur plusieurs lignes : elle s'applique alors au fichier entier.</summary>
    internal static bool IsMultiline(LinuxFileEdit edit) => 
        edit.Find.Contains('\n', StringComparison.Ordinal) || (edit.Regex && edit.Find.Contains(@"\n", StringComparison.Ordinal));

    /// <summary>Expression recherchée, sans délimiteur « / » libre ; dans un fichier entier, « . » et « [^…] » ne passent pas à la ligne suivante.</summary>
    internal static string Find(LinuxFileEdit edit)
    {
        var find = Lines(edit.Find);
        var text = new StringBuilder();
        if (!edit.Regex)
        {
            foreach (var c in find)
            {
                _ = c switch
                {
                    '\n' => text.Append(@"\n"),
                    '[' or ']' or '\\' or '/' or '.' or '*' or '^' or '$' or '+' or '?' or '(' or ')' or '{' or '}' or '|' => text.Append('\\').Append(c),
                    _ => text.Append(c),
                };
            }

            return text.ToString();
        }

        var whole = IsMultiline(edit);
        for (var i = 0; i < find.Length; i++)
        {
            switch (find[i])
            {
                case '\\' when i < find.Length - 1:
                    text.Append('\\').Append(find[++i]);
                    break;
                case '[' when BracketEnd(find, i) is > 0 and var end:
                    var bracket = find[i..end];
                    text.Append(bracket).Append(whole && bracket.StartsWith("[^", StringComparison.Ordinal) ? @"\n]" : "]");
                    i = end;
                    break;
                case '/':
                    text.Append(@"\/");
                    break;
                case '\n':
                    text.Append(@"\n");
                    break;
                case '.' when whole:
                    text.Append(@"[^\n]");
                    break;
                default:
                    text.Append(find[i]);
                    break;
            }
        }

        return text.ToString();
    }

    /// <summary>Remplacement : littéral, ou avec <c>\1</c> à <c>\9</c> et <c>&amp;</c> pour une expression régulière.</summary>
    internal static string Replace(LinuxFileEdit edit)
    {
        var text = new StringBuilder();
        var replace = Lines(edit.Replace);
        for (var i = 0; i < replace.Length; i++)
        {
            switch (replace[i])
            {
                case '\n':
                    text.Append(@"\n");
                    break;
                case '/':
                    text.Append(@"\/");
                    break;
                case '\\' when edit.Regex && i < replace.Length - 1:
                    text.Append('\\').Append(replace[++i] == '\n' ? 'n' : replace[i]);
                    break;
                case '\\':
                    text.Append(@"\\");
                    break;
                case '&' when !edit.Regex:
                    text.Append(@"\&");
                    break;
                default:
                    text.Append(replace[i]);
                    break;
            }
        }

        return text.ToString();
    }

    private static string Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>Position du « ] » qui ferme l'ensemble ouvert à <paramref name="start"/>, ou -1.</summary>
    private static int BracketEnd(string text, int start)
    {
        var i = start + 1;
        if (i < text.Length && text[i] == '^')
        {
            i++;
        }

        if (i < text.Length && text[i] == ']')
        {
            i++;
        }

        for (; i < text.Length; i++)
        {
            if (text[i] == ']')
            {
                return i;
            }

            // « [:space:] », « [.x.] », « [=e=] » : leur « ] » ne ferme pas l'ensemble.
            if (text[i] == '[' && i + 1 < text.Length && text[i + 1] is (':' or '.' or '='))
            {
                var end = text.IndexOf(text[i + 1] + "]", i + 2, StringComparison.Ordinal);
                if (end > 0)
                {
                    i = end + 1;
                }
            }
        }

        return -1;
    }
}
