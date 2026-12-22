using System.Globalization;

namespace Ntlike.App.ViewModels.PostSetup;

/// <summary>Liste de codes de sortie dans un champ de texte.</summary>
internal static class ExitCodes
{
    public static string Format(IEnumerable<int>? codes) => string.Join(", ", codes ?? []);

    /// <summary>Codes décimaux ou hexadécimaux (<c>0x80070642</c>), séparés par des virgules, des points-virgules ou des espaces.</summary>
    public static Func<string, string?> Set(Action<List<int>> set) => text =>
    {
        var codes = new List<int>();
        foreach (var part in text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && uint.TryParse(part.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hexadecimal))
            {
                codes.Add(unchecked((int)hexadecimal));
            }
            else if (long.TryParse(part, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number is >= int.MinValue and <= uint.MaxValue)
            {
                codes.Add(unchecked((int)number));
            }
            else
            {
                return $"Code illisible : {part}";
            }
        }

        set(codes.Distinct().ToList());
        return null;
    };
}
