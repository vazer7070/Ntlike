using System.Buffers.Binary;
using System.Text;

namespace Ntlike.Core.Inventory;

/// <summary>
/// Chaînes d'un fichier PE (.dll, .exe, .sys, .mui) : ressources <c>RT_STRING</c>, lues sans charger le fichier. Tout écart au
/// format donne une chaîne absente.
/// </summary>
internal sealed class PeStringTable : IDisposable
{
    private const int StringType = 6;
    private const int StringsPerBlock = 16;
    private const uint SubDirectory = 0x80000000;
    private const int MaxEntries = 8192;
    private const int MaxBlockSize = 2 * 1024 * 1024;
    private const int English = 0x0409;

    private readonly FileStream _stream;
    private readonly uint _resources;
    private readonly uint _resourcesAddress;
    private readonly uint _resourcesSize;
    private readonly Dictionary<uint, uint> _blocks = new();
    private readonly Dictionary<uint, string?[]> _strings = new();

    private PeStringTable(FileStream stream, int language)
    {
        _stream = stream;
        if (FindResources() is not { } section)
        {
            return;
        }

        (_resources, _resourcesAddress, _resourcesSize) = section;
        if (ReadDirectory(0) is not { } types || !types.TryGetValue(StringType, out var strings) || (strings & SubDirectory) == 0)
        {
            return;
        }

        foreach (var (block, languages) in ReadDirectory(strings & ~SubDirectory) ?? [])
        {
            if ((languages & SubDirectory) != 0 && ReadDirectory(languages & ~SubDirectory) is { Count: > 0 } choices)
            {
                var chosen = new[] { language, 0, English }.Where(l => choices.ContainsKey((uint)l)).Select(l => (uint)l).FirstOrDefault(choices.Keys.First());
                _blocks[block] = choices[chosen];
            }
        }
    }

    /// <summary>Ouvre les chaînes d'un fichier ; null s'il est illisible.</summary>
    /// <param name="path">Fichier PE.</param>
    /// <param name="language">Langue préférée (LCID) si le fichier en contient plusieurs.</param>
    public static PeStringTable? TryOpen(string path, int language)
    {
        FileStream? stream = null;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 16 * 1024);
            return new PeStringTable(stream, language);
        }
        catch (Exception ex) when (ImageFileTree.IsAccessFailure(ex))
        {
            stream?.Dispose();
            return null;
        }
    }

    /// <summary>Chaîne d'identifiant donné ; null si elle est absente ou vide.</summary>
    public string? Find(int id)
    {
        if (id is < 0 or > ushort.MaxValue)
        {
            return null;
        }

        var block = (uint)(id / StringsPerBlock) + 1;
        if (!_strings.TryGetValue(block, out var strings))
        {
            strings = _strings[block] = ReadBlock(block);
        }

        return strings[id % StringsPerBlock];
    }

    public void Dispose() => _stream.Dispose();

    private (uint Position, uint Address, uint Size)? FindResources()
    {
        Span<byte> dos = stackalloc byte[64];
        if (!TryRead(0, dos) || dos[0] != 'M' || dos[1] != 'Z')
        {
            return null;
        }

        long header = BinaryPrimitives.ReadUInt32LittleEndian(dos[60..]);
        Span<byte> file = stackalloc byte[24];
        if (!TryRead(header, file) || BinaryPrimitives.ReadUInt32LittleEndian(file) != 0x00004550)
        {
            return null;
        }

        int sections = BinaryPrimitives.ReadUInt16LittleEndian(file[6..]);
        int optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(file[20..]);
        var optional = new byte[optionalSize];
        if (optionalSize < 2 || !TryRead(header + file.Length, optional))
        {
            return null;
        }

        // Répertoire de données n° 2 (ressources) : après 96 octets en PE32, 112 en PE32+.
        var directory = (BinaryPrimitives.ReadUInt16LittleEndian(optional) == 0x20B ? 112 : 96) + 16;
        if (optional.Length < directory + 8)
        {
            return null;
        }

        var address = BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(directory));
        var size = BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(directory + 4));
        Span<byte> section = stackalloc byte[40];
        for (var i = 0; i < sections && address != 0; i++)
        {
            if (!TryRead(header + file.Length + optionalSize + (i * 40L), section))
            {
                return null;
            }

            var start = BinaryPrimitives.ReadUInt32LittleEndian(section[12..]);
            var rawSize = BinaryPrimitives.ReadUInt32LittleEndian(section[16..]);
            var raw = BinaryPrimitives.ReadUInt32LittleEndian(section[20..]);
            if (address >= start && address - start < rawSize)
            {
                return (raw + (address - start), address, Math.Min(size, rawSize - (address - start)));
            }
        }

        return null;
    }

    /// <summary>Entrées numérotées d'un répertoire de ressources (celles qui portent un nom sont ignorées).</summary>
    private Dictionary<uint, uint>? ReadDirectory(uint offset)
    {
        Span<byte> header = stackalloc byte[16];
        if (!TryReadResource(offset, header))
        {
            return null;
        }

        var named = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
        if (count > MaxEntries)
        {
            return null;
        }

        var content = new byte[count * 8];
        if (!TryReadResource(offset + 16 + (named * 8u), content))
        {
            return null;
        }

        var entries = new Dictionary<uint, uint>(count);
        for (var i = 0; i < count; i++)
        {
            entries.TryAdd(BinaryPrimitives.ReadUInt32LittleEndian(content.AsSpan(i * 8)), BinaryPrimitives.ReadUInt32LittleEndian(content.AsSpan((i * 8) + 4)));
        }

        return entries;
    }

    private string?[] ReadBlock(uint block)
    {
        var strings = new string?[StringsPerBlock];
        Span<byte> entry = stackalloc byte[16];
        if (!_blocks.TryGetValue(block, out var offset) || (offset & SubDirectory) != 0 || !TryReadResource(offset, entry))
        {
            return strings;
        }

        var address = BinaryPrimitives.ReadUInt32LittleEndian(entry);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
        if (address < _resourcesAddress || size > MaxBlockSize)
        {
            return strings;
        }

        var content = new byte[size];
        if (!TryRead(_resources + (long)(address - _resourcesAddress), content))
        {
            return strings;
        }

        var position = 0;
        for (var i = 0; i < StringsPerBlock && position + 2 <= content.Length; i++)
        {
            var bytes = BinaryPrimitives.ReadUInt16LittleEndian(content.AsSpan(position)) * 2;
            position += 2;
            if (position + bytes > content.Length)
            {
                break;
            }

            if (bytes > 0)
            {
                strings[i] = Encoding.Unicode.GetString(content, position, bytes).TrimEnd('\0');
            }

            position += bytes;
        }

        return strings;
    }

    private bool TryReadResource(uint offset, Span<byte> buffer) =>
        offset + (long)buffer.Length <= _resourcesSize && TryRead(_resources + (long)offset, buffer);

    private bool TryRead(long position, Span<byte> buffer)
    {
        if (position < 0 || position + buffer.Length > _stream.Length)
        {
            return false;
        }

        _stream.Position = position;
        _stream.ReadExactly(buffer);
        return true;
    }
}
