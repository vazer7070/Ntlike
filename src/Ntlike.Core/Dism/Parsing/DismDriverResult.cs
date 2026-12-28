using System.Globalization;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Dism.Parsing;

/// <summary>Sort d'un pilote dans <c>/Add-Driver</c>, une ligne par .inf.</summary>
/// <param name="Path">Chemin du .inf.</param>
/// <param name="Position">Rang, à partir de 1.</param>
/// <param name="Count">Nombre de pilotes de la commande.</param>
/// <param name="IsAdded">Le pilote est dans l'image.</param>
/// <param name="Message">Message de DISM.</param>
public sealed partial record DismDriverResult(string Path, int Position, int Count, bool IsAdded, string Message)
{
    /// <summary>
    /// Lit <c>Installing 2 of 3 - D:\x\y.inf: The driver package was successfully installed.</c> ou <c>…: Error - An error occurred.</c> ; null pour une autre ligne.
    /// </summary>
    public static DismDriverResult? TryParse(string? line) =>
        line is not null && Installing().Match(line.Trim()) is { Success: true } match
            ? new DismDriverResult(
                match.Groups[3].Value,
                int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                match.Groups[4].Value.Contains("successfully", StringComparison.OrdinalIgnoreCase),
                match.Groups[4].Value.Trim())
            : null;

    [GeneratedRegex(@"^Installing (\d{1,6}) of (\d{1,6}) - (.+?\.inf)\s*:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Installing();
}
