using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Packages.Databases;

/// <summary>Lecture de tables SQLite 3 : bases de rpm et de dnf. Le journal « -wal », jamais fusionné dans une image, est pris en compte.</summary>
internal sealed partial class SqliteFile
{
    [GeneratedRegex(@"/\*.*?\*/|--[^\n]*", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Comment();

    /// <summary>Profondeur maximale d'un arbre ; au-delà, le fichier est abîmé.</summary>
    private const int MaximumDepth = 20;

    private readonly byte[] _file;
    private readonly byte[]? _journal;
    private readonly Dictionary<int, int> _journalPages = [];
    private readonly int _pageSize;
    private readonly int _usable;
    private readonly Encoding _encoding;

    /// <param name="file">Contenu de la base.</param>
    /// <param name="journal">Contenu du fichier <c>-wal</c>, ou null.</param>
    /// <exception cref="InvalidDataException">Ce n'est pas une base SQLite 3.</exception>
    public SqliteFile(byte[] file, byte[]? journal = null)
    {
        if (file.Length < 100 || !file.AsSpan(0, 16).SequenceEqual("SQLite format 3\0"u8))
        {
            throw new InvalidDataException("Base SQLite illisible.");
        }

        _file = file;
        _pageSize = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(16)) is var size && size == 1 ? 65536 : size;
        if (_pageSize < 512)
        {
            throw new InvalidDataException("Base SQLite illisible.");
        }

        if (journal is { Length: > 32 } && ReadJournal(journal))
        {
            _journal = journal;
        }

        var header = Page(1);
        _usable = _pageSize - header[20];
        _encoding = BinaryPrimitives.ReadInt32BigEndian(header[56..]) switch { 2 => Encoding.Unicode, 3 => Encoding.BigEndianUnicode, _ => Encoding.UTF8 };
    }

    /// <summary>Lignes d'une table : valeurs par nom de colonne (<see cref="long"/>, <see cref="string"/>, <see cref="T:byte[]"/>, <see cref="double"/> ou null) ; vide si elle n'existe pas.</summary>
    public IEnumerable<IReadOnlyDictionary<string, object?>> Rows(string table)
    {
        foreach (var (_, schema) in Records(1, 0))
        {
            if (schema.Count >= 5 && schema[0] as string == "table" && string.Equals(schema[1] as string, table, StringComparison.OrdinalIgnoreCase) && schema[3] is long root)
            {
                var (names, key) = Columns(schema[4] as string ?? string.Empty);
                foreach (var (id, values) in Records((int)root, 0))
                {
                    var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    for (var i = 0; i < names.Count; i++)
                    {
                        row[names[i]] = i == key ? id : i < values.Count ? values[i] : null;
                    }

                    yield return row;
                }

                yield break;
            }
        }
    }

    /// <summary>Pages validées du journal : la dernière écriture de chaque page avant la dernière fin de transaction.</summary>
    private bool ReadJournal(byte[] journal)
    {
        if (BinaryPrimitives.ReadUInt32BigEndian(journal) is not (0x377f0682 or 0x377f0683) || BinaryPrimitives.ReadInt32BigEndian(journal.AsSpan(8)) != _pageSize)
        {
            return false;
        }

        var salt = journal.AsSpan(16, 8);
        var pending = new Dictionary<int, int>();
        for (var frame = 32; frame + 24 + _pageSize <= journal.Length; frame += 24 + _pageSize)
        {
            var header = journal.AsSpan(frame, 24);
            if (!header.Slice(8, 8).SequenceEqual(salt))
            {
                break;
            }

            pending[BinaryPrimitives.ReadInt32BigEndian(header)] = frame + 24;
            if (BinaryPrimitives.ReadInt32BigEndian(header[4..]) != 0)
            {
                foreach (var (page, position) in pending)
                {
                    _journalPages[page] = position;
                }

                pending.Clear();
            }
        }

        return true;
    }

    private ReadOnlySpan<byte> Page(int number)
    {
        if (_journal is not null && _journalPages.TryGetValue(number, out var position))
        {
            return _journal.AsSpan(position, _pageSize);
        }

        var start = (number - 1L) * _pageSize;
        return number > 0 && start + _pageSize <= _file.Length ? _file.AsSpan((int)start, _pageSize) : throw new InvalidDataException("Base SQLite abîmée.");
    }

    /// <summary>Enregistrements d'un arbre de table, dans l'ordre des identifiants.</summary>
    private IEnumerable<(long Id, List<object?> Values)> Records(int root, int depth)
    {
        if (depth > MaximumDepth)
        {
            throw new InvalidDataException("Base SQLite abîmée.");
        }

        var (children, cells) = ReadNode(root);
        foreach (var cell in cells)
        {
            yield return cell;
        }

        foreach (var child in children)
        {
            foreach (var cell in Records(child, depth + 1))
            {
                yield return cell;
            }
        }
    }

    private (List<int> Children, List<(long, List<object?>)> Cells) ReadNode(int number)
    {
        var page = Page(number);
        var start = number == 1 ? 100 : 0;
        var kind = page[start];
        var count = BinaryPrimitives.ReadUInt16BigEndian(page[(start + 3)..]);
        var children = new List<int>();
        var cells = new List<(long, List<object?>)>();
        var pointers = start + (kind == 5 ? 12 : 8);
        for (var i = 0; i < count; i++)
        {
            var position = BinaryPrimitives.ReadUInt16BigEndian(page[(pointers + (2 * i))..]);
            if (kind == 5)
            {
                children.Add(BinaryPrimitives.ReadInt32BigEndian(page[position..]));
            }
            else if (kind == 13)
            {
                var length = Varint(page, ref position);
                var id = Varint(page, ref position);
                cells.Add((id, Record(Payload(page, position, length))));
            }
            else
            {
                throw new InvalidDataException("Base SQLite abîmée.");
            }
        }

        if (kind == 5)
        {
            children.Add(BinaryPrimitives.ReadInt32BigEndian(page[(start + 8)..]));
        }

        return (children, cells);
    }

    /// <summary>Contenu d'une cellule, avec ses pages de débordement.</summary>
    private byte[] Payload(ReadOnlySpan<byte> page, int position, long length)
    {
        if (length < 0 || length > _file.Length + (_journal?.Length ?? 0L))
        {
            throw new InvalidDataException("Base SQLite abîmée.");
        }

        var maximum = _usable - 35;
        if (length <= maximum)
        {
            return page.Slice(position, (int)length).ToArray();
        }

        var minimum = ((_usable - 12) * 32 / 255) - 23;
        var local = minimum + (int)((length - minimum) % (_usable - 4));
        local = local <= maximum ? local : minimum;
        var payload = new byte[length];
        page.Slice(position, local).CopyTo(payload);
        var next = BinaryPrimitives.ReadInt32BigEndian(page[(position + local)..]);
        for (var done = local; done < payload.Length;)
        {
            var overflow = Page(next);
            var part = Math.Min(payload.Length - done, _usable - 4);
            overflow.Slice(4, part).CopyTo(payload.AsSpan(done));
            done += part;
            next = BinaryPrimitives.ReadInt32BigEndian(overflow);
        }

        return payload;
    }

    private List<object?> Record(ReadOnlySpan<byte> payload)
    {
        var values = new List<object?>();
        ushort at = 0;
        var end = Varint(payload, ref at);
        var data = (int)end;
        while (at < end)
        {
            var type = Varint(payload, ref at);
            var size = type switch { <= 4 => (int)type, 5 => 6, 6 or 7 => 8, 8 or 9 => 0, _ => (int)((type - 12) / 2) };
            var bytes = payload.Slice(data, size);
            data += size;
            values.Add(type switch
            {
                0 => null,
                <= 6 => Integer(bytes),
                7 => BinaryPrimitives.ReadDoubleBigEndian(bytes),
                8 => 0L,
                9 => 1L,
                _ => type % 2 == 0 ? bytes.ToArray() : _encoding.GetString(bytes),
            });
        }

        return values;
    }

    private static long Integer(ReadOnlySpan<byte> bytes)
    {
        long value = (sbyte)bytes[0];
        foreach (var b in bytes[1..])
        {
            value = (value << 8) | b;
        }

        return value;
    }

    private static long Varint(ReadOnlySpan<byte> bytes, ref ushort position)
    {
        long value = 0;
        for (var i = 0; i < 8; i++)
        {
            var b = bytes[position++];
            value = (value << 7) | (uint)(b & 0x7f);
            if (b < 0x80)
            {
                return value;
            }
        }

        return (value << 8) | bytes[position++];
    }

    /// <summary>Colonnes d'un « CREATE TABLE », et la place de celle qui répète l'identifiant (« INTEGER PRIMARY KEY »), ou -1.</summary>
    private static (List<string> Names, int Key) Columns(string sql)
    {
        var names = new List<string>();
        var key = -1;
        var depth = 0;
        var definition = new StringBuilder();
        foreach (var c in Comment().Replace(sql, " "))
        {
            if (c == '(' && depth++ == 0)
            {
                continue;
            }

            if ((c == ')' && --depth == 0) || (c == ',' && depth == 1))
            {
                var words = definition.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                definition.Clear();
                if (words.Length > 0 && words[0].ToUpperInvariant() is not ("PRIMARY" or "UNIQUE" or "FOREIGN" or "CHECK" or "CONSTRAINT"))
                {
                    if (string.Join(' ', words.Skip(1).Take(3)).Equals("INTEGER PRIMARY KEY", StringComparison.OrdinalIgnoreCase))
                    {
                        key = names.Count;
                    }

                    names.Add(words[0].Trim('"', '`', '[', ']'));
                }

                if (depth == 0)
                {
                    break;
                }
            }
            else if (depth > 0)
            {
                definition.Append(c);
            }
        }

        return (names, key);
    }
}
