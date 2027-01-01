using System.Text;
using System.Text.Json;

namespace Ntlike.Core.Presets;

/// <summary>Positions (ligne, colonne) des propriétés et éléments du texte source, indexées par chemin pointé (casse ignorée).</summary>
internal sealed class PresetSourceMap
{
    private readonly Dictionary<string, PresetTextLocation> _locations = new(StringComparer.OrdinalIgnoreCase);

    public static PresetSourceMap Empty { get; } = new();

    public void Add(string path, PresetTextLocation location) => _locations.TryAdd(path, location);

    /// <summary>Position du chemin ou, à défaut, de son plus proche parent connu.</summary>
    public PresetTextLocation? Find(string? path)
    {
        for (var p = path; p is not null; p = PresetPath.Parent(p))
        {
            if (_locations.TryGetValue(p, out var location))
            {
                return location;
            }
        }

        return null;
    }
}

/// <summary>
/// Première passe de lecture : vérifie la syntaxe (message français et indice de correction), refuse les propriétés en
/// double et relève la position de chaque propriété pour les messages des passes suivantes.
/// </summary>
internal static class PresetJsonScanner
{
    public const int MaxDepth = 64;

    public static JsonReaderOptions ReaderOptions { get; } = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        MaxDepth = MaxDepth,
    };

    public static PresetSourceMap Scan(byte[] utf8, string? sourceName)
    {
        var lines = new LineIndex(utf8);
        var map = new PresetSourceMap();
        var stack = new Stack<Frame>();
        var reader = new Utf8JsonReader(utf8, ReaderOptions);
        try
        {
            while (reader.Read())
            {
                var location = lines.Locate(checked((int)reader.TokenStartIndex));
                switch (reader.TokenType)
                {
                    case JsonTokenType.PropertyName:
                    {
                        var frame = stack.Peek();
                        var name = reader.GetString() ?? string.Empty;
                        var path = PresetPath.Property(frame.Path, name);
                        if (frame.Names.TryGetValue(name, out var first))
                        {
                            var where = frame.Path.Length == 0 ? "à la racine du preset" : $"dans « {frame.Path} »";
                            throw PresetSerializer.Fail(
                                PresetIssueCodes.DuplicateProperty,
                                $"La propriété « {name} » est définie plusieurs fois {where} (lignes {first.Line} et {location.Line}). "
                                + "Les noms de propriétés ne tiennent pas compte de la casse : supprimez l'une des deux définitions.",
                                path,
                                location,
                                sourceName);
                        }

                        frame.Names[name] = location;
                        frame.PendingName = name;
                        map.Add(path, location);
                        break;
                    }

                    case JsonTokenType.StartObject:
                    case JsonTokenType.StartArray:
                        stack.Push(new Frame(ValuePath(stack, map, location, reader.TokenType, sourceName), reader.TokenType == JsonTokenType.StartObject));
                        break;

                    case JsonTokenType.EndObject:
                    case JsonTokenType.EndArray:
                        stack.Pop();
                        break;

                    default:
                        ValuePath(stack, map, location, reader.TokenType, sourceName);
                        break;
                }
            }
        }
        catch (JsonException ex) when (ex is not PresetFormatException)
        {
            throw SyntaxError(utf8, lines, ex, sourceName);
        }

        return map;
    }

    private static string ValuePath(Stack<Frame> stack, PresetSourceMap map, PresetTextLocation location, JsonTokenType token, string? sourceName)
    {
        if (stack.Count == 0)
        {
            if (token != JsonTokenType.StartObject)
            {
                throw PresetSerializer.Fail(
                    PresetIssueCodes.NotAnObject,
                    $"Un preset est un objet JSON ({{ … }}) ; le document contient {DescribeToken(token)}{PresetPath.Describe(location)}.",
                    string.Empty,
                    location,
                    sourceName);
            }

            map.Add(string.Empty, location);
            return string.Empty;
        }

        var parent = stack.Peek();
        if (parent.IsObject)
        {
            var name = parent.PendingName ?? string.Empty;
            parent.PendingName = null;
            return PresetPath.Property(parent.Path, name);
        }

        var path = PresetPath.Index(parent.Path, parent.NextIndex++);
        map.Add(path, location);
        return path;
    }

    private static string DescribeToken(JsonTokenType token) => token switch
    {
        JsonTokenType.StartArray => "un tableau",
        JsonTokenType.String => "un texte",
        JsonTokenType.Number => "un nombre",
        JsonTokenType.True or JsonTokenType.False => "une valeur booléenne",
        JsonTokenType.Null => "la valeur null",
        _ => "une valeur",
    };

    private static PresetFormatException SyntaxError(byte[] utf8, LineIndex lines, JsonException ex, string? sourceName)
    {
        PresetTextLocation? location = null;
        var offset = utf8.Length;
        if (ex.LineNumber is { } line && ex.BytePositionInLine is { } position)
        {
            offset = lines.Offset(checked((int)line), checked((int)position));
            location = lines.Locate(offset);
        }

        var hint = Diagnose(utf8, offset);
        return PresetSerializer.Fail(
            PresetIssueCodes.InvalidJson,
            $"JSON invalide{PresetPath.Describe(location)} : {hint}",
            propertyPath: null,
            location,
            sourceName,
            ex);
    }

    /// <summary>Explique l'erreur de syntaxe d'après le texte qui précède la position signalée par le lecteur.</summary>
    internal static string Diagnose(byte[] utf8, int offset)
    {
        offset = Math.Clamp(offset, 0, utf8.Length);
        bool inString = false, escape = false, rootClosed = false;
        var depth = 0;
        var i = 0;
        while (i < offset)
        {
            var b = utf8[i];
            if (inString)
            {
                if (escape)
                {
                    escape = false;
                }
                else if (b == '\\')
                {
                    escape = true;
                }
                else if (b == '"')
                {
                    inString = false;
                }

                i++;
                continue;
            }

            if (b == '/' && i + 1 < utf8.Length && utf8[i + 1] == '/')
            {
                while (i < offset && utf8[i] != '\n')
                {
                    i++;
                }

                continue;
            }

            if (b == '/' && i + 1 < utf8.Length && utf8[i + 1] == '*')
            {
                var end = utf8.AsSpan(i + 2).IndexOf("*/"u8);
                i = end < 0 ? offset : Math.Min(offset, i + 2 + end + 2);
                continue;
            }

            switch (b)
            {
                case (byte)'"':
                    inString = true;
                    break;
                case (byte)'{' or (byte)'[':
                    depth++;
                    break;
                case (byte)'}' or (byte)']':
                    depth--;
                    rootClosed |= depth == 0;
                    break;
            }

            i++;
        }

        var rest = utf8.AsSpan(offset);
        var atEnd = rest.Trim(" \t\r\n"u8).IsEmpty;
        if (inString)
        {
            if (escape || (!rest.IsEmpty && rest[0] == '\\'))
            {
                return "séquence d'échappement invalide dans une chaîne. Dans un chemin Windows, chaque antislash doit être doublé "
                    + "(ex. « C:\\\\Pilotes ») ; vous pouvez aussi utiliser « / ».";
            }

            if (atEnd)
            {
                return "chaîne non terminée : un guillemet fermant (\") manque.";
            }

            if (rest[0] < 0x20)
            {
                return "caractère de contrôle (retour à la ligne, tabulation…) dans une chaîne : fermez la chaîne ou écrivez « \\n », « \\t ».";
            }

            return "chaîne invalide.";
        }

        if (depth >= MaxDepth - 1)
        {
            return $"imbrication trop profonde (au plus {MaxDepth} niveaux d'objets et de tableaux).";
        }

        if (atEnd)
        {
            return depth > 0
                ? "fin du document inattendue : une accolade « } » ou un crochet « ] » fermant manque probablement."
                : "fin du document inattendue.";
        }

        if (rootClosed && depth <= 0)
        {
            return "contenu inattendu après la fin de l'objet principal (un preset ne contient qu'un seul objet JSON).";
        }

        var c = (char)rest[0];
        if (char.IsAsciiLetter(c))
        {
            var length = 0;
            while (length < rest.Length && length < 24 && (char.IsAsciiLetterOrDigit((char)rest[length]) || rest[length] == '_'))
            {
                length++;
            }

            var word = Encoding.UTF8.GetString(rest[..length]);
            return word is "true" or "false" or "null"
                ? $"« {word} » inattendu : une virgule manque probablement entre deux éléments."
                : $"mot « {word} » inattendu : les textes et noms de propriétés s'écrivent entre guillemets doubles (\"…\"), "
                  + "les booléens en minuscules (true, false).";
        }

        return c switch
        {
            '\'' => "les chaînes et noms de propriétés JSON s'écrivent entre guillemets doubles (\"…\"), pas entre apostrophes.",
            '"' or '{' or '[' or '-' or (>= '0' and <= '9') => "élément inattendu : une virgule manque probablement entre deux éléments.",
            ',' => "virgule inattendue (virgule en double ou valeur manquante).",
            '}' or ']' => $"« {c} » inattendu : valeur manquante ou accolades et crochets mal appariés.",
            ':' => "deux-points inattendu : un nom de propriété doit être une chaîne entre guillemets, suivi d'une seule valeur.",
            _ => $"caractère inattendu « {c} ».",
        };
    }

    private sealed class Frame(string path, bool isObject)
    {
        public string Path { get; } = path;

        public bool IsObject { get; } = isObject;

        public string? PendingName { get; set; }

        public int NextIndex { get; set; }

        public Dictionary<string, PresetTextLocation> Names { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Conversion d'une position en octets vers une ligne et une colonne (en caractères).</summary>
    private sealed class LineIndex
    {
        private readonly byte[] _utf8;
        private readonly List<int> _starts = [0];

        /// <summary>Dernière position comptée : la lecture avance, et tout un preset peut tenir sur une ligne.</summary>
        private (int Start, int Offset, int Column) _last = (0, 0, 1);

        public LineIndex(byte[] utf8)
        {
            _utf8 = utf8;
            for (var i = 0; i < utf8.Length; i++)
            {
                if (utf8[i] == '\n')
                {
                    _starts.Add(i + 1);
                }
            }
        }

        public int Offset(int zeroBasedLine, int bytePositionInLine)
        {
            var line = Math.Clamp(zeroBasedLine, 0, _starts.Count - 1);
            return Math.Clamp(_starts[line] + bytePositionInLine, 0, _utf8.Length);
        }

        public PresetTextLocation Locate(int offset)
        {
            var index = _starts.BinarySearch(offset);
            var line = index >= 0 ? index : ~index - 1;
            var start = _starts[line];
            var (from, column) = _last.Start == start && _last.Offset <= offset ? (_last.Offset, _last.Column) : (start, 1);
            for (var i = from; i < offset && i < _utf8.Length; i++)
            {
                if ((_utf8[i] & 0xC0) != 0x80)
                {
                    column++;
                }
            }

            _last = (start, offset, column);
            return new PresetTextLocation(line + 1, column, offset - start);
        }
    }
}
