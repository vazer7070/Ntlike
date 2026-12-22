using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Inventory.Hives;

/// <summary>Valeur d'une clé de ruche ; ses données sont lues à la demande.</summary>
public sealed class RegistryHiveValue
{
    private const uint RegLink = 6;

    private readonly RegistryHive _hive;
    private readonly uint _size;
    private readonly uint _dataOffset;

    internal RegistryHiveValue(RegistryHive hive, string? name, uint rawType, uint size, uint dataOffset)
    {
        _hive = hive;
        Name = name;
        RawType = rawType;
        _size = size;
        _dataOffset = dataOffset;
    }

    /// <summary>Nom ; null pour la valeur par défaut.</summary>
    public string? Name { get; }

    /// <summary>Type natif (<c>REG_*</c>).</summary>
    public uint RawType { get; }

    /// <summary>Type correspondant ; <see cref="RegistryValueType.Binary"/> pour un type natif sans équivalent.</summary>
    public RegistryValueType Type => RawType switch
    {
        RegistryValueEncoder.RegNone => RegistryValueType.None,
        RegistryValueEncoder.RegSz => RegistryValueType.String,
        RegistryValueEncoder.RegExpandSz => RegistryValueType.ExpandString,
        RegistryValueEncoder.RegDword => RegistryValueType.DWord,
        RegistryValueEncoder.RegMultiSz => RegistryValueType.MultiString,
        RegistryValueEncoder.RegQword => RegistryValueType.QWord,
        _ => RegistryValueType.Binary,
    };

    /// <summary>Taille des données déclarée, en octets.</summary>
    public long Size => _size & 0x7FFFFFFF;

    public byte[] GetData() => _hive.ReadData(_size, _dataOffset);

    /// <summary>Texte (<c>REG_SZ</c>, <c>REG_EXPAND_SZ</c>, <c>REG_LINK</c>) jusqu'au premier caractère nul ; null pour un autre type.</summary>
    public string? AsString()
    {
        if (RawType is not (RegistryValueEncoder.RegSz or RegistryValueEncoder.RegExpandSz or RegLink))
        {
            return null;
        }

        var text = Decode(GetData());
        var end = text.IndexOf('\0');
        return end < 0 ? text : text[..end];
    }

    /// <summary>Nombre (<c>REG_DWORD</c>, <c>REG_QWORD</c>) ; null pour un autre type ou une taille inattendue.</summary>
    public ulong? AsNumber()
    {
        var data = GetData();
        return (RawType, data.Length) switch
        {
            (RegistryValueEncoder.RegDword, 4) => BinaryPrimitives.ReadUInt32LittleEndian(data),
            (RegistryValueEncoder.RegQword, 8) => BinaryPrimitives.ReadUInt64LittleEndian(data),
            _ => null,
        };
    }

    /// <summary>Éléments d'une liste <c>REG_MULTI_SZ</c> (ou texte seul d'une chaîne) ; vide pour un autre type.</summary>
    public IReadOnlyList<string> AsStrings()
    {
        if (RawType != RegistryValueEncoder.RegMultiSz)
        {
            return AsString() is { Length: > 0 } text ? [text] : [];
        }

        return Decode(GetData()).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Type et donnée selon la convention de <see cref="RegistryOperation.Data"/> ; une taille anormale donne du binaire.</summary>
    public OfflineRegistryValue ToOfflineValue()
    {
        var (type, data) = Type switch
        {
            RegistryValueType.String or RegistryValueType.ExpandString => (Type, AsString()!),
            RegistryValueType.MultiString => (Type, RegistryValueEncoder.DecodeMultiString(GetData())),
            RegistryValueType.DWord or RegistryValueType.QWord when AsNumber() is { } number => (Type, number.ToString(CultureInfo.InvariantCulture)),
            RegistryValueType.None => (Type, FormatBinary(GetData())),
            _ => (RegistryValueType.Binary, FormatBinary(GetData())),
        };
        return new OfflineRegistryValue(Name, type, data) { RawType = (int)RawType };
    }

    private static string Decode(byte[] data) => Encoding.Unicode.GetString(data, 0, data.Length - (data.Length % 2));

    private static string FormatBinary(byte[] data) => string.Join(',', data.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
}
