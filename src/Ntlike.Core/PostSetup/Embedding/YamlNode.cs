using System.Globalization;
using System.Text;

namespace Ntlike.Core.PostSetup.Embedding;

/// <summary>
/// Lecture du sous-ensemble de YAML employé par les manifestes winget : tables et listes en retrait, textes simples, entre guillemets
/// ou en bloc. Une ligne qui n'est pas comprise est ignorée : seules quelques clés sont utilisées.
/// </summary>
internal sealed class YamlNode
{
    private static readonly YamlNode Empty = new();

    public string? Text { get; private init; }

    public Dictionary<string, YamlNode> Map { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<YamlNode> Items { get; } = [];

    /// <summary>Valeur d'une clé ; nœud vide si elle est absente.</summary>
    public YamlNode this[string key] => Map.GetValueOrDefault(key, Empty);

    public static YamlNode Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = new List<Line>();
        foreach (var raw in text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n'))
        {
            var content = raw.TrimStart(' ');
            lines.Add(new Line(raw.Length - content.Length, content.TrimEnd()));
        }

        var position = 0;
        return ReadBlock(lines, ref position, 0);
    }

    private static YamlNode ReadBlock(List<Line> lines, ref int position, int indent)
    {
        var node = new YamlNode();
        while (Next(lines, ref position) is { } line && line.Indent >= indent)
        {
            if (line.Text == "-" || line.Text.StartsWith("- ", StringComparison.Ordinal))
            {
                if (line.Indent > indent && node.Map.Count > 0)
                {
                    position++;
                    continue;
                }

                // « - Clé: valeur » ouvre une table dont les autres clés sont alignées après le tiret.
                var rest = line.Text[1..].TrimStart();
                var inner = line.Indent + line.Text.Length - rest.Length;
                if (rest.Length == 0)
                {
                    position++;
                    node.Items.Add(ReadBlock(lines, ref position, line.Indent + 1));
                }
                else if (SplitKey(rest) is null)
                {
                    position++;
                    node.Items.Add(new YamlNode { Text = Scalar(rest) });
                }
                else
                {
                    lines[position] = new Line(inner, rest);
                    node.Items.Add(ReadBlock(lines, ref position, inner));
                }

                continue;
            }

            position++;
            if (SplitKey(line.Text) is not { } pair)
            {
                continue;
            }

            if (pair.Value.Length > 0 && pair.Value[0] is '|' or '>')
            {
                node.Map[pair.Key] = new YamlNode { Text = ReadText(lines, ref position, line.Indent, pair.Value[0] == '|') };
            }
            else if (pair.Value.Length > 0)
            {
                // Un texte se poursuit sur les lignes plus en retrait que sa clé.
                var value = pair.Value;
                while (Next(lines, ref position) is { } more && more.Indent > line.Indent)
                {
                    value += " " + more.Text;
                    position++;
                }

                node.Map[pair.Key] = Value(value);
            }
            else if (Next(lines, ref position) is { } next
                && (next.Indent > line.Indent || (next.Indent == line.Indent && next.Text.StartsWith('-'))))
            {
                node.Map[pair.Key] = ReadBlock(lines, ref position, next.Indent, stopAtKeys: next.Indent == line.Indent);
            }
            else
            {
                node.Map[pair.Key] = new YamlNode();
            }
        }

        return node;
    }

    /// <summary>Liste au même retrait que sa clé : elle s'arrête à la clé suivante.</summary>
    private static YamlNode ReadBlock(List<Line> lines, ref int position, int indent, bool stopAtKeys)
    {
        if (!stopAtKeys)
        {
            return ReadBlock(lines, ref position, indent);
        }

        var node = new YamlNode();
        while (Next(lines, ref position) is { } line && line.Indent == indent && line.Text.StartsWith('-'))
        {
            var rest = line.Text[1..].TrimStart();
            var inner = line.Indent + line.Text.Length - rest.Length;
            if (rest.Length == 0 || SplitKey(rest) is null)
            {
                position++;
                node.Items.Add(new YamlNode { Text = Scalar(rest) });
                continue;
            }

            lines[position] = new Line(inner, rest);
            node.Items.Add(ReadBlock(lines, ref position, inner));
        }

        return node;
    }

    private static Line? Next(List<Line> lines, ref int position)
    {
        while (position < lines.Count && (lines[position].Text.Length == 0 || lines[position].Text[0] == '#' || lines[position].Text is "---" or "..."))
        {
            position++;
        }

        return position < lines.Count ? lines[position] : null;
    }

    private static string ReadText(List<Line> lines, ref int position, int indent, bool keepLines)
    {
        var parts = new List<string>();
        while (position < lines.Count && (lines[position].Text.Length == 0 || lines[position].Indent > indent))
        {
            parts.Add(lines[position++].Text);
        }

        return string.Join(keepLines ? "\n" : " ", parts).Trim();
    }

    private static YamlNode Value(string text)
    {
        if (text.StartsWith('[') && text.EndsWith(']'))
        {
            var list = new YamlNode();
            list.Items.AddRange(text[1..^1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(t => new YamlNode { Text = Scalar(t) }));
            return list;
        }

        return new YamlNode { Text = Scalar(text) };
    }

    private static (string Key, string Value)? SplitKey(string text)
    {
        if (text.Length == 0 || text[0] is '"' or '\'')
        {
            return null;
        }

        var colon = text.IndexOf(": ", StringComparison.Ordinal);
        if (colon < 0 && text.EndsWith(':'))
        {
            colon = text.Length - 1;
        }

        return colon > 0 && text[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
            ? (text[..colon], text[(colon + 1)..].Trim())
            : null;
    }

    private static string Scalar(string text)
    {
        if (text.Length >= 2 && text[0] == '\'' && text.LastIndexOf('\'') is > 0 and var end)
        {
            return text[1..end].Replace("''", "'", StringComparison.Ordinal);
        }

        if (text.Length >= 2 && text[0] == '"' && text.LastIndexOf('"') is > 0 and var last)
        {
            return Unescape(text[1..last]);
        }

        var comment = text.IndexOf(" #", StringComparison.Ordinal);
        return (comment >= 0 ? text[..comment] : text).Trim();
    }

    private static string Unescape(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\' || i + 1 >= text.Length)
            {
                sb.Append(text[i]);
                continue;
            }

            var c = text[++i];
            var digits = c switch { 'x' => 2, 'u' => 4, _ => 0 };
            if (digits > 0
                && int.TryParse(text.AsSpan(i + 1, Math.Min(digits, text.Length - i - 1)), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
            {
                sb.Append((char)code);
                i += digits;
                continue;
            }

            sb.Append(c switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '0' => '\0', _ => c });
        }

        return sb.ToString();
    }

    private sealed record Line(int Indent, string Text);
}
