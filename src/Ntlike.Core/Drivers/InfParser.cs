using System.Text;

namespace Ntlike.Core.Drivers;

/// <summary>Ligne d'une section INF : clé facultative (avant <c>=</c>) et valeurs séparées par des virgules, guillemets retirés.</summary>
/// <param name="Key">Clé (sans guillemets), ou null pour une ligne sans <c>=</c>.</param>
/// <param name="Values">Valeurs, sans les guillemets ni les espaces autour (les jetons <c>%clé%</c> ne sont pas remplacés).</param>
/// <param name="LineNumber">Numéro (à partir de 1) de la première ligne physique.</param>
public sealed record InfLine(string? Key, IReadOnlyList<string> Values, int LineNumber);

/// <summary>
/// Fichier INF analysé : sections (fusionnées lorsqu'un même nom apparaît plusieurs fois, comme le fait SetupAPI) et
/// substitution des jetons <c>%clé%</c> d'après <c>[Strings]</c>, puis <c>[Strings.0409]</c>, puis les autres
/// <c>[Strings.xxxx]</c>.
/// </summary>
public sealed class InfDocument
{
    private readonly Dictionary<string, List<InfLine>> _sections;
    private readonly List<string> _sectionNames;
    private readonly Dictionary<string, string> _strings;

    internal InfDocument(Dictionary<string, List<InfLine>> sections, List<string> sectionNames)
    {
        _sections = sections;
        _sectionNames = sectionNames;
        _strings = BuildStrings(sections, sectionNames);
    }

    /// <summary>Noms des sections, dans l'ordre de première apparition (casse d'origine).</summary>
    public IReadOnlyList<string> SectionNames => _sectionNames;

    public bool HasSection(string name) => _sections.ContainsKey(name);

    /// <summary>Lignes d'une section (vide si elle est absente).</summary>
    public IReadOnlyList<InfLine> GetSection(string name) => _sections.TryGetValue(name, out var lines) ? lines : [];

    /// <summary>Première valeur de la première ligne portant la clé, jetons <c>%clé%</c> remplacés ; null si absente.</summary>
    public string? GetValue(string section, string key)
    {
        var line = GetSection(section).FirstOrDefault(l => l.Key is not null && l.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        return line is null || line.Values.Count == 0 ? null : Substitute(line.Values[0]);
    }

    /// <summary>Toutes les valeurs de la première ligne portant la clé, jetons remplacés ; vide si absente.</summary>
    public IReadOnlyList<string> GetValues(string section, string key)
    {
        var line = GetSection(section).FirstOrDefault(l => l.Key is not null && l.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        return line is null ? [] : line.Values.Select(Substitute).ToList();
    }

    /// <summary>Remplace les jetons <c>%clé%</c> par les chaînes du fichier (<c>%%</c> donne <c>%</c> ; un jeton inconnu est conservé).</summary>
    public string Substitute(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!value.Contains('%'))
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        var i = 0;
        while (i < value.Length)
        {
            var c = value[i];
            if (c != '%')
            {
                builder.Append(c);
                i++;
                continue;
            }

            var end = value.IndexOf('%', i + 1);
            if (end < 0)
            {
                builder.Append(value, i, value.Length - i);
                break;
            }

            if (end == i + 1)
            {
                builder.Append('%');
            }
            else
            {
                var key = value[(i + 1)..end];
                builder.Append(_strings.TryGetValue(key, out var replacement) ? replacement : value[i..(end + 1)]);
            }

            i = end + 1;
        }

        return builder.ToString();
    }

    private static Dictionary<string, string> BuildStrings(Dictionary<string, List<InfLine>> sections, List<string> names)
    {
        var strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();
        if (sections.ContainsKey("Strings"))
        {
            ordered.Add("Strings");
        }

        if (sections.ContainsKey("Strings.0409"))
        {
            ordered.Add("Strings.0409");
        }

        ordered.AddRange(names.Where(n => n.StartsWith("Strings.", StringComparison.OrdinalIgnoreCase)
            && !n.Equals("Strings.0409", StringComparison.OrdinalIgnoreCase)));
        foreach (var name in ordered)
        {
            foreach (var line in sections[name])
            {
                if (line.Key is not null && line.Values.Count > 0)
                {
                    strings.TryAdd(line.Key, line.Values[0]);
                }
            }
        }

        return strings;
    }
}

/// <summary>
/// Analyse tolérante de fichiers INF : sections <c>[nom]</c>, commentaires <c>;</c> hors guillemets, guillemets doublés
/// (<c>""</c>) à l'intérieur d'une chaîne, continuation par une barre oblique inverse finale. Les lignes avant la première
/// section sont ignorées.
/// </summary>
public static class InfParser
{
    public static InfDocument Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sections = new Dictionary<string, List<InfLine>>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        List<InfLine>? current = null;
        var physical = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var pending = new StringBuilder();
        var pendingLine = 0;
        for (var index = 0; index < physical.Length; index++)
        {
            var content = StripComment(physical[index].TrimStart('\uFEFF')).TrimEnd();
            if (pending.Length == 0)
            {
                pendingLine = index + 1;
            }

            if (content.EndsWith('\\'))
            {
                pending.Append(content, 0, content.Length - 1).Append(' ');
                continue;
            }

            pending.Append(content);
            var logical = pending.ToString().Trim();
            pending.Clear();
            if (logical.Length == 0)
            {
                continue;
            }

            if (logical[0] == '[')
            {
                var close = logical.IndexOf(']');
                var name = (close > 0 ? logical[1..close] : logical[1..]).Trim();
                if (!sections.TryGetValue(name, out current))
                {
                    current = new List<InfLine>();
                    sections[name] = current;
                    names.Add(name);
                }

                continue;
            }

            current?.Add(ParseLine(logical, pendingLine));
        }

        if (pending.Length > 0 && current is not null && pending.ToString().Trim() is { Length: > 0 } last)
        {
            current.Add(ParseLine(last, pendingLine));
        }

        return new InfDocument(sections, names);
    }

    /// <summary>
    /// Décode un fichier INF : BOM UTF-8, UTF-16 (LE/BE, avec ou sans BOM), UTF-32 LE, sinon UTF-8 strict, et à défaut
    /// Latin-1 (fichiers ANSI ; seuls les libellés non ASCII peuvent différer de la page de codes réelle).
    /// </summary>
    public static string Decode(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes is [0xFF, 0xFE, 0x00, 0x00, ..])
        {
            return Encoding.UTF32.GetString(bytes, 4, bytes.Length - 4);
        }

        if (bytes is [0xFF, 0xFE, ..])
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes is [0xFE, 0xFF, ..])
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 4 && bytes.Length % 2 == 0)
        {
            if (bytes[0] != 0 && bytes[1] == 0 && bytes[2] != 0 && bytes[3] == 0)
            {
                return Encoding.Unicode.GetString(bytes);
            }

            if (bytes[0] == 0 && bytes[1] != 0 && bytes[2] == 0 && bytes[3] != 0)
            {
                return Encoding.BigEndianUnicode.GetString(bytes);
            }
        }

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    /// <summary>Supprime un commentaire (<c>;</c> hors guillemets).</summary>
    private static string StripComment(string line)
    {
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (c == ';' && !inQuotes)
            {
                return line[..i];
            }
        }

        return line;
    }

    private static InfLine ParseLine(string line, int lineNumber)
    {
        var equals = IndexOutsideQuotes(line, '=');
        string? key = null;
        var rest = line;
        if (equals >= 0)
        {
            key = Unquote(line[..equals].Trim());
            rest = line[(equals + 1)..];
        }

        return new InfLine(key, SplitValues(rest), lineNumber);
    }

    private static int IndexOutsideQuotes(string line, char target)
    {
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (line[i] == target && !inQuotes)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Découpe aux virgules hors guillemets ; chaque valeur est rognée puis débarrassée de ses guillemets.</summary>
    private static List<string> SplitValues(string text)
    {
        var values = new List<string>();
        var builder = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
                builder.Append(c);
            }
            else if (c == ',' && !inQuotes)
            {
                values.Add(Unquote(builder.ToString().Trim()));
                builder.Clear();
            }
            else
            {
                builder.Append(c);
            }
        }

        var last = builder.ToString().Trim();
        if (last.Length > 0 || values.Count > 0)
        {
            values.Add(Unquote(last));
        }

        return values;
    }

    /// <summary>Retire les guillemets d'une valeur (<c>"a""b"</c> donne <c>a"b</c>) ; les segments non quotés sont conservés.</summary>
    private static string Unquote(string value)
    {
        if (!value.Contains('"'))
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        var inQuotes = false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c != '"')
            {
                builder.Append(c);
                continue;
            }

            if (inQuotes && i + 1 < value.Length && value[i + 1] == '"')
            {
                builder.Append('"');
                i++;
                continue;
            }

            inQuotes = !inQuotes;
        }

        return builder.ToString();
    }
}
