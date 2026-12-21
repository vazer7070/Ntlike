using System.Globalization;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Execution;

/// <summary>
/// Analyse minimale de la sortie de dism.exe pendant l'exécution : barres de progression
/// (<c>[=====       42.0%        ]</c>) et ligne <c>Error: 0x800f081f</c>. Les analyseurs complets des listes DISM
/// appartiennent au module Image (DISM).
/// </summary>
internal static partial class DismOutput
{
    /// <summary>Pourcentage d'une ligne de progression DISM, ou null si la ligne n'en est pas une.</summary>
    public static double? TryParseProgress(string line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return null;
        }

        var match = ProgressLine().Match(line);
        if (!match.Success)
        {
            return null;
        }

        var text = match.Groups["value"].Value.Replace(',', '.');
        return double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            ? Math.Clamp(value, 0, 100)
            : null;
    }

    /// <summary>Code d'erreur d'une ligne <c>Error: 0x…</c> (ou <c>Erreur : …</c>), ou null.</summary>
    public static string? TryParseErrorCode(string line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return null;
        }

        var match = ErrorLine().Match(line);
        return match.Success ? match.Groups["code"].Value : null;
    }

    [GeneratedRegex(@"^\s*\[[=\s]*(?<value>\d{1,3}(?:[.,]\d+)?)\s*%[=\s]*\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ProgressLine();

    [GeneratedRegex(@"^\s*(?:Error|Erreur)\s*:\s*(?<code>0x[0-9a-fA-F]{1,8}|-?\d+)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ErrorLine();
}
