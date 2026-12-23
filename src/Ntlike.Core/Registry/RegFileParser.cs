using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Registry;

/// <summary>Format d'un fichier .reg.</summary>
public enum RegFileFormat
{
    /// <summary>En-tête absent ou non reconnu.</summary>
    Unknown,

    /// <summary><c>REGEDIT4</c> : chaînes <c>hex(1)</c>, <c>hex(2)</c>, <c>hex(7)</c> en ANSI (Windows-1252).</summary>
    Regedit4,

    /// <summary><c>Windows Registry Editor Version 5.00</c> : chaînes <c>hex(…)</c> en UTF-16 LE.</summary>
    Regedit5,
}

/// <summary>Diagnostic d'analyse d'un fichier .reg (ligne physique, à partir de 1).</summary>
public sealed record RegFileDiagnostic(IssueSeverity Severity, int Line, string Message)
{
    /// <summary>Message précédé du numéro de ligne (ex. <c>Ligne 4 : …</c>).</summary>
    public override string ToString() => $"Ligne {Line} : {Message}";
}

/// <summary>Résultat de <see cref="RegFileParser.Parse(string)"/>.</summary>
public sealed class RegFileParseResult
{
    /// <summary>Format détecté d'après l'en-tête.</summary>
    public RegFileFormat Format { get; init; }

    /// <summary>Opérations dans l'ordre du fichier, clés telles qu'écrites (ex. <c>HKEY_LOCAL_MACHINE\SOFTWARE\…</c>).</summary>
    public IReadOnlyList<RegistryOperation> Operations { get; init; } = [];

    /// <summary>Erreurs et avertissements, dans l'ordre des lignes.</summary>
    public IReadOnlyList<RegFileDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>Vrai si au moins un diagnostic est une erreur (le fichier ne doit pas être appliqué).</summary>
    public bool HasErrors => Diagnostics.Any(d => d.Severity == IssueSeverity.Error);

    /// <summary>Diagnostics de gravité « erreur ».</summary>
    public IEnumerable<RegFileDiagnostic> Errors => Diagnostics.Where(d => d.Severity == IssueSeverity.Error);

    /// <summary>Diagnostics de gravité « avertissement ».</summary>
    public IEnumerable<RegFileDiagnostic> Warnings => Diagnostics.Where(d => d.Severity == IssueSeverity.Warning);
}

/// <summary>
/// Analyseur complet de fichiers .reg (<c>REGEDIT4</c> et <c>Windows Registry Editor Version 5.00</c>), à partir du texte
/// déjà décodé (<see cref="Planning.IPlanInputs.TryReadText"/>) :
/// lignes de continuation (<c>\</c> final hors guillemets), commentaires <c>;</c>, lignes vides, <c>[CLÉ]</c>, <c>[-CLÉ]</c>,
/// <c>"nom"=-</c>, <c>@=</c>, chaînes avec échappements <c>\\</c> et <c>\"</c>, <c>dword:</c>, <c>hex:</c> et <c>hex(0)</c> à
/// <c>hex(b)</c> (dont <c>hex(2)</c> et <c>hex(7)</c> décodés depuis l'UTF-16 LE, <c>hex(b)</c> QWORD).
/// Les erreurs indiquent la ligne ; l'analyse continue après une erreur pour toutes les signaler.
/// </summary>
/// <remarks>
/// Une section <c>[CLÉ]</c> sans valeur produit une opération <see cref="RegistryOperationKind.CreateKey"/> (comme regedit) ;
/// les sections contenant des valeurs n'en produisent pas (la clé est créée par l'écriture). Les types
/// <c>hex(5)</c> (DWORD gros-boutiste), <c>hex(6)</c> (lien), <c>hex(8)</c> à <c>hex(a)</c> (listes de ressources) et les
/// types inconnus ne sont pas représentables dans <see cref="RegistryOperation"/> : la valeur est ignorée avec un avertissement.
/// </remarks>
public static partial class RegFileParser
{
    /// <summary>En-tête des fichiers .reg Unicode (regedit 5).</summary>
    public const string Regedit5Header = "Windows Registry Editor Version 5.00";

    /// <summary>En-tête des fichiers .reg ANSI (regedit 4).</summary>
    public const string Regedit4Header = "REGEDIT4";

    /// <summary>Nombre d'erreurs qui arrête l'analyse, et d'avertissements au-delà duquel ils sont seulement comptés.</summary>
    private const int MaxDiagnostics = 200;

    /// <summary>Analyse le texte d'un fichier .reg.</summary>
    public static RegFileParseResult Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var state = new ParserState();
        var (lines, separators) = SplitLines(text.StartsWith('\uFEFF') ? text[1..] : text);

        var index = 0;
        while (index < lines.Count && string.IsNullOrWhiteSpace(lines[index]))
        {
            index++;
        }

        var format = RegFileFormat.Unknown;
        if (index < lines.Count)
        {
            var header = lines[index].Trim();
            if (header.Equals(Regedit5Header, StringComparison.OrdinalIgnoreCase))
            {
                format = RegFileFormat.Regedit5;
                index++;
            }
            else if (header.Equals(Regedit4Header, StringComparison.OrdinalIgnoreCase))
            {
                format = RegFileFormat.Regedit4;
                index++;
            }
            else
            {
                state.Error(index + 1, $"en-tête attendu « {Regedit5Header} » ou « {Regedit4Header} », trouvé « {Truncate(header)} ».");
            }
        }
        else
        {
            state.Error(1, $"fichier vide : l'en-tête « {Regedit5Header} » est attendu.");
        }

        state.Format = format == RegFileFormat.Unknown ? RegFileFormat.Regedit5 : format;
        string? currentKey = null;
        var sectionHasContent = false;
        var sectionLine = 0;
        var keyDeleted = false;

        void CloseSection()
        {
            if (currentKey is not null && !sectionHasContent)
            {
                state.Operations.Add(new RegistryOperation { Kind = RegistryOperationKind.CreateKey, Key = currentKey });
            }
        }

        while (index < lines.Count && !state.HasTooManyErrors)
        {
            var lineNumber = index + 1;
            var line = lines[index].Trim();
            index++;
            if (line.Length == 0 || line.StartsWith(';'))
            {
                continue;
            }

            if (line.StartsWith('['))
            {
                CloseSection();
                currentKey = null;
                keyDeleted = false;
                sectionHasContent = false;
                sectionLine = lineNumber;
                var close = line.LastIndexOf(']');
                if (close < 0)
                {
                    state.Error(lineNumber, "crochet fermant « ] » manquant dans le nom de clé.");
                    continue;
                }

                var trailing = line[(close + 1)..].Trim();
                if (trailing.Length > 0 && !trailing.StartsWith(';'))
                {
                    state.Error(lineNumber, $"texte inattendu après le nom de clé : « {Truncate(trailing)} ».");
                }

                var keyText = line[1..close];
                var delete = keyText.StartsWith('-');
                if (delete)
                {
                    keyText = keyText[1..];
                }

                keyText = keyText.Trim().TrimEnd('\\');
                if (keyText.Length == 0)
                {
                    state.Error(lineNumber, "nom de clé vide.");
                    continue;
                }

                if (delete)
                {
                    state.Operations.Add(new RegistryOperation { Kind = RegistryOperationKind.DeleteKey, Key = keyText });
                    keyDeleted = true;
                }
                else
                {
                    currentKey = keyText;
                }

                continue;
            }

            // Ligne de valeur, éventuellement continuée par « \ » sur les lignes suivantes.
            var logical = new StringBuilder(ReadMultilineString(lines, separators, ref index) ?? line);
            var continued = EndsWithContinuation(logical, 0);
            while (continued && index < lines.Count)
            {
                TrimContinuation(logical);
                var start = logical.Length;
                logical.Append(lines[index].Trim());
                index++;
                continued = EndsWithContinuation(logical, start);
            }

            if (continued)
            {
                state.Error(lineNumber, "ligne de continuation « \\ » en fin de fichier.");
                TrimContinuation(logical);
            }

            if (currentKey is null)
            {
                state.Error(
                    lineNumber,
                    keyDeleted
                        ? $"valeur après la suppression de clé de la ligne {sectionLine} : ouvrez d'abord une section [CLÉ]."
                        : "valeur en dehors de toute section [CLÉ].");
                continue;
            }

            sectionHasContent = true;
            if (ParseValueLine(logical.ToString(), lineNumber, currentKey, state) is { } operation)
            {
                state.Operations.Add(operation);
            }
        }

        CloseSection();
        if (state.HiddenWarnings is > 0 and var hidden)
        {
            state.Diagnostics.Add(new RegFileDiagnostic(IssueSeverity.Warning, lines.Count, $"et {hidden} {(hidden == 1 ? "autre avertissement" : "autres avertissements")}."));
        }

        if (state.HasTooManyErrors)
        {
            state.Diagnostics.Add(new RegFileDiagnostic(IssueSeverity.Error, lines.Count, "trop d'erreurs : analyse interrompue."));
        }

        return new RegFileParseResult { Format = format, Operations = state.Operations, Diagnostics = state.Diagnostics };
    }

    private static RegistryOperation? ParseValueLine(string line, int lineNumber, string key, ParserState state)
    {
        var position = 0;
        string? name;
        if (line[0] == '@')
        {
            name = null;
            position = 1;
        }
        else if (line[0] == '"')
        {
            if (!TryReadQuoted(line, ref position, lineNumber, state, out var quotedName))
            {
                return null;
            }

            name = quotedName.Length == 0 ? null : quotedName;
        }
        else
        {
            state.Error(lineNumber, $"nom de valeur attendu (\"nom\" ou @), trouvé « {Truncate(line)} ».");
            return null;
        }

        SkipWhitespace(line, ref position);
        if (position >= line.Length || line[position] != '=')
        {
            state.Error(lineNumber, "signe « = » attendu après le nom de la valeur.");
            return null;
        }

        position++;
        SkipWhitespace(line, ref position);
        var data = line[position..];
        var label = name is null ? "(par défaut)" : $"« {name} »";

        if (data.Length == 0)
        {
            state.Error(lineNumber, $"donnée manquante pour la valeur {label}.");
            return null;
        }

        if (data[0] == '-')
        {
            return ExpectEnd(line, position + 1, lineNumber, state)
                ? new RegistryOperation { Kind = RegistryOperationKind.DeleteValue, Key = key, Name = name }
                : null;
        }

        if (data[0] == '"')
        {
            if (!TryReadQuoted(line, ref position, lineNumber, state, out var value) || !ExpectEnd(line, position, lineNumber, state))
            {
                return null;
            }

            return RegistryOperation.SetString(key, name, value);
        }

        if (data.StartsWith("dword:", StringComparison.OrdinalIgnoreCase))
        {
            var (digits, rest) = SplitComment(data[6..]);
            if (rest is not null && !rest.StartsWith(';'))
            {
                state.Error(lineNumber, $"texte inattendu après la donnée DWORD de {label}.");
                return null;
            }

            if (digits.Length is 0 or > 8 || !digits.All(Uri.IsHexDigit))
            {
                state.Error(lineNumber, $"donnée DWORD invalide « {Truncate(digits)} » pour {label} (1 à 8 chiffres hexadécimaux attendus).");
                return null;
            }

            var dword = uint.Parse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return new RegistryOperation { Kind = RegistryOperationKind.SetValue, Key = key, Name = name, Type = RegistryValueType.DWord, Data = dword.ToString(CultureInfo.InvariantCulture) };
        }

        if (data.StartsWith("hex", StringComparison.OrdinalIgnoreCase))
        {
            return ParseHexValue(data, lineNumber, key, name, label, state);
        }

        state.Error(lineNumber, $"donnée non reconnue pour {label} : « {Truncate(data)} » (attendu : \"texte\", dword:, hex:, hex(n): ou -).");
        return null;
    }

    private static RegistryOperation? ParseHexValue(string data, int lineNumber, string key, string? name, string label, ParserState state)
    {
        var colon = data.IndexOf(':');
        if (colon < 0)
        {
            state.Error(lineNumber, $"« : » manquant après le type hexadécimal de {label}.");
            return null;
        }

        var typeText = data[..colon].Trim();
        uint nativeType;
        if (typeText.Equals("hex", StringComparison.OrdinalIgnoreCase))
        {
            nativeType = RegistryValueEncoder.RegBinary;
        }
        else if (typeText.Length > 5 && typeText.StartsWith("hex(", StringComparison.OrdinalIgnoreCase) && typeText.EndsWith(')')
                 && uint.TryParse(typeText[4..^1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsedType))
        {
            nativeType = parsedType;
        }
        else
        {
            state.Error(lineNumber, $"type de valeur inconnu « {Truncate(typeText)} » pour {label} (attendu : hex: ou hex(0) à hex(b)).");
            return null;
        }

        var (bytesText, rest) = SplitComment(data[(colon + 1)..]);
        if (rest is not null && !rest.StartsWith(';'))
        {
            state.Error(lineNumber, $"texte inattendu après les données hexadécimales de {label}.");
            return null;
        }

        var bytes = new List<byte>();
        foreach (var token in bytesText.Split(',', StringSplitOptions.TrimEntries))
        {
            if (token.Length == 0)
            {
                continue;
            }

            if (token.Length > 2 || !token.All(Uri.IsHexDigit))
            {
                state.Error(lineNumber, $"octet hexadécimal invalide « {Truncate(token)} » dans {label}.");
                return null;
            }

            bytes.Add(byte.Parse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }

        var raw = bytes.ToArray();
        RegistryOperation Set(RegistryValueType type, string value) =>
            new() { Kind = RegistryOperationKind.SetValue, Key = key, Name = name, Type = type, Data = value };

        switch (nativeType)
        {
            case (uint)RegistryValueEncoder.RegNone:
                return Set(RegistryValueType.None, FormatBinary(raw));
            case (uint)RegistryValueEncoder.RegBinary:
                return Set(RegistryValueType.Binary, FormatBinary(raw));
            case (uint)RegistryValueEncoder.RegSz:
            case (uint)RegistryValueEncoder.RegExpandSz:
                var type = nativeType == RegistryValueEncoder.RegSz ? RegistryValueType.String : RegistryValueType.ExpandString;
                return DecodeText(raw, lineNumber, label, state, out var text) ? Set(type, StripTerminator(text)) : null;
            case (uint)RegistryValueEncoder.RegMultiSz:
                if (!DecodeText(raw, lineNumber, label, state, out var multi))
                {
                    return null;
                }

                var items = SplitMultiString(multi);
                if (items.Any(i => i.Contains('\n') || i.Contains('\r')))
                {
                    state.Warning(lineNumber, $"un élément de la liste {label} contient un saut de ligne : il sera découpé en plusieurs éléments.");
                }

                return Set(RegistryValueType.MultiString, string.Join('\n', items));
            case (uint)RegistryValueEncoder.RegDword:
                if (raw.Length != 4)
                {
                    state.Error(lineNumber, $"hex(4) de {label} : 4 octets attendus, {raw.Length} trouvé(s).");
                    return null;
                }

                return Set(RegistryValueType.DWord, BinaryPrimitives.ReadUInt32LittleEndian(raw).ToString(CultureInfo.InvariantCulture));
            case (uint)RegistryValueEncoder.RegQword:
                if (raw.Length != 8)
                {
                    state.Error(lineNumber, $"hex(b) de {label} : 8 octets attendus, {raw.Length} trouvé(s).");
                    return null;
                }

                return Set(RegistryValueType.QWord, BinaryPrimitives.ReadUInt64LittleEndian(raw).ToString(CultureInfo.InvariantCulture));
            default:
                state.Warning(lineNumber, $"valeur {label} ignorée : type {UnsupportedTypeLabel(nativeType)} non pris en charge par NTLike.");
                return null;
        }

        bool DecodeText(byte[] value, int number, string valueLabel, ParserState parser, out string decoded)
        {
            if (parser.Format == RegFileFormat.Regedit4)
            {
                decoded = Windows1252.GetString(value);
                return true;
            }

            if (value.Length % 2 != 0)
            {
                parser.Error(number, $"données UTF-16 de {valueLabel} : nombre d'octets impair ({value.Length}).");
                decoded = string.Empty;
                return false;
            }

            decoded = Encoding.Unicode.GetString(value);
            return true;
        }
    }

    private static string UnsupportedTypeLabel(uint nativeType) => nativeType switch
    {
        5 => "REG_DWORD_BIG_ENDIAN (hex(5))",
        6 => "REG_LINK (hex(6))",
        8 => "REG_RESOURCE_LIST (hex(8))",
        9 => "REG_FULL_RESOURCE_DESCRIPTOR (hex(9))",
        10 => "REG_RESOURCE_REQUIREMENTS_LIST (hex(a))",
        _ => $"hex({nativeType.ToString("x", CultureInfo.InvariantCulture)})",
    };

    private static Encoding Windows1252 { get; } =
        CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1;

    /// <summary>Retire un unique caractère nul final (terminateur des chaînes <c>hex(1)</c> et <c>hex(2)</c>).</summary>
    private static string StripTerminator(string text) => text.EndsWith('\0') ? text[..^1] : text;

    /// <summary>Éléments d'une liste <c>REG_MULTI_SZ</c> décodée : terminateur final et terminateur du dernier élément retirés.</summary>
    private static IReadOnlyList<string> SplitMultiString(string text)
    {
        if (text.EndsWith('\0'))
        {
            text = text[..^1];
        }

        if (text.EndsWith('\0'))
        {
            text = text[..^1];
        }

        return text.Length == 0 ? [] : text.Split('\0');
    }

    private static string FormatBinary(byte[] bytes) =>
        string.Join(',', bytes.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));

    /// <summary>Lit une chaîne entre guillemets à partir de <paramref name="position"/> (sur le guillemet ouvrant).</summary>
    private static bool TryReadQuoted(string line, ref int position, int lineNumber, ParserState state, out string value)
    {
        var sb = new StringBuilder();
        var i = position + 1;
        while (i < line.Length)
        {
            var c = line[i];
            if (c == '\\')
            {
                if (i + 1 >= line.Length)
                {
                    break;
                }

                var next = line[i + 1];
                if (next is '\\' or '"')
                {
                    sb.Append(next);
                }
                else
                {
                    sb.Append('\\').Append(next);
                    state.Warning(lineNumber, $"séquence d'échappement inconnue « \\{next} » conservée telle quelle (écrire « \\\\ » pour une barre oblique inverse).");
                }

                i += 2;
                continue;
            }

            if (c == '"')
            {
                position = i + 1;
                value = sb.ToString();
                return true;
            }

            sb.Append(c);
            i++;
        }

        state.Error(lineNumber, "guillemet fermant manquant.");
        value = string.Empty;
        return false;
    }

    /// <summary>Après une donnée complète, seul un commentaire « ; » est toléré.</summary>
    private static bool ExpectEnd(string line, int position, int lineNumber, ParserState state)
    {
        var rest = line[position..].Trim();
        if (rest.Length == 0 || rest.StartsWith(';'))
        {
            return true;
        }

        state.Error(lineNumber, $"texte inattendu après la donnée : « {Truncate(rest)} ».");
        return false;
    }

    /// <summary>Sépare une donnée sans guillemets de son éventuel commentaire ou texte final.</summary>
    private static (string Value, string? Remainder) SplitComment(string text)
    {
        var semicolon = text.IndexOf(';');
        var value = semicolon < 0 ? text : text[..semicolon];
        var rest = semicolon < 0 ? null : text[semicolon..];
        var trimmed = value.Trim();
        var space = trimmed.IndexOfAny([' ', '\t']);
        if (space >= 0 && !trimmed.Contains(','))
        {
            return (trimmed[..space], trimmed[space..].Trim() + (rest ?? string.Empty));
        }

        return (trimmed, rest);
    }

    /// <summary>
    /// Chaîne écrite sur plusieurs lignes : regedit exporte tels quels les sauts de ligne d'une valeur. <paramref name="index"/>
    /// désigne la ligne qui suit celle du nom et avance après le guillemet fermant ; null (rien n'est consommé) si la chaîne tient
    /// sur une ligne ou n'est jamais fermée.
    /// </summary>
    private static string? ReadMultilineString(List<string> lines, List<string> separators, ref int index)
    {
        var first = lines[index - 1].TrimStart();
        if (!OpenStringLine.IsMatch(first))
        {
            return null;
        }

        var text = new StringBuilder(first).Append(separators[index - 1]);
        for (var i = index; i < lines.Count; i++)
        {
            text.Append(lines[i]);
            if (LastStringLine.IsMatch(lines[i]))
            {
                index = i + 1;
                return text.ToString().TrimEnd();
            }

            if (!InnerStringLine.IsMatch(lines[i]))
            {
                return null;
            }

            text.Append(separators[i]);
        }

        return null;
    }

    [GeneratedRegex("""^(?:@|"(?:[^"\\]|\\.)*")\s*=\s*"(?:[^"\\]|\\.)*$""", RegexOptions.CultureInvariant)]
    private static partial Regex OpenStringLine { get; }

    [GeneratedRegex("""^(?:[^"\\]|\\.)*$""", RegexOptions.CultureInvariant)]
    private static partial Regex InnerStringLine { get; }

    [GeneratedRegex("""^(?:[^"\\]|\\.)*"\s*(?:;.*)?$""", RegexOptions.CultureInvariant)]
    private static partial Regex LastStringLine { get; }

    /// <summary>
    /// Vrai si la ligne logique se termine par « \ » en dehors d'une chaîne entre guillemets. <paramref name="start"/> est la
    /// position de la dernière ligne ajoutée, toujours hors guillemets : seule cette partie est relue.
    /// </summary>
    private static bool EndsWithContinuation(StringBuilder line, int start)
    {
        var inQuotes = false;
        var lastSignificant = start > 0 ? line[start - 1] : '\0';
        for (var i = start; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inQuotes = false;
                }

                lastSignificant = c;
                continue;
            }

            if (c == '"')
            {
                inQuotes = true;
            }

            if (!char.IsWhiteSpace(c))
            {
                lastSignificant = c;
            }
        }

        return !inQuotes && lastSignificant == '\\';
    }

    private static void TrimContinuation(StringBuilder line)
    {
        TrimEnd(line);
        line.Length--;
        TrimEnd(line);
    }

    private static void TrimEnd(StringBuilder line)
    {
        while (line.Length > 0 && char.IsWhiteSpace(line[^1]))
        {
            line.Length--;
        }
    }

    private static void SkipWhitespace(string line, ref int position)
    {
        while (position < line.Length && char.IsWhiteSpace(line[position]))
        {
            position++;
        }
    }

    /// <summary>Lignes physiques et saut de ligne qui suit chacune (vide pour la dernière).</summary>
    private static (List<string> Lines, List<string> Separators) SplitLines(string text)
    {
        var lines = new List<string>();
        var separators = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '\r' or '\n')
            {
                lines.Add(text[start..i]);
                var end = i;
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                start = i + 1;
                separators.Add(text[end..start]);
            }
        }

        if (start < text.Length)
        {
            lines.Add(text[start..]);
            separators.Add(string.Empty);
        }

        return (lines, separators);
    }

    private static string Truncate(string text) => text.Length <= 60 ? text : text[..57] + "...";

    private sealed class ParserState
    {
        private int _errors;
        private int _warnings;

        public bool HasTooManyErrors => _errors >= MaxDiagnostics;

        /// <summary>Avertissements comptés, mais absents de <see cref="Diagnostics"/>.</summary>
        public int HiddenWarnings => Math.Max(0, _warnings - MaxDiagnostics);

        public RegFileFormat Format { get; set; } = RegFileFormat.Regedit5;

        public List<RegistryOperation> Operations { get; } = new();

        public List<RegFileDiagnostic> Diagnostics { get; } = new();

        public void Error(int line, string message)
        {
            _errors++;
            Diagnostics.Add(new RegFileDiagnostic(IssueSeverity.Error, line, message));
        }

        public void Warning(int line, string message)
        {
            if (++_warnings <= MaxDiagnostics)
            {
                Diagnostics.Add(new RegFileDiagnostic(IssueSeverity.Warning, line, message));
            }
        }
    }
}
