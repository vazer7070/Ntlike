namespace Ntlike.Core.Components;

/// <summary>
/// Intersection de deux motifs à jokers (<c>*</c> = zéro ou plusieurs caractères, <c>?</c> = un caractère), insensible à la
/// casse comme <see cref="Utilities.Wildcard"/> : indique s'il existe au moins une chaîne reconnue par les deux motifs.
/// </summary>
public static class PatternOverlap
{
    /// <summary>Vrai s'il existe une chaîne reconnue à la fois par <paramref name="first"/> et par <paramref name="second"/>.</summary>
    /// <remarks>Programmation dynamique en O(|a|·|b|) ; un motif sans joker est un cas particulier (égalité ou correspondance).</remarks>
    public static bool Intersects(string first, string second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        if (first.AsSpan().IndexOfAny('*', '?') < 0 && second.AsSpan().IndexOfAny('*', '?') < 0)
        {
            // Cas courant des chemins : les pages refont ce calcul à chaque choix.
            return first.Equals(second, StringComparison.OrdinalIgnoreCase);
        }

        var a = first.AsSpan();
        var b = second.AsSpan();
        var n = a.Length;
        var m = b.Length;

        // reach[i, j] : il existe une chaîne reconnue à la fois par a[i..] et b[j..].
        var reach = new bool[n + 1, m + 1];
        for (var i = n; i >= 0; i--)
        {
            for (var j = m; j >= 0; j--)
            {
                if (i == n && j == m)
                {
                    reach[i, j] = true;
                    continue;
                }

                var result = false;
                if (i < n && a[i] == '*')
                {
                    // Le joker de a reconnaît la chaîne vide, ou absorbe le caractère (ou le joker) de b.
                    result = reach[i + 1, j] || (j < m && reach[i, j + 1]);
                }

                if (!result && j < m && b[j] == '*')
                {
                    result = reach[i, j + 1] || (i < n && reach[i + 1, j]);
                }

                if (!result && i < n && j < m && a[i] != '*' && b[j] != '*' && Compatible(a[i], b[j]))
                {
                    result = reach[i + 1, j + 1];
                }

                reach[i, j] = result;
            }
        }

        return reach[0, 0];
    }

    /// <summary>Vrai si <paramref name="outer"/> désigne tout ce que désigne <paramref name="inner"/> ; faux dans le doute.</summary>
    public static bool Covers(string outer, string inner) =>
        Utilities.Wildcard.IsMatch(inner, outer) && !(inner.Contains('*') && !outer.Contains('*'));

    /// <summary>Partie fixe d'un motif : les caractères situés avant le premier joker.</summary>
    public static string LiteralPrefix(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var index = pattern.IndexOfAny(['*', '?']);
        return index < 0 ? pattern : pattern[..index];
    }

    private static bool Compatible(char x, char y) =>
        x == '?' || y == '?' || x == y || char.ToUpperInvariant(x) == char.ToUpperInvariant(y);
}
