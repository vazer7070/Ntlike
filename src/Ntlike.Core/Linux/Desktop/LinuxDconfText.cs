using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Desktop;

/// <summary>Valeurs GVariant : une seule incorrecte empêche dconf de compiler toute la base.</summary>
public static partial class LinuxDconfText
{
    [GeneratedRegex(@"^(true|false|nothing|[+-]?(0[xX][0-9a-fA-F]+|[0-9]+(\.[0-9]*)?([eE][+-]?[0-9]+)?|\.[0-9]+|inf|infinity|nan))$", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    [GeneratedRegex("^(boolean|byte|int16|uint16|int32|uint32|int64|uint64|handle|double|string|objectpath|signature|just)$", RegexOptions.CultureInvariant)]
    private static partial Regex Keyword();

    /// <summary>Texte entre apostrophes, prêt à servir de valeur.</summary>
    public static string Quote(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return "'" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + "'";
    }

    /// <summary>Ce qui empêche une valeur d'être lue, ou null.</summary>
    public static string? Problem(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "vide";
        }

        var text = value.Trim();
        if (text.AsSpan().ContainsAny('\n', '\r'))
        {
            return "sur plusieurs lignes";
        }

        var open = new Stack<char>();
        var hasValue = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '\'' or '"' or 'b' when c != 'b' || (i + 1 < text.Length && text[i + 1] is '\'' or '"'):
                    var quote = c == 'b' ? text[++i] : c;
                    for (i++; i < text.Length && text[i] != quote; i++)
                    {
                        if (text[i] == '\\')
                        {
                            i++;
                        }
                    }

                    if (i >= text.Length)
                    {
                        return "guillemet non fermé";
                    }

                    if (hasValue && open.Count == 0)
                    {
                        return "plusieurs valeurs";
                    }

                    hasValue = true;
                    break;
                case '[' or '(' or '{' or '<':
                    open.Push(c switch { '[' => ']', '(' => ')', '{' => '}', _ => '>' });
                    break;
                case ']' or ')' or '}' or '>':
                    if (open.Count == 0 || open.Pop() != c)
                    {
                        return $"« {c} » sans ouverture";
                    }

                    hasValue = true;
                    break;
                case ',' or ':':
                    if (open.Count == 0)
                    {
                        return "texte sans apostrophes";
                    }

                    break;
                case '@':
                    while (i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]))
                    {
                        i++;
                    }

                    break;
                default:
                    if (char.IsWhiteSpace(c))
                    {
                        break;
                    }

                    var start = i;
                    while (i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && !",:[](){}<>'\"".Contains(text[i + 1], StringComparison.Ordinal))
                    {
                        i++;
                    }

                    var word = text[start..(i + 1)];
                    if (Keyword().IsMatch(word))
                    {
                        break;
                    }

                    if (!Word().IsMatch(word) || (hasValue && open.Count == 0))
                    {
                        return "texte sans apostrophes";
                    }

                    hasValue = true;
                    break;
            }
        }

        return open.Count > 0 ? $"« {open.Peek()} » manque" : hasValue ? null : "valeur absente";
    }
}
