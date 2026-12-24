using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Desktop;

/// <summary>Contenu d'une sauvegarde dconf.</summary>
/// <param name="Values">Clés, avec leur valeur au format GVariant.</param>
/// <param name="Unread">Lignes qui ne sont ni une clé, ni un dossier.</param>
public sealed record LinuxDconfDump(IReadOnlyList<LinuxDconfValue> Values, IReadOnlyList<string> Unread)
{
    /// <summary>Premiers dossiers de la base d'un compte, tels que les bureaux et leurs applications les créent.</summary>
    private static readonly HashSet<string> Roots = new(["org", "com", "net", "io", "ca", "de", "fr", "eu", "uk", "us", "me", "dev", "app", "apps", "desktop", "system", "re", "ch", "be", "it", "es", "nl", "se", "info"], StringComparer.Ordinal);

    /// <summary>La sauvegarde est celle d'un chemin (<c>dconf dump /org/gnome/</c>) : ses clés n'ont pas leur début.</summary>
    public bool IsPartial => Values.Any(v => v.Key.Split('/') is var parts && (parts.Length < 4 || !Roots.Contains(parts[1])));

    /// <summary>Chemin le plus probable d'une sauvegarde partielle, d'après les clés que l'image connaît ; null si aucune ne correspond.</summary>
    /// <param name="known">Clés complètes de l'image.</param>
    public string? FindRoot(IEnumerable<string> known)
    {
        ArgumentNullException.ThrowIfNull(known);
        var keys = Values.Select(v => v.Key).ToHashSet(StringComparer.Ordinal);
        return known
            .SelectMany(k => Enumerable.Range(1, k.Length - 1).Where(i => k[i] == '/' && keys.Contains(k[i..])).Select(i => k[..i] + "/"))
            .GroupBy(r => r, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Length).FirstOrDefault()?.Key;
    }
}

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

    /// <summary>
    /// Clés d'une sauvegarde écrite par <c>dconf dump</c>, dans l'ordre ; une clé écrite deux fois garde sa dernière valeur, comme dans dconf.
    /// </summary>
    /// <param name="text">Texte de la sauvegarde.</param>
    /// <param name="root">Chemin donné à <c>dconf dump</c> ; vide = la base entière.</param>
    public static LinuxDconfDump ReadDump(string text, string? root = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var values = new List<LinuxDconfValue>();
        var unread = new List<string>();
        string? folder = null;
        foreach (var raw in text.TrimStart('\uFEFF').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            if (line[0] == '[' && line[^1] == ']')
            {
                folder = line[1..^1].Trim('/');
                continue;
            }

            var equal = line.IndexOf('=', StringComparison.Ordinal);
            if (folder is null || equal <= 0)
            {
                unread.Add(line);
                continue;
            }

            var key = "/" + string.Join('/', new[] { (root ?? string.Empty).Trim().Trim('/'), folder, line[..equal].TrimEnd() }.Where(p => p.Length > 0));
            values.RemoveAll(v => v.Key == key);
            values.Add(new LinuxDconfValue { Key = key, Value = line[(equal + 1)..].TrimStart() });
        }

        return new LinuxDconfDump(values, unread);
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
