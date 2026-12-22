using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Ntlike.Core.Registry;

/// <summary>
/// Encodage « natif » des données de registre (octets passés à <c>RegSetValueEx</c>), indépendant de l'OS :
/// partagé par l'éditeur natif (<c>NativeRegistryEditor</c>), la validation des plans et les tests.
/// Les conventions sont celles de <see cref="RegFileWriter"/> (même interprétation de <see cref="RegistryOperation.Data"/>).
/// </summary>
public static class RegistryValueEncoder
{
    /// <summary><c>REG_NONE</c>.</summary>
    public const int RegNone = 0;

    /// <summary><c>REG_SZ</c>.</summary>
    public const int RegSz = 1;

    /// <summary><c>REG_EXPAND_SZ</c>.</summary>
    public const int RegExpandSz = 2;

    /// <summary><c>REG_BINARY</c>.</summary>
    public const int RegBinary = 3;

    /// <summary><c>REG_DWORD</c> (petit-boutiste).</summary>
    public const int RegDword = 4;

    /// <summary><c>REG_MULTI_SZ</c>.</summary>
    public const int RegMultiSz = 7;

    /// <summary><c>REG_QWORD</c> (petit-boutiste).</summary>
    public const int RegQword = 11;

    /// <summary>Type natif Win32 (<c>REG_*</c>) correspondant à <paramref name="type"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Type inconnu.</exception>
    public static int NativeType(RegistryValueType type) => type switch
    {
        RegistryValueType.String => RegSz,
        RegistryValueType.ExpandString => RegExpandSz,
        RegistryValueType.MultiString => RegMultiSz,
        RegistryValueType.DWord => RegDword,
        RegistryValueType.QWord => RegQword,
        RegistryValueType.Binary => RegBinary,
        RegistryValueType.None => RegNone,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Type de valeur de registre inconnu."),
    };

    /// <summary>
    /// Octets à écrire pour une donnée : chaînes UTF-16 LE terminées par un caractère nul, liste <c>REG_MULTI_SZ</c>
    /// terminée par un double nul, DWORD/QWORD petit-boutistes, binaire depuis l'hexadécimal.
    /// </summary>
    /// <exception cref="FormatException">Donnée invalide pour le type (ex. DWORD non numérique).</exception>
    /// <exception cref="OverflowException">Nombre hors limites.</exception>
    public static byte[] Encode(RegistryValueType type, string? data)
    {
        var text = data ?? string.Empty;
        switch (type)
        {
            case RegistryValueType.String:
            case RegistryValueType.ExpandString:
                return EncodeString(text);
            case RegistryValueType.MultiString:
                return EncodeMultiString(SplitMultiString(text));
            case RegistryValueType.DWord:
                var dword = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(dword, RegFileWriter.ParseDword(RequireNumber(text, type)));
                return dword;
            case RegistryValueType.QWord:
                var qword = new byte[8];
                BinaryPrimitives.WriteUInt64LittleEndian(qword, RegFileWriter.ParseQword(RequireNumber(text, type)));
                return qword;
            case RegistryValueType.Binary:
            case RegistryValueType.None:
                return RegFileWriter.ParseBinary(text);
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, "Type de valeur de registre inconnu.");
        }
    }

    /// <summary>Chaîne UTF-16 LE suivie d'un caractère nul.</summary>
    public static byte[] EncodeString(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = new byte[(text.Length + 1) * 2];
        Encoding.Unicode.GetBytes(text, 0, text.Length, bytes, 0);
        return bytes;
    }

    /// <summary>Liste <c>REG_MULTI_SZ</c> : chaque élément terminé par un nul, puis un nul final (une liste vide vaut deux octets nuls).</summary>
    public static byte[] EncodeMultiString(IEnumerable<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var buffer = new List<byte>();
        foreach (var item in items)
        {
            buffer.AddRange(EncodeString(item));
        }

        buffer.Add(0);
        buffer.Add(0);
        return buffer.ToArray();
    }

    /// <summary>
    /// Éléments d'une donnée <c>MultiString</c> (lignes séparées par <c>\n</c> ou <c>\r\n</c>) ; une donnée vide donne une liste vide.
    /// Même découpage que <see cref="RegFileWriter"/>.
    /// </summary>
    public static IReadOnlyList<string> SplitMultiString(string? data) =>
        string.IsNullOrEmpty(data) ? [] : data.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    /// <summary>Décode une chaîne UTF-16 LE lue dans le registre (caractères nuls finaux retirés).</summary>
    public static string DecodeString(ReadOnlySpan<byte> bytes)
    {
        var length = bytes.Length - (bytes.Length % 2);
        var text = Encoding.Unicode.GetString(bytes[..length]);
        return text.TrimEnd('\0');
    }

    /// <summary>Décode une liste <c>REG_MULTI_SZ</c> en donnée <c>MultiString</c> (éléments séparés par <c>\n</c>).</summary>
    public static string DecodeMultiString(ReadOnlySpan<byte> bytes)
    {
        var length = bytes.Length - (bytes.Length % 2);
        var text = Encoding.Unicode.GetString(bytes[..length]);
        if (text.EndsWith('\0'))
        {
            text = text[..^1];
        }

        if (text.EndsWith('\0'))
        {
            text = text[..^1];
        }

        return text.Replace('\0', '\n');
    }

    /// <summary>
    /// Vérifie une opération avant exécution : type et nature connus, clé non vide, donnée compatible avec le type.
    /// Retourne un message d'erreur en français, ou null si l'opération est valide.
    /// </summary>
    public static string? Validate(RegistryOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (!Enum.IsDefined(operation.Kind))
        {
            return $"nature d'opération inconnue ({(int)operation.Kind}).";
        }

        if (string.IsNullOrWhiteSpace(operation.Key))
        {
            return "clé de registre vide.";
        }

        if (operation.Kind != RegistryOperationKind.SetValue)
        {
            return null;
        }

        if (!Enum.IsDefined(operation.Type))
        {
            return $"type de valeur inconnu ({(int)operation.Type}).";
        }

        try
        {
            _ = Encode(operation.Type, operation.Data);
            return null;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            return operation.HidesData
                ? $"donnée invalide pour le type {TypeLabel(operation.Type)} (donnée sensible, non affichée)."
                : $"donnée « {operation.Data} » invalide pour le type {TypeLabel(operation.Type)}.";
        }
    }

    /// <summary>Nom Win32 du type (ex. <c>REG_DWORD</c>), pour les messages.</summary>
    public static string TypeLabel(RegistryValueType type) => type switch
    {
        RegistryValueType.String => "REG_SZ",
        RegistryValueType.ExpandString => "REG_EXPAND_SZ",
        RegistryValueType.MultiString => "REG_MULTI_SZ",
        RegistryValueType.DWord => "REG_DWORD",
        RegistryValueType.QWord => "REG_QWORD",
        RegistryValueType.Binary => "REG_BINARY",
        RegistryValueType.None => "REG_NONE",
        _ => ((int)type).ToString(CultureInfo.InvariantCulture),
    };

    private static string RequireNumber(string text, RegistryValueType type)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new FormatException($"Donnée {TypeLabel(type)} vide.");
        }

        return text;
    }
}
