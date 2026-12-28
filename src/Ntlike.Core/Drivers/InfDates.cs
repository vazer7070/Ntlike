using System.Globalization;

namespace Ntlike.Core.Drivers;

/// <summary>Dates et versions de <c>DriverVer</c>.</summary>
public static class InfDates
{
    private static readonly string[] Formats = ["MM/dd/yyyy", "M/d/yyyy", "MM-dd-yyyy", "M-d-yyyy", "yyyy-MM-dd", "yyyy/MM/dd"];

    /// <summary>Date d'un fichier INF (mois, jour, année) ; null si elle est illisible.</summary>
    public static DateOnly? Parse(string? text) =>
        DateOnly.TryParseExact(text?.Trim(), Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    /// <summary>Compare deux versions de un à quatre nombres ; une version absente est la plus ancienne.</summary>
    public static int CompareVersions(string? left, string? right)
    {
        static IReadOnlyList<long> Parts(string? text) =>
            [.. (text ?? string.Empty).Split('.').Take(4).Select(p => long.TryParse(p.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)];
        var a = Parts(left);
        var b = Parts(right);
        for (var i = 0; i < 4; i++)
        {
            var order = (i < a.Count ? a[i] : 0).CompareTo(i < b.Count ? b[i] : 0);
            if (order != 0)
            {
                return order;
            }
        }

        return 0;
    }
}
