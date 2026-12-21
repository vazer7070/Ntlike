namespace Ntlike.Core.Utilities;

/// <summary>
/// Correspondance de motifs à jokers (<c>*</c> = zéro ou plusieurs caractères, <c>?</c> = un caractère),
/// insensible à la casse. Utilisée par les presets pour désigner des composants indépendamment des versions
/// (ex. <c>Microsoft.BingWeather*</c>, <c>App.StepsRecorder~~~~*</c>).
/// </summary>
public static class Wildcard
{
    public static bool HasWildcards(string pattern) => pattern.IndexOfAny(['*', '?']) >= 0;

    public static bool IsMatch(string? input, string? pattern)
    {
        if (input is null || pattern is null)
        {
            return false;
        }

        return Match(input.AsSpan(), pattern.AsSpan());
    }

    public static bool IsMatchAny(string? input, IEnumerable<string> patterns) =>
        input is not null && patterns.Any(p => IsMatch(input, p));

    private static bool Match(ReadOnlySpan<char> input, ReadOnlySpan<char> pattern)
    {
        int i = 0, p = 0, starP = -1, starI = 0;
        while (i < input.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || CharEquals(pattern[p], input[i])))
            {
                i++;
                p++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                starP = p++;
                starI = i;
            }
            else if (starP >= 0)
            {
                p = starP + 1;
                i = ++starI;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }

    private static bool CharEquals(char a, char b) =>
        a == b || char.ToUpperInvariant(a) == char.ToUpperInvariant(b);
}
