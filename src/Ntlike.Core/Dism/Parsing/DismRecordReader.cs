using System.Text.RegularExpressions;

namespace Ntlike.Core.Dism.Parsing;

/// <summary>Champ « Clé : valeur » d'un bloc de sortie DISM, avec ses lignes de continuation (ex. liste des langues).</summary>
public sealed class DismField
{
    private readonly List<string> _continuation = new();

    internal DismField(string key, string value)
    {
        Key = key;
        Value = value;
    }

    /// <summary>Clé telle qu'affichée (espaces multiples réduits), ex. <c>ServicePack Build</c>.</summary>
    public string Key { get; }

    /// <summary>Valeur (vide si la ligne se termine par <c> :</c>).</summary>
    public string Value { get; }

    /// <summary>Lignes suivantes rattachées au champ (valeurs de liste indentées).</summary>
    public IReadOnlyList<string> Continuation => _continuation;

    /// <summary>Valeur puis lignes de continuation non vides.</summary>
    public IReadOnlyList<string> AllValues =>
        (Value.Length == 0 ? _continuation : [Value, .. _continuation]).ToList();

    internal void AddContinuation(string line) => _continuation.Add(line);

    public override string ToString() => $"{Key} : {Value}";
}

/// <summary>Bloc de champs (une édition, un paquet, un pilote...) lu dans la sortie de DISM.</summary>
public sealed class DismRecord
{
    private readonly List<DismField> _fields = new();

    /// <summary>Champs dans l'ordre d'affichage.</summary>
    public IReadOnlyList<DismField> Fields => _fields;

    /// <summary>Valeur du premier champ portant cette clé (comparaison insensible à la casse et aux espaces), ou null.</summary>
    public string? this[string key] => Get(key);

    /// <summary>Valeur du premier champ portant cette clé, ou null s'il est absent.</summary>
    public string? Get(string key) => Find(key)?.Value;

    /// <summary>Valeur du premier champ portant l'une des clés, ou null.</summary>
    public string? GetAny(params string[] keys)
    {
        foreach (var key in keys)
        {
            if (Find(key) is { } field)
            {
                return field.Value;
            }
        }

        return null;
    }

    /// <summary>Valeur et lignes de continuation du champ (vide s'il est absent).</summary>
    public IReadOnlyList<string> GetValues(string key) => Find(key)?.AllValues ?? [];

    public bool Contains(string key) => Find(key) is not null;

    public DismField? Find(string key)
    {
        var wanted = DismRecordReader.NormalizeKey(key);
        return _fields.FirstOrDefault(f => string.Equals(f.Key, wanted, StringComparison.OrdinalIgnoreCase));
    }

    internal DismField Add(string key, string value)
    {
        var field = new DismField(key, value);
        _fields.Add(field);
        return field;
    }

    public override string ToString() => string.Join("; ", _fields);
}

/// <summary>
/// Lecture des blocs « Clé : valeur » produits par les commandes <c>/Get-*</c> de DISM, au format liste (par défaut)
/// ou tableau (<c>/Format:Table</c>).
/// </summary>
/// <remarks>
/// <para>Format liste : une clé suivie d'au moins une espace puis de <c>:</c> (<c>Index : 1</c>) ; la bannière
/// <c>Version: x</c> n'est donc pas un champ. Les blocs sont séparés par des lignes vides ; à défaut (blocs accolés),
/// la répétition d'une clé déjà présente dans le bloc courant ouvre un nouveau bloc. Les lignes indentées (ou les
/// valeurs isolées) qui suivent une clé sans valeur sont des continuations (ex. <c>Languages :</c>). Les lignes de
/// progression, de succès, d'erreur et le texte libre sont ignorés ; les clés inconnues sont conservées.</para>
/// <para>Format tableau : lignes de tirets ignorées, en-tête (première ligne à colonnes <c>|</c>) donnant les clés,
/// chaque ligne suivante découpée sur <c>|</c>.</para>
/// </remarks>
public static partial class DismRecordReader
{
    /// <summary>Lit les blocs d'une sortie DISM (tableau si un tableau est détecté, sinon liste).</summary>
    public static IReadOnlyList<DismRecord> Read(string? text)
    {
        var lines = DismOutput.SplitLines(text);
        return TryReadTable(lines, out var table) ? table : ReadList(lines);
    }

    /// <summary>Lit les blocs au format liste uniquement.</summary>
    public static IReadOnlyList<DismRecord> ReadList(string? text) => ReadList(DismOutput.SplitLines(text));

    /// <summary>Normalise une clé : espaces de bord supprimés, espaces multiples réduits.</summary>
    public static string NormalizeKey(string key) => DismOutput.CollapseSpaces(key);

    private static List<DismRecord> ReadList(IReadOnlyList<string> lines)
    {
        var records = new List<DismRecord>();
        DismRecord? current = null;
        DismField? listField = null;

        void Close()
        {
            if (current is { Fields.Count: > 0 })
            {
                records.Add(current);
            }

            current = null;
            listField = null;
        }

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                Close();
                continue;
            }

            if (DismProgress.IsProgressLine(trimmed))
            {
                continue;
            }

            var match = KeyValueRegex().Match(trimmed);
            if (match.Success)
            {
                var key = NormalizeKey(match.Groups["k"].Value);
                var value = match.Groups["v"].Success ? match.Groups["v"].Value.Trim() : string.Empty;
                if (current is not null && current.Contains(key))
                {
                    Close();
                }

                current ??= new DismRecord();
                var field = current.Add(key, value);
                listField = field;
                continue;
            }

            if (listField is not null && IsContinuation(raw, trimmed, listField))
            {
                listField.AddContinuation(trimmed);
                continue;
            }

            // Texte libre (en-têtes, messages) : il interrompt une éventuelle liste.
            listField = null;
        }

        Close();
        return records;
    }

    private static bool IsContinuation(string raw, string trimmed, DismField field)
    {
        if (IsKnownMessage(trimmed))
        {
            return false;
        }

        if (raw.Length > 0 && char.IsWhiteSpace(raw[0]))
        {
            // Valeur de liste indentée (ex. « en-US (Default) » sous « Languages : »).
            return true;
        }

        // Valeur non indentée : acceptée seulement juste sous une clé sans valeur et si ce n'est pas une phrase.
        return field.Value.Length == 0 && !trimmed.EndsWith('.') && !trimmed.Contains(" : ", StringComparison.Ordinal);
    }

    private static bool IsKnownMessage(string trimmed) =>
        DismOutput.IsSuccessLine(trimmed)
        || (trimmed.StartsWith("Error", StringComparison.OrdinalIgnoreCase) && trimmed.Contains(':', StringComparison.Ordinal))
        || trimmed.StartsWith("The DISM log file", StringComparison.OrdinalIgnoreCase)
        || trimmed.StartsWith(DismOutput.BannerTitle, StringComparison.OrdinalIgnoreCase);

    private static bool TryReadTable(IReadOnlyList<string> lines, out List<DismRecord> records)
    {
        records = new List<DismRecord>();
        var headerIndex = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (!line.Contains('|', StringComparison.Ordinal) || IsSeparator(line))
            {
                continue;
            }

            var previousIsSeparator = i > 0 && IsSeparator(lines[i - 1].Trim());
            var nextIsSeparator = i + 1 < lines.Count && IsSeparator(lines[i + 1].Trim());
            if (previousIsSeparator || nextIsSeparator)
            {
                headerIndex = i;
                break;
            }
        }

        if (headerIndex < 0)
        {
            return false;
        }

        var columns = SplitCells(lines[headerIndex].Trim()).Select(NormalizeKey).ToList();
        if (columns.Count < 2 || columns.Any(c => c.Length == 0))
        {
            return false;
        }

        for (var i = headerIndex + 1; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || IsSeparator(line) || !line.Contains('|', StringComparison.Ordinal))
            {
                continue;
            }

            var cells = SplitCells(line);
            if (cells.Count > columns.Count)
            {
                cells = [.. cells.Take(columns.Count - 1), string.Join(" | ", cells.Skip(columns.Count - 1))];
            }

            var record = new DismRecord();
            for (var c = 0; c < columns.Count; c++)
            {
                record.Add(columns[c], c < cells.Count ? cells[c] : string.Empty);
            }

            records.Add(record);
        }

        return true;
    }

    private static List<string> SplitCells(string line) =>
        CellSeparatorRegex().Split(line).Select(c => c.Trim()).ToList();

    private static bool IsSeparator(string line) =>
        line.Length > 0
        && line.Count(c => c == '-') >= 3
        && line.All(c => c is '-' or '|' or ' ' or '\t' or '+');

    /// <summary>Clé : lettre initiale puis lettres, chiffres, espaces, « / ( ) . _ - » ; au moins une espace avant <c>:</c>.</summary>
    [GeneratedRegex(@"^(?<k>[A-Za-z][A-Za-z0-9 /()._\-]*?)\s+:\s*(?<v>.*?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyValueRegex();

    [GeneratedRegex(@"\s*\|\s*", RegexOptions.CultureInvariant)]
    private static partial Regex CellSeparatorRegex();
}
