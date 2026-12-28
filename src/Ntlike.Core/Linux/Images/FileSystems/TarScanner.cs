using System.Globalization;
using System.Text;

namespace Ntlike.Core.Linux.Images.FileSystems;

/// <summary>Entrée d'une archive tar.</summary>
/// <param name="Name">Chemin écrit dans l'archive.</param>
/// <param name="Type">Lettre du format, <c>'0'</c> pour tout fichier.</param>
/// <param name="Size">Taille du fichier, trous compris.</param>
internal sealed record TarItem(string Name, char Type, long Size)
{
    public string LinkName { get; init; } = string.Empty;

    public int Mode { get; init; }

    public int Owner { get; init; }

    public int Group { get; init; }

    public DateTimeOffset Modified { get; init; }

    /// <summary>Position du contenu dans l'archive.</summary>
    public long Offset { get; init; }

    /// <summary>Morceaux présents d'un fichier creux, dans l'ordre ; null si le contenu est entier.</summary>
    public TarPart[]? Parts { get; init; }
}

/// <summary>Morceau d'un fichier creux.</summary>
/// <param name="Start">Position dans le fichier.</param>
/// <param name="Length">Longueur.</param>
/// <param name="Offset">Position dans l'archive.</param>
internal readonly record struct TarPart(long Start, long Length, long Offset);

/// <summary>Parcourt une archive tar du début à la fin : ustar, GNU, pax et leurs fichiers creux.</summary>
/// <remarks>
/// <see cref="System.Formats.Tar.TarReader"/> refuse un fichier creux de GNU tar (<c>tar -S</c>) et rend le contenu brut d'un fichier creux
/// pax, sous le nom <c>GNUSparseFile.n/nom</c>.
/// </remarks>
internal sealed class TarScanner(Stream tar)
{
    private const int Block = 512;

    /// <summary>Un nom long ou des attributs pax tiennent largement dans cette taille.</summary>
    private const int MaxDescription = 64 * 1024 * 1024;

    private readonly byte[] _header = new byte[Block];
    private readonly Dictionary<string, string> _global = new(StringComparer.Ordinal);
    private long _position;
    private long _next;
    private TarItem? _current;

    /// <summary>Entrée suivante, ou null à la fin ; le contenu non lu est passé.</summary>
    /// <exception cref="InvalidDataException">Archive abîmée.</exception>
    /// <exception cref="EndOfStreamException">Archive coupée.</exception>
    public TarItem? Next()
    {
        try
        {
            return _current = Read();
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            throw Damaged(ex);
        }
    }

    /// <summary>Début du contenu de l'entrée courante, une seule fois ; plus court que <paramref name="count"/> si le fichier l'est.</summary>
    public byte[] ReadStart(int count)
    {
        var item = _current ?? throw new InvalidOperationException("Aucune entrée courante.");
        var data = new byte[Math.Min(count, item.Size)];
        foreach (var part in item.Parts ?? [new TarPart(0, item.Size, item.Offset)])
        {
            if (part.Start >= data.Length)
            {
                break;
            }

            SkipTo(part.Offset);
            Fill(data.AsSpan((int)part.Start, (int)Math.Min(part.Length, data.Length - part.Start)));
        }

        return data;
    }

    private static InvalidDataException Damaged(Exception? inner = null) => new("Archive tar abîmée.", inner);

    private TarItem? Read()
    {
        string? longName = null, longLink = null;
        Dictionary<string, string>? pax = null;
        List<(long Start, long Length)>? map = null;
        while (true)
        {
            SkipTo(_next);
            if (!ReadHeader())
            {
                return null;
            }

            var type = (char)_header[156];
            var size = Number(124, 12);
            if (size < 0)
            {
                throw Damaged();
            }

            _next = checked(_position + Padded(size));
            switch (type)
            {
                case 'L':
                    longName = Text(ReadDescription(size));
                    continue;
                case 'K':
                    longLink = Text(ReadDescription(size));
                    continue;
                case 'g':
                    ReadRecords(ReadDescription(size), _global, null);
                    continue;
                case 'x' or 'X':
                    pax = new Dictionary<string, string>(_global, StringComparer.Ordinal);
                    map = [];
                    ReadRecords(ReadDescription(size), pax, map);
                    continue;
                default:
                    return Describe(type, size, longName, longLink, pax ?? _global, map);
            }
        }
    }

    private TarItem Describe(char type, long size, string? longName, string? longLink, Dictionary<string, string> pax, List<(long Start, long Length)>? map)
    {
        // Le préfixe n'existe que dans le format ustar : l'ancien format GNU met autre chose à cette place.
        var prefix = _header.AsSpan(257, 6).SequenceEqual("ustar\0"u8) ? Field(345, 155) : string.Empty;
        var name = pax.GetValueOrDefault("GNU.sparse.name") ?? pax.GetValueOrDefault("path") ?? longName ?? (prefix.Length > 0 ? prefix + "/" + Field(0, 100) : Field(0, 100));
        size = PaxNumber(pax, "size") ?? size;
        if (type is '\0' or '7' or 'S')
        {
            type = type == 'S' ? 'S' : '0';
        }

        if (type == '0' && name.EndsWith('/'))
        {
            type = '5';
        }

        var item = new TarItem(name, type == 'S' ? '0' : type, size)
        {
            LinkName = pax.GetValueOrDefault("linkpath") ?? longLink ?? Field(157, 100),
            Mode = (int)(Number(100, 8) & 0xFFF),
            Owner = unchecked((int)(PaxNumber(pax, "uid") ?? Number(108, 8))),
            Group = unchecked((int)(PaxNumber(pax, "gid") ?? Number(116, 8))),
            Modified = Date(pax),
            Offset = _position,
        };
        if (type is >= '1' and <= '6')
        {
            // Une taille écrite pour un lien ou un dossier n'annonce aucun contenu.
            _next = _position;
            return item with { Size = 0 };
        }

        _next = checked(_position + Padded(size));
        if (type == 'S')
        {
            map = OldMap(out var real);
            var start = _position;
            _next = checked(start + Padded(size));
            return Sparse(item with { Size = real }, map, start, size);
        }

        if (type != '0')
        {
            return item;
        }

        if (pax.ContainsKey("GNU.sparse.major"))
        {
            // Version 1.0 : la carte est au début du contenu, en blocs entiers.
            var start = _position;
            map = StoredMap(start + size);
            return Sparse(item with { Size = PaxNumber(pax, "GNU.sparse.realsize") ?? throw Damaged() }, map, _position, size - (_position - start));
        }

        if (PaxNumber(pax, "GNU.sparse.size") is { } full)
        {
            // Versions 0.0 (une ligne par nombre) et 0.1 (une seule ligne).
            if (pax.GetValueOrDefault("GNU.sparse.map") is { } text)
            {
                var numbers = text.Length == 0 ? [] : text.Split(',').Select(Decimal).ToList();
                map = [.. numbers.Chunk(2).Select(p => p.Length == 2 ? (p[0], p[1]) : throw Damaged())];
            }

            return Sparse(item with { Size = full }, map ?? [], _position, size);
        }

        return item;
    }

    /// <summary>Place chaque morceau dans l'archive, où ils se suivent.</summary>
    private static TarItem Sparse(TarItem item, List<(long Start, long Length)> map, long offset, long stored)
    {
        var parts = new List<TarPart>(map.Count);
        long end = 0, used = 0;
        foreach (var (start, length) in map)
        {
            if (start < end || length < 0 || length > item.Size - start || length > stored - used)
            {
                throw Damaged();
            }

            if (length > 0)
            {
                parts.Add(new TarPart(start, length, offset + used));
            }

            end = start + length;
            used += length;
        }

        return item with { Offset = offset, Parts = [.. parts] };
    }

    /// <summary>Carte de l'ancien format GNU : quatre morceaux dans l'en-tête, les autres dans des blocs qui le suivent.</summary>
    private List<(long Start, long Length)> OldMap(out long real)
    {
        real = Number(483, 12);
        var map = new List<(long Start, long Length)>();
        AddParts(386, 4);
        for (var more = _header[482]; more != 0; more = _header[504])
        {
            Fill(_header);
            AddParts(0, 21);
        }

        return map;

        void AddParts(int at, int count)
        {
            for (var i = 0; i < count && _header[at + (i * 24)] != 0; i++)
            {
                map.Add((Number(at + (i * 24), 12), Number(at + (i * 24) + 12, 12)));
            }
        }
    }

    /// <summary>Carte de la version 1.0 : nombre de morceaux, puis position et longueur de chacun, une ligne par nombre.</summary>
    private List<(long Start, long Length)> StoredMap(long end)
    {
        var map = new List<(long Start, long Length)>();
        var at = Block;
        for (var count = Line(); count > 0; count--)
        {
            map.Add((Line(), Line()));
        }

        return map;

        long Line()
        {
            var text = new StringBuilder();
            while (true)
            {
                if (at == Block)
                {
                    if (_position + Block > end)
                    {
                        throw Damaged();
                    }

                    Fill(_header);
                    at = 0;
                }

                var value = (char)_header[at++];
                if (value == '\n')
                {
                    return Decimal(text.ToString());
                }

                text.Append(value);
                if (text.Length > 20)
                {
                    throw Damaged();
                }
            }
        }
    }

    /// <summary>Lit l'en-tête suivant ; faux à la fin de l'archive.</summary>
    private bool ReadHeader()
    {
        var count = tar.ReadAtLeast(_header, Block, throwOnEndOfStream: false);
        _position += count;
        if (count == 0)
        {
            return false;
        }

        if (count < Block)
        {
            throw ImageSource.Truncated();
        }

        if (_header.AsSpan().IndexOfAnyExcept((byte)0) < 0)
        {
            return false;
        }

        // D'anciens programmes additionnent des octets signés.
        long sum = 0, signed = 0;
        for (var i = 0; i < Block; i++)
        {
            var value = i is >= 148 and < 156 ? (byte)' ' : _header[i];
            sum += value;
            signed += (sbyte)value;
        }

        return Number(148, 8) is var expected && (expected == sum || expected == signed) ? true : throw Damaged();
    }

    private byte[] ReadDescription(long size)
    {
        if (size > MaxDescription)
        {
            throw Damaged();
        }

        var data = new byte[size];
        Fill(data);
        return data;
    }

    /// <summary>Attributs pax : « longueur clé=valeur », une valeur pouvant contenir des sauts de ligne.</summary>
    private static void ReadRecords(ReadOnlySpan<byte> data, Dictionary<string, string> values, List<(long Start, long Length)>? map)
    {
        long? start = null;
        while (data.Length > 0 && data[0] != 0)
        {
            var space = data.IndexOf((byte)' ');
            var length = space > 0 ? int.Parse(data[..space], NumberStyles.None, CultureInfo.InvariantCulture) : 0;
            if (length <= space + 1 || length > data.Length || data[length - 1] != '\n')
            {
                throw Damaged();
            }

            var record = data[(space + 1)..(length - 1)];
            var equal = record.IndexOf((byte)'=');
            if (equal < 0)
            {
                throw Damaged();
            }

            data = data[length..];
            var key = Encoding.UTF8.GetString(record[..equal]);
            if (key.StartsWith("SCHILY.xattr.", StringComparison.Ordinal) || key.StartsWith("LIBARCHIVE.xattr.", StringComparison.Ordinal))
            {
                continue;
            }

            var value = Encoding.UTF8.GetString(record[(equal + 1)..]);
            if (value.Length == 0)
            {
                // Une valeur vide rend sa valeur à l'en-tête.
                values.Remove(key);
                continue;
            }

            values[key] = value;
            if (map is not null && key == "GNU.sparse.offset")
            {
                start = Decimal(value);
            }
            else if (map is not null && key == "GNU.sparse.numbytes")
            {
                map.Add((start ?? throw Damaged(), Decimal(value)));
                start = null;
            }
        }
    }

    private DateTimeOffset Date(Dictionary<string, string> pax)
    {
        var seconds = pax.GetValueOrDefault("mtime") is { } text ? decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) : Number(136, 12);
        return DateTimeOffset.UnixEpoch.AddTicks((long)(Math.Clamp(seconds, -62_135_596_800m, 253_402_300_799m) * TimeSpan.TicksPerSecond));
    }

    private static long? PaxNumber(Dictionary<string, string> pax, string key) => pax.TryGetValue(key, out var text) ? Decimal(text) : null;

    private static long Decimal(string text) => long.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>Nombre d'un en-tête : octal, ou binaire si le premier bit est mis.</summary>
    private long Number(int at, int length)
    {
        var field = _header.AsSpan(at, length);
        long value = 0;
        if ((field[0] & 0x80) != 0)
        {
            value = field[0] == 0xFF ? -1 : field[0] & 0x7F;
            foreach (var part in field[1..])
            {
                value = checked((value * 256) + part);
            }

            return value;
        }

        foreach (var part in field.Trim(" \0"u8))
        {
            // Certains programmes laissent autre chose après la fin du nombre.
            if (part is 0 or (byte)' ')
            {
                break;
            }

            value = part is >= (byte)'0' and <= (byte)'7' ? checked((value * 8) + part - '0') : throw Damaged();
        }

        return value;
    }

    private string Field(int at, int length) => Text(_header.AsSpan(at, length));

    private static string Text(ReadOnlySpan<byte> data) => Encoding.UTF8.GetString(data.IndexOf((byte)0) is >= 0 and var end ? data[..end] : data);

    private static long Padded(long size) => checked(size + Block - 1) / Block * Block;

    private void SkipTo(long position)
    {
        if (position == _position)
        {
            return;
        }

        if (tar.CanSeek)
        {
            // Le remplissage du dernier bloc peut manquer.
            if (position > tar.Length + Block)
            {
                throw ImageSource.Truncated();
            }

            tar.Position += position - _position;
            _position = position;
            return;
        }

        var buffer = _header;
        while (_position < position)
        {
            var count = tar.Read(buffer.AsSpan(0, (int)Math.Min(buffer.Length, position - _position)));
            if (count == 0)
            {
                throw ImageSource.Truncated();
            }

            _position += count;
        }
    }

    private void Fill(Span<byte> buffer)
    {
        var count = tar.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        _position += count;
        if (count < buffer.Length)
        {
            throw ImageSource.Truncated();
        }
    }
}
