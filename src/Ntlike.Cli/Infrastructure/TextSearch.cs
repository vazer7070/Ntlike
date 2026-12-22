using System.Globalization;
using System.Text;

namespace Ntlike.Cli;

/// <summary>Recherche tolérante : casse et accents ignorés (« telemetrie » trouve « Télémétrie »).</summary>
internal static class TextSearch
{
    /// <summary>Forme comparable : minuscules, sans accents ni apostrophes typographiques, espaces simples.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (sb.Length > 0 && sb[^1] != ' ')
                {
                    sb.Append(' ');
                }

                continue;
            }

            sb.Append(c is '\u2019' or '\u2018' ? '\'' : char.ToLowerInvariant(c));
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Vrai si chaque mot de <paramref name="query"/> apparaît dans l'un des textes.</summary>
    public static bool Matches(string? query, IEnumerable<string?> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var words = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return true;
        }

        var normalized = texts.Select(Normalize).Where(t => t.Length > 0).ToList();
        return words.All(w => normalized.Exists(t => t.Contains(w, StringComparison.Ordinal)));
    }
}
