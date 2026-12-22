using System.Buffers.Binary;
using System.Text;

namespace Ntlike.Core.Inventory.Hives;

/// <summary>État d'un fichier de ruche à l'ouverture.</summary>
public enum RegistryHiveState
{
    /// <summary>Fermée proprement.</summary>
    Clean,

    /// <summary>Non fermée proprement ; journaux de transactions appliqués en mémoire.</summary>
    Recovered,

    /// <summary>Non fermée proprement, sans journal utilisable : le contenu peut être incomplet.</summary>
    Dirty,
}

/// <summary>
/// Fichier de ruche de registre (format REGF) ouvert en lecture seule, sans chargement dans le registre de l'ordinateur et sans
/// droit d'administrateur. Rien n'est écrit, même si la ruche n'a pas été fermée proprement (<see cref="State"/>).
/// </summary>
/// <remarks>
/// Les clés sont lues à la demande. Une cellule abîmée est ignorée et comptée (<see cref="DamagedCells"/>) ; seules une signature
/// ou une racine invalides empêchent l'ouverture.
/// </remarks>
public sealed class RegistryHive : IDisposable
{
    /// <summary>Profondeur maximale d'une arborescence du registre.</summary>
    internal const int MaxDepth = 512;

    private const uint NoOffset = 0xFFFFFFFF;
    private const int KeyHeaderSize = 76;
    private const int ValueHeaderSize = 20;
    private const int MaxInlineData = 16344;
    private const int CompressedKeyName = 0x20;
    private const int CompressedValueName = 0x1;
    private const int MaxValueDataSize = 64 * 1024 * 1024;

    private readonly HiveFile _file;
    private int _damagedCells;

    private RegistryHive(HiveFile file, string path)
    {
        _file = file;
        Path = path;
        Root = ReadKey(file.Header.RootOffset, null) ?? throw new InvalidDataException($"Racine de la ruche illisible : {path}");
    }

    /// <summary>Fichier ouvert.</summary>
    public string Path { get; }

    public RegistryHiveState State => _file.State;

    /// <summary>Cellules abîmées rencontrées depuis l'ouverture.</summary>
    public int DamagedCells => _damagedCells;

    /// <summary>Clé racine.</summary>
    public RegistryHiveKey Root { get; }

    /// <summary>Ouvre un fichier de ruche ; les autres programmes gardent le droit de le lire et de l'écrire.</summary>
    /// <exception cref="InvalidDataException">Le fichier n'est pas une ruche ou sa racine est illisible.</exception>
    /// <exception cref="IOException">Fichier absent ou verrouillé (ruche chargée dans un registre).</exception>
    public static RegistryHive Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = HiveFile.Open(path);
        try
        {
            return new RegistryHive(file, path);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Clé relative à la racine (séparateur <c>\</c>, casse indifférente ; vide = racine) ; null si elle n'existe pas.</summary>
    public RegistryHiveKey? OpenKey(string path) => Root.OpenSubKey(path);

    public void Dispose() => _file.Dispose();

    /// <summary>Lit une clé ; null si la cellule est abîmée ou n'appartient pas à <paramref name="parent"/>.</summary>
    internal RegistryHiveKey? ReadKey(uint offset, RegistryHiveKey? parent)
    {
        Span<byte> header = stackalloc byte[KeyHeaderSize];
        if (!TryGetCell(offset, KeyHeaderSize, out var position, out var length)
            || !_file.TryRead(position, header)
            || header[0] != 'n' || header[1] != 'k'
            || (parent is not null && BinaryPrimitives.ReadUInt32LittleEndian(header[16..]) != parent.Offset))
        {
            return Damaged<RegistryHiveKey>();
        }

        var flags = BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
        if (ReadName(position + KeyHeaderSize, length - KeyHeaderSize, BinaryPrimitives.ReadUInt16LittleEndian(header[72..]), (flags & CompressedKeyName) != 0) is not { } name)
        {
            return Damaged<RegistryHiveKey>();
        }

        return new RegistryHiveKey(this, parent, offset, name, flags)
        {
            LastWritten = ReadFileTime(BinaryPrimitives.ReadInt64LittleEndian(header[4..])),
            SubKeyCount = Count(BinaryPrimitives.ReadUInt32LittleEndian(header[20..]), KeyHeaderSize),
            SubKeyList = BinaryPrimitives.ReadUInt32LittleEndian(header[28..]),
            ValueCount = Count(BinaryPrimitives.ReadUInt32LittleEndian(header[36..]), sizeof(uint)),
            ValueList = BinaryPrimitives.ReadUInt32LittleEndian(header[40..]),
        };
    }

    /// <summary>Adresses des sous-clés, dans l'ordre du registre, avec leur empreinte de nom quand la liste en a une.</summary>
    internal IEnumerable<(uint Offset, uint? Hash)> ReadSubKeyOffsets(RegistryHiveKey key)
    {
        if (key.SubKeyCount == 0 || key.SubKeyList == NoOffset || ReadList(key.SubKeyList) is not { } list)
        {
            yield break;
        }

        var remaining = key.SubKeyCount;
        if (list.Kind != "ri")
        {
            foreach (var element in list.Elements.Take(remaining))
            {
                yield return element;
            }

            yield break;
        }

        foreach (var (offset, _) in list.Elements)
        {
            if (ReadList(offset) is not { } part)
            {
                continue;
            }

            if (part.Kind == "ri")
            {
                Damaged<object>();
                continue;
            }

            foreach (var element in part.Elements)
            {
                if (remaining-- == 0)
                {
                    yield break;
                }

                yield return element;
            }
        }
    }

    internal IReadOnlyList<RegistryHiveValue> ReadValues(RegistryHiveKey key)
    {
        if (key.ValueCount == 0 || key.ValueList == NoOffset)
        {
            return [];
        }

        if (!TryGetCell(key.ValueList, sizeof(uint), out var position, out var length))
        {
            Damaged<object>();
            return [];
        }

        var count = Math.Min(key.ValueCount, length / sizeof(uint));
        var offsets = new byte[count * sizeof(uint)];
        if (!_file.TryRead(position, offsets))
        {
            Damaged<object>();
            return [];
        }

        var values = new List<RegistryHiveValue>(count);
        for (var i = 0; i < count; i++)
        {
            if (ReadValue(BinaryPrimitives.ReadUInt32LittleEndian(offsets.AsSpan(i * sizeof(uint)))) is { } value)
            {
                values.Add(value);
            }
        }

        return values;
    }

    /// <summary>Données d'une valeur, tronquées à ce qui est lisible.</summary>
    internal byte[] ReadData(uint size, uint dataOffset)
    {
        if ((size & 0x80000000) != 0)
        {
            var inline = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(inline, dataOffset);
            return inline[..(int)Math.Min(4, size & 0x7FFFFFFF)];
        }

        if (size == 0)
        {
            return [];
        }

        if (!TryGetCell(dataOffset, 1, out var position, out var length))
        {
            return Damaged<byte[]>() ?? [];
        }

        if (size > MaxInlineData && _file.Header.MinorVersion > 3)
        {
            Span<byte> header = stackalloc byte[8];
            if (_file.TryRead(position, header) && header[0] == 'd' && header[1] == 'b')
            {
                return ReadSegments(size, BinaryPrimitives.ReadUInt16LittleEndian(header[2..]), BinaryPrimitives.ReadUInt32LittleEndian(header[4..]));
            }
        }

        var data = new byte[Math.Min(size, (uint)length)];
        if (data.Length != size)
        {
            Damaged<object>();
        }

        return _file.TryRead(position, data) ? data : [];
    }

    private byte[] ReadSegments(uint size, int count, uint listOffset)
    {
        if (size > MaxValueDataSize || size > _file.DataSize
            || !TryGetCell(listOffset, sizeof(uint), out var list, out var listLength))
        {
            return Damaged<byte[]>() ?? [];
        }

        count = Math.Min(count, listLength / sizeof(uint));
        var data = new byte[Math.Min(size, count * (long)MaxInlineData)];
        var written = 0;
        Span<byte> reference = stackalloc byte[4];
        for (var i = 0; i < count && written < data.Length; i++)
        {
            var wanted = Math.Min(MaxInlineData, data.Length - written);
            if (!_file.TryRead(list + (i * sizeof(uint)), reference)
                || !TryGetCell(BinaryPrimitives.ReadUInt32LittleEndian(reference), wanted, out var position, out _)
                || !_file.TryRead(position, data.AsSpan(written, wanted)))
            {
                break;
            }

            written += wanted;
        }

        if (written != size)
        {
            Damaged<object>();
        }

        return written == data.Length ? data : data[..written];
    }

    private RegistryHiveValue? ReadValue(uint offset)
    {
        Span<byte> header = stackalloc byte[ValueHeaderSize];
        if (!TryGetCell(offset, ValueHeaderSize, out var position, out var length)
            || !_file.TryRead(position, header)
            || header[0] != 'v' || header[1] != 'k')
        {
            return Damaged<RegistryHiveValue>();
        }

        var flags = BinaryPrimitives.ReadUInt16LittleEndian(header[16..]);
        if (ReadName(position + ValueHeaderSize, length - ValueHeaderSize, BinaryPrimitives.ReadUInt16LittleEndian(header[2..]), (flags & CompressedValueName) != 0) is not { } name)
        {
            return Damaged<RegistryHiveValue>();
        }

        return new RegistryHiveValue(
            this,
            name.Length == 0 ? null : name,
            BinaryPrimitives.ReadUInt32LittleEndian(header[12..]),
            BinaryPrimitives.ReadUInt32LittleEndian(header[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(header[8..]));
    }

    private (string Kind, IReadOnlyList<(uint Offset, uint? Hash)> Elements)? ReadList(uint offset)
    {
        Span<byte> header = stackalloc byte[4];
        if (!TryGetCell(offset, header.Length, out var position, out var length) || !_file.TryRead(position, header))
        {
            Damaged<object>();
            return null;
        }

        var kind = Encoding.Latin1.GetString(header[..2]);
        var elementSize = kind switch
        {
            "lf" or "lh" => 8,
            "li" or "ri" => 4,
            _ => 0,
        };
        if (elementSize == 0)
        {
            Damaged<object>();
            return null;
        }

        var count = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(header[2..]), (length - header.Length) / elementSize);
        var content = new byte[count * elementSize];
        if (!_file.TryRead(position + header.Length, content))
        {
            Damaged<object>();
            return null;
        }

        var elements = new (uint, uint?)[count];
        for (var i = 0; i < count; i++)
        {
            var element = content.AsSpan(i * elementSize);
            elements[i] = (
                BinaryPrimitives.ReadUInt32LittleEndian(element),
                kind == "lh" ? BinaryPrimitives.ReadUInt32LittleEndian(element[4..]) : null);
        }

        return (kind, elements);
    }

    /// <summary>Nom d'une clé ou d'une valeur ; null s'il dépasse sa cellule.</summary>
    private string? ReadName(long position, int available, int size, bool compressed)
    {
        if (size > available || (!compressed && size % 2 != 0))
        {
            return null;
        }

        Span<byte> bytes = size <= 512 ? stackalloc byte[size] : new byte[size];
        return _file.TryRead(position, bytes) ? (compressed ? Encoding.Latin1 : Encoding.Unicode).GetString(bytes) : null;
    }

    /// <summary>Position et taille utile d'une cellule allouée.</summary>
    private bool TryGetCell(uint offset, int minimum, out long position, out int length)
    {
        position = 0;
        length = 0;
        Span<byte> header = stackalloc byte[4];
        if (offset == NoOffset || offset % 8 != 0 || !_file.TryRead(offset, header))
        {
            return false;
        }

        var size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size >= 0 || size == int.MinValue || offset + (long)-size > _file.DataSize)
        {
            return false;
        }

        position = offset + 4L;
        length = -size - 4;
        return length >= minimum;
    }

    /// <summary>Nombre déclaré, borné par ce que la ruche peut contenir.</summary>
    private int Count(uint declared, int minimumSize) => (int)Math.Min(declared, _file.DataSize / minimumSize);

    private T? Damaged<T>()
        where T : class
    {
        _damagedCells++;
        return null;
    }

    private static DateTimeOffset? ReadFileTime(long value) =>
        value > 0 && value <= DateTimeOffset.MaxValue.ToFileTime() ? DateTimeOffset.FromFileTime(value).ToUniversalTime() : null;
}
