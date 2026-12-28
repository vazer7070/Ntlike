using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Install;

/// <summary>Écrit un arbre JSON en YAML lisible : c'est la forme qu'attendent les réponses d'Ubuntu.</summary>
internal static partial class YamlText
{
    /// <summary>Texte qui se lit comme un texte sans guillemets : ni nombre, ni booléen, ni signe de YAML.</summary>
    [GeneratedRegex(@"^[A-Za-z/_][A-Za-z0-9/_.,+=@-]*( [A-Za-z0-9/_.,+=@(-][A-Za-z0-9/_.,+=@()-]*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex Plain();

    [GeneratedRegex("^(true|false|yes|no|on|off|y|n|null|none|~|\\.nan|\\.inf)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Reserved();

    public static string Write(JsonObject root)
    {
        var text = new StringBuilder();
        Write(text, root, 0);
        return text.ToString();
    }

    private static void Write(StringBuilder text, JsonNode node, int indent)
    {
        if (node is JsonObject map)
        {
            foreach (var (key, value) in map)
            {
                text.Append(' ', indent).Append(Scalar(key)).Append(':');
                Value(text, value, indent + 2);
            }
        }
        else if (node is JsonArray items)
        {
            foreach (var item in items)
            {
                text.Append(' ', indent).Append('-');
                if (item is JsonObject { Count: > 0 } entry)
                {
                    // Première clé sur la ligne du tiret, les autres alignées avec elle.
                    var block = new StringBuilder();
                    Write(block, entry, indent + 2);
                    text.Append(' ').Append(block, indent + 2, block.Length - indent - 2);
                }
                else
                {
                    Value(text, item, indent + 2);
                }
            }
        }
    }

    private static void Value(StringBuilder text, JsonNode? value, int indent)
    {
        switch (value)
        {
            case JsonObject { Count: > 0 } or JsonArray { Count: > 0 }:
                text.Append('\n');
                Write(text, value, indent);
                break;
            case JsonObject:
                text.Append(" {}\n");
                break;
            case JsonArray:
                text.Append(" []\n");
                break;
            case JsonValue scalar when scalar.TryGetValue(out string? line):
                if (line.Contains('\n', StringComparison.Ordinal) && !line.Contains('\r', StringComparison.Ordinal) && !line.Split('\n').Any(l => l.StartsWith(' ') || l.EndsWith(' ') || l.Any(char.IsControl)))
                {
                    text.Append(line.EndsWith('\n') ? " |\n" : " |-\n");
                    foreach (var part in line.TrimEnd('\n').Split('\n'))
                    {
                        text.Append(' ', part.Length == 0 ? 0 : indent).Append(part).Append('\n');
                    }
                }
                else
                {
                    text.Append(' ').Append(Scalar(line)).Append('\n');
                }

                break;
            default:
                text.Append(' ').Append(value?.ToJsonString() ?? "null").Append('\n');
                break;
        }
    }

    /// <summary>
    /// Un texte JSON est aussi un texte YAML entre guillemets, sauf un caractère écrit en deux moitiés (« \uD83D\uDE00 ») : YAML en ferait deux,
    /// que PyYAML ne sait pas réécrire.
    /// </summary>
    private static string Scalar(string value) => Plain().IsMatch(value) && !Reserved().IsMatch(value) ? value : Escape().Replace(
        JsonSerializer.Serialize(value, Options),
        m => m.Groups["high"].Success ? $"\\U{char.ConvertToUtf32(Half(m.Groups["high"]), Half(m.Groups["low"])):X8}" : m.Value);

    private static char Half(Group digits) => (char)int.Parse(digits.ValueSpan, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

    /// <summary>Échappement de JSON ; « high » et « low » : les deux moitiés d'un même caractère.</summary>
    [GeneratedRegex(@"\\(u(?<high>D[89AB]..)\\u(?<low>D[C-F]..)|.)", RegexOptions.CultureInvariant)]
    private static partial Regex Escape();

    private static readonly JsonSerializerOptions Options = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
