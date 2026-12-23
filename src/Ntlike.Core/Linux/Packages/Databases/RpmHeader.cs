using System.Buffers.Binary;
using System.Text;

namespace Ntlike.Core.Linux.Packages.Databases;

/// <summary>En-tête d'un paquet rpm, comme la base le garde : étiquettes et valeurs.</summary>
internal sealed class RpmHeader
{
    /// <summary>Au-delà, l'en-tête est abîmé.</summary>
    private const int MaximumTags = 65536;

    private readonly ReadOnlyMemory<byte> _data;
    private readonly Dictionary<int, (int Type, int Offset, int Count)> _tags = [];

    /// <exception cref="InvalidDataException">En-tête abîmé.</exception>
    public RpmHeader(ReadOnlyMemory<byte> blob)
    {
        var span = blob.Span;
        var tags = span.Length < 8 ? -1 : BinaryPrimitives.ReadInt32BigEndian(span);
        if (tags is < 0 or > MaximumTags || 8 + (16 * tags) > span.Length)
        {
            throw new InvalidDataException("Base de rpm abîmée.");
        }

        for (var i = 0; i < tags; i++)
        {
            var entry = span.Slice(8 + (16 * i), 16);
            _tags[BinaryPrimitives.ReadInt32BigEndian(entry)] =
                (BinaryPrimitives.ReadInt32BigEndian(entry[4..]), BinaryPrimitives.ReadInt32BigEndian(entry[8..]), BinaryPrimitives.ReadInt32BigEndian(entry[12..]));
        }

        _data = blob[(8 + (16 * tags))..];
    }

    /// <summary>Première valeur d'une étiquette de texte ; vide si elle manque.</summary>
    public string Text(int tag) => Texts(tag) is [var first, ..] ? first : string.Empty;

    /// <summary>Valeurs d'une étiquette de texte.</summary>
    public IReadOnlyList<string> Texts(int tag)
    {
        // 6 : chaîne ; 8 : tableau de chaînes ; 9 : chaîne traduite.
        if (!_tags.TryGetValue(tag, out var entry) || entry.Type is not (6 or 8 or 9) || entry.Offset < 0 || entry.Offset > _data.Length)
        {
            return [];
        }

        var texts = new List<string>();
        var rest = _data.Span[entry.Offset..];
        for (var i = 0; i < entry.Count && rest.IndexOf((byte)0) is var end and >= 0; i++)
        {
            texts.Add(Encoding.UTF8.GetString(rest[..end]));
            rest = rest[(end + 1)..];
        }

        return texts;
    }

    /// <summary>Valeurs d'une étiquette numérique (32 ou 64 bits).</summary>
    public IReadOnlyList<long> Numbers(int tag)
    {
        if (!_tags.TryGetValue(tag, out var entry) || entry.Type is not (4 or 5))
        {
            return [];
        }

        var size = entry.Type == 4 ? 4 : 8;
        if (entry.Offset < 0 || entry.Count < 0 || entry.Offset + ((long)entry.Count * size) > _data.Length)
        {
            return [];
        }

        var numbers = new long[entry.Count];
        for (var i = 0; i < numbers.Length; i++)
        {
            var bytes = _data.Span[(entry.Offset + (i * size))..];
            numbers[i] = size == 4 ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadInt64BigEndian(bytes);
        }

        return numbers;
    }
}
