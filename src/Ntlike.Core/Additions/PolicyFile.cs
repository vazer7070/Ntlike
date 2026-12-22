using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Additions;

/// <summary>Enregistrement d'un fichier <c>Registry.pol</c>.</summary>
internal sealed record PolicyRecord(string Key, string Value, uint Type, byte[] Data);

/// <summary>
/// Fichiers <c>Registry.pol</c> ([MS-GPREG] 2.2.1) : en-tête <c>PReg</c> et version 1, puis enregistrements
/// <c>[clé;valeur;type;taille;données]</c> en UTF-16 petit-boutiste.
/// </summary>
internal static class PolicyFile
{
    private static readonly byte[] Header = [0x50, 0x52, 0x65, 0x67, 1, 0, 0, 0];

    /// <exception cref="InvalidDataException">Fichier d'un autre format ou tronqué.</exception>
    public static IReadOnlyList<PolicyRecord> Parse(byte[] content)
    {
        if (content.Length < Header.Length || !content.AsSpan(0, Header.Length).SequenceEqual(Header))
        {
            throw new InvalidDataException("ce n'est pas un fichier Registry.pol");
        }

        var records = new List<PolicyRecord>();
        var position = Header.Length;
        while (position < content.Length)
        {
            Expect('[');
            var key = Text();
            Expect(';');
            var value = Text();
            Expect(';');
            var type = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
            Expect(';');
            var size = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
            Expect(';');
            var data = Take(size > int.MaxValue ? int.MaxValue : (int)size).ToArray();
            Expect(']');
            records.Add(new PolicyRecord(key, value, type, data));
        }

        return records;

        ReadOnlySpan<byte> Take(int length)
        {
            if (length > content.Length - position)
            {
                throw new InvalidDataException("fichier Registry.pol tronqué");
            }

            position += length;
            return content.AsSpan(position - length, length);
        }

        void Expect(char expected)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(Take(2)) != expected)
            {
                throw new InvalidDataException("fichier Registry.pol endommagé, octet " + position.ToString(CultureInfo.InvariantCulture));
            }
        }

        string Text()
        {
            var text = new StringBuilder();
            while (BinaryPrimitives.ReadUInt16LittleEndian(Take(2)) is var c && c != 0)
            {
                text.Append((char)c);
            }

            return text.ToString();
        }
    }

    public static byte[] Write(IEnumerable<PolicyRecord> records)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode);
        writer.Write(Header);
        foreach (var record in records)
        {
            writer.Write(Encoding.Unicode.GetBytes("[" + record.Key + "\0;" + record.Value + "\0;"));
            writer.Write(record.Type);
            writer.Write(Encoding.Unicode.GetBytes(";"));
            writer.Write(record.Data.Length);
            writer.Write(Encoding.Unicode.GetBytes(";"));
            writer.Write(record.Data);
            writer.Write(Encoding.Unicode.GetBytes("]"));
        }

        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// Opérations de registre équivalentes. <c>**delvals.</c> (vider une clé) reste au traitement des stratégies par Windows, qui
    /// relit le fichier gardé dans l'image.
    /// </summary>
    public static IEnumerable<RegistryOperation> ToOperations(IEnumerable<PolicyRecord> records, GroupPolicyScope scope)
    {
        var root = scope == GroupPolicyScope.User ? @"HKCU\" : @"HKLM\";
        foreach (var record in records)
        {
            var key = root + record.Key.Trim('\\');
            if (record.Value.StartsWith("**del.", StringComparison.OrdinalIgnoreCase))
            {
                yield return RegistryOperation.DeleteValue(key, record.Value["**del.".Length..]);
            }
            else if (record.Value.Equals("**DeleteValues", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var name in List(record))
                {
                    yield return RegistryOperation.DeleteValue(key, name);
                }
            }
            else if (record.Value.Equals("**DeleteKeys", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var name in List(record))
                {
                    yield return RegistryOperation.DeleteKey(key + @"\" + name.Trim('\\'));
                }
            }
            else if (record.Value.StartsWith("**soft.", StringComparison.OrdinalIgnoreCase))
            {
                yield return Set(key, record with { Value = record.Value["**soft.".Length..] });
            }
            else if (!record.Value.StartsWith("**", StringComparison.Ordinal) && record.Value.Length > 0)
            {
                yield return Set(key, record);
            }
        }
    }

    private static string[] List(PolicyRecord record) => Decode(record.Data).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static RegistryOperation Set(string key, PolicyRecord record)
    {
        var data = record.Data;
        var (type, text) = record.Type switch
        {
            1 => (RegistryValueType.String, Decode(data)),
            2 => (RegistryValueType.ExpandString, Decode(data)),
            4 when data.Length == 4 => (RegistryValueType.DWord, BinaryPrimitives.ReadUInt32LittleEndian(data).ToString(CultureInfo.InvariantCulture)),
            7 => (RegistryValueType.MultiString, Decode(data).Replace('\0', '\n')),
            11 when data.Length == 8 => (RegistryValueType.QWord, BinaryPrimitives.ReadUInt64LittleEndian(data).ToString(CultureInfo.InvariantCulture)),
            0 => (RegistryValueType.None, Convert.ToHexString(data)),
            _ => (RegistryValueType.Binary, Convert.ToHexString(data)),
        };
        return new RegistryOperation { Key = key, Name = record.Value, Type = type, Data = text };
    }

    private static string Decode(byte[] data) => Encoding.Unicode.GetString(data).TrimEnd('\0');
}
