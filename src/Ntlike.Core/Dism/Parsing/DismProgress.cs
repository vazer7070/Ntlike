using System.Globalization;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Dism.Parsing;

/// <summary>
/// Barres de progression de dism.exe, ex. <c>[==========================100.0%==========================]</c>,
/// redessinées avec un retour chariot seul. Le texte qui suit la barre sur la même ligne physique
/// (ex. « The restore operation completed successfully. ») est renvoyé séparément.
/// </summary>
public static partial class DismProgress
{
    /// <summary>
    /// Lit un pourcentage (0–100) dans une ligne de progression. Le séparateur décimal peut être un point ou une virgule ;
    /// les espaces superflus et l'absence du crochet fermant (sortie tronquée) sont tolérés.
    /// </summary>
    /// <param name="line">Ligne (ou segment entre deux retours chariot).</param>
    /// <param name="percent">Pourcentage borné à 0–100.</param>
    /// <param name="tail">Texte après la barre (vide si aucun).</param>
    public static bool TryParse(string? line, out double percent, out string tail)
    {
        percent = 0;
        tail = string.Empty;
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var match = ProgressRegex().Match(line.Trim());
        if (!match.Success)
        {
            return false;
        }

        var number = match.Groups["pct"].Value.Replace(',', '.');
        if (!double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        percent = Math.Clamp(value, 0, 100);
        tail = match.Groups["tail"].Value.Trim();
        return true;
    }

    /// <summary>Indique si la ligne est une barre de progression de DISM.</summary>
    public static bool IsProgressLine(string? line) => TryParse(line, out _, out _);

    [GeneratedRegex(@"^\[[=\-\s]*?(?<pct>\d{1,3}(?:[.,]\d+)?)\s*%[=\-\s]*(?:\]|$)(?<tail>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex ProgressRegex();
}
