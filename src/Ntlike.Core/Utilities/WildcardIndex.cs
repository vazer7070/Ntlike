namespace Ntlike.Core.Utilities;

/// <summary>
/// Motifs à jokers rangés selon leur début littéral : un nom n'est comparé qu'aux motifs qui peuvent le désigner. La recherche
/// reste rapide pour des milliers de noms et de motifs (paquets d'une image). Mêmes règles que <see cref="Wildcard"/>.
/// </summary>
public sealed class WildcardIndex
{
    private readonly List<string> _patterns = [];
    private readonly List<int> _lengths = [];
    private readonly Dictionary<string, List<int>> _byPrefix = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<int>>.AlternateLookup<ReadOnlySpan<char>> _lookup;

    public WildcardIndex()
    {
        _lookup = _byPrefix.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public int Count => _patterns.Count;

    /// <summary>Ajoute un motif ; son rang est le nombre de motifs déjà présents.</summary>
    public void Add(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var joker = pattern.IndexOfAny(['*', '?']);
        var prefix = joker < 0 ? pattern : pattern[..joker];
        if (!_byPrefix.TryGetValue(prefix, out var ranks))
        {
            _byPrefix[prefix] = ranks = [];
            var position = _lengths.BinarySearch(prefix.Length);
            if (position < 0)
            {
                _lengths.Insert(~position, prefix.Length);
            }
        }

        ranks.Add(_patterns.Count);
        _patterns.Add(pattern);
    }

    /// <summary>Rang du premier motif ajouté qui désigne ce nom, ou -1.</summary>
    public int FirstMatch(string? name)
    {
        if (name is null)
        {
            return -1;
        }

        var first = -1;
        foreach (var length in _lengths)
        {
            if (length > name.Length)
            {
                break;
            }

            if (!_lookup.TryGetValue(name.AsSpan(0, length), out var ranks))
            {
                continue;
            }

            foreach (var rank in ranks)
            {
                if (first >= 0 && rank > first)
                {
                    break;
                }

                if (Wildcard.IsMatch(name, _patterns[rank]))
                {
                    first = rank;
                    break;
                }
            }
        }

        return first;
    }
}
