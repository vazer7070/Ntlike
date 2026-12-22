using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Ntlike.Core.Registry;

/// <summary>
/// Génère le contenu d'un fichier .reg (format « Windows Registry Editor Version 5.00 »), à écrire en
/// <b>UTF-16 LE avec BOM</b> (<c>TextFileEncoding.Utf16LeBom</c>) puis à importer avec <c>reg import</c>.
/// Les opérations consécutives sur une même clé partagent un en-tête ; l'ordre est conservé.
/// Un .reg ne sait pas exprimer <see cref="RegistryOperation.OnlyIfKeyExists"/> : ces opérations sont écrites sans
/// condition, l'appelant doit les traiter à part (ex. test d'existence de la clé dans l'export PowerShell). De même,
/// <c>reg import</c> crée toute clé citée entre crochets, y compris pour une simple suppression de valeur.
/// </summary>
public static class RegFileWriter
{
    public const string Header = "Windows Registry Editor Version 5.00";

    private const string NewLine = "\r\n";
    private const int MaxLineLength = 78;

    private static readonly (string Short, string Full)[] Roots =
    [
        ("HKLM", "HKEY_LOCAL_MACHINE"),
        ("HKCU", "HKEY_CURRENT_USER"),
        ("HKCR", "HKEY_CLASSES_ROOT"),
        ("HKU", "HKEY_USERS"),
        ("HKCC", "HKEY_CURRENT_CONFIG"),
    ];

    /// <summary>
    /// Contenu du fichier .reg. Les données y figurent en clair, y compris celles des opérations
    /// <see cref="RegistryOperation.Sensitive"/>.
    /// </summary>
    public static string Write(IEnumerable<RegistryOperation> operations) => Write(operations, dataPlaceholder: null);

    /// <summary>
    /// Variante d'export : une opération pour laquelle <paramref name="dataPlaceholder"/> retourne un repère non null est
    /// écrite avec ce repère à la place de sa donnée (<c>"Nom"={Sensitive1}</c>), que le script exporté remplace à l'exécution.
    /// </summary>
    internal static string Write(IEnumerable<RegistryOperation> operations, Func<RegistryOperation, string?>? dataPlaceholder)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var sb = new StringBuilder();
        sb.Append(Header).Append(NewLine);
        string? currentKey = null;
        foreach (var operation in operations)
        {
            var key = FullKey(operation.Key);
            if (operation.Kind == RegistryOperationKind.DeleteKey)
            {
                sb.Append(NewLine);
                AppendComment(sb, operation.Comment);
                sb.Append("[-").Append(key).Append(']').Append(NewLine);
                currentKey = null;
                continue;
            }

            if (currentKey is null || !string.Equals(currentKey, key, StringComparison.OrdinalIgnoreCase))
            {
                sb.Append(NewLine).Append('[').Append(key).Append(']').Append(NewLine);
                currentKey = key;
            }

            AppendComment(sb, operation.Comment);
            switch (operation.Kind)
            {
                case RegistryOperationKind.CreateKey:
                    break;
                case RegistryOperationKind.DeleteValue:
                    sb.Append(ValueName(operation.Name)).Append("=-").Append(NewLine);
                    break;
                case RegistryOperationKind.SetValue:
                    var name = ValueName(operation.Name);
                    sb.Append(name).Append('=').Append(dataPlaceholder?.Invoke(operation) ?? FormatData(name.Length + 1, operation)).Append(NewLine);
                    break;
            }
        }

        sb.Append(NewLine);
        return sb.ToString();
    }

    /// <summary>
    /// Clé avec racine complète (<c>HKLM\X</c> → <c>HKEY_LOCAL_MACHINE\X</c>). Le séparateur est <c>\</c> : <c>/</c> est un
    /// caractère ordinaire d'un nom de clé (<c>…\MIME\Database\Content Type\text/xml</c>), jamais converti. Les clés saisies
    /// avec des <c>/</c> dans un preset sont normalisées avant, par <see cref="OfflineRegistryTranslator"/>.
    /// </summary>
    public static string FullKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var normalized = key.Trim().TrimEnd('\\');
        var separator = normalized.IndexOf('\\');
        var root = separator < 0 ? normalized : normalized[..separator];
        var rest = separator < 0 ? string.Empty : normalized[separator..];
        foreach (var (shortName, fullName) in Roots)
        {
            if (root.Equals(shortName, StringComparison.OrdinalIgnoreCase) || root.Equals(fullName, StringComparison.OrdinalIgnoreCase))
            {
                return fullName + rest;
            }
        }

        throw new FormatException($"Racine de registre inconnue : {key}");
    }

    /// <summary>Échappe une chaîne pour le format .reg (antislash et guillemet).</summary>
    public static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private static string ValueName(string? name) => string.IsNullOrEmpty(name) ? "@" : "\"" + Escape(name) + "\"";

    private static void AppendComment(StringBuilder sb, string? comment)
    {
        if (!string.IsNullOrWhiteSpace(comment))
        {
            sb.Append("; ").Append(comment.ReplaceLineEndings(" ").Trim()).Append(NewLine);
        }
    }

    private static string FormatData(int prefixLength, RegistryOperation operation)
    {
        var data = operation.Data ?? string.Empty;
        switch (operation.Type)
        {
            case RegistryValueType.String:
                return data.Contains('\r') || data.Contains('\n') || data.Contains('\0')
                    ? Hex("hex(1):", prefixLength, Utf16(data, terminators: 1))
                    : "\"" + Escape(data) + "\"";
            case RegistryValueType.ExpandString:
                return Hex("hex(2):", prefixLength, Utf16(data, terminators: 1));
            case RegistryValueType.MultiString:
                var items = data.Length == 0 ? [] : data.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                var bytes = new List<byte>();
                foreach (var item in items)
                {
                    bytes.AddRange(Utf16(item, terminators: 1));
                }

                bytes.AddRange(new byte[] { 0, 0 });
                return Hex("hex(7):", prefixLength, bytes);
            case RegistryValueType.DWord:
                return "dword:" + ParseDword(data).ToString("x8", CultureInfo.InvariantCulture);
            case RegistryValueType.QWord:
                var qword = new byte[8];
                BinaryPrimitives.WriteUInt64LittleEndian(qword, ParseQword(data));
                return Hex("hex(b):", prefixLength, qword);
            case RegistryValueType.Binary:
                return Hex("hex:", prefixLength, ParseBinary(data));
            case RegistryValueType.None:
                return Hex("hex(0):", prefixLength, ParseBinary(data));
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation.Type, "Type de valeur inconnu.");
        }
    }

    private static byte[] Utf16(string text, int terminators) =>
        Encoding.Unicode.GetBytes(text).Concat(new byte[terminators * 2]).ToArray();

    /// <summary>Octets hexadécimaux séparés par des virgules, avec continuation « \ » comme regedit.</summary>
    private static string Hex(string prefix, int prefixLength, IEnumerable<byte> bytes)
    {
        var sb = new StringBuilder(prefix);
        var lineLength = prefixLength + prefix.Length;
        var first = true;
        foreach (var b in bytes)
        {
            var token = b.ToString("x2", CultureInfo.InvariantCulture);
            if (!first)
            {
                if (lineLength + 3 > MaxLineLength)
                {
                    sb.Append(",\\").Append(NewLine).Append("  ");
                    lineLength = 2;
                }
                else
                {
                    sb.Append(',');
                    lineLength++;
                }
            }

            sb.Append(token);
            lineLength += 2;
            first = false;
        }

        return sb.ToString();
    }

    /// <summary>DWORD en décimal (éventuellement négatif) ou hexadécimal <c>0x…</c>.</summary>
    public static uint ParseDword(string data)
    {
        var text = data.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return uint.Parse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        var value = long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        return value switch
        {
            < int.MinValue or > uint.MaxValue => throw new FormatException($"DWORD hors limites : {data}"),
            < 0 => unchecked((uint)(int)value),
            _ => (uint)value,
        };
    }

    /// <summary>QWORD en décimal ou hexadécimal <c>0x…</c>.</summary>
    public static ulong ParseQword(string data)
    {
        var text = data.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ulong.Parse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        return text.StartsWith('-')
            ? unchecked((ulong)long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture))
            : ulong.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    /// <summary>Octets en hexadécimal : <c>01,ff</c>, <c>01 ff</c> ou <c>01ff</c>.</summary>
    public static byte[] ParseBinary(string data)
    {
        var compact = string.Concat(data.Where(c => !char.IsWhiteSpace(c) && c != ','));
        if (compact.Length % 2 != 0 || !compact.All(Uri.IsHexDigit))
        {
            throw new FormatException($"Données binaires invalides : {data}");
        }

        return Convert.FromHexString(compact);
    }
}
