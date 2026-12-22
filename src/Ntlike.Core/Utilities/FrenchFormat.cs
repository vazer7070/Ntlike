using System.Globalization;

namespace Ntlike.Core.Utilities;

/// <summary>Nombres, tailles et dates affichés, écrits en français quelle que soit la langue de l'ordinateur.</summary>
public static class FrenchFormat
{
    /// <summary>Culture des textes de NTLike.</summary>
    public static CultureInfo Culture { get; } = Create();

    /// <summary>Taille avec l'unité qui convient : « 512 o », « 8,1 Mo », « 4,2 Go ».</summary>
    public static string Size(double bytes)
    {
        string[] units = ["o", "Ko", "Mo", "Go", "To"];
        var unit = 0;
        while (Math.Abs(bytes) >= 1024 && unit < units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }

        return bytes.ToString(unit == 0 ? "0" : "0.#", Culture) + " " + units[unit];
    }

    /// <summary>« 22/12/2026 14:05 », à l'heure de l'ordinateur.</summary>
    public static string DateAndTime(DateTimeOffset date) => date.ToLocalTime().ToString("dd/MM/yyyy HH:mm", Culture);

    /// <summary>« 12,5 Go ».</summary>
    public static string Gigabytes(long bytes) => (bytes / (double)(1L << 30)).ToString("#,##0.#", Culture) + " Go";

    /// <summary>« 1 200 Mo ».</summary>
    public static string Megabytes(long bytes) => (bytes / (double)(1L << 20)).ToString("#,##0", Culture) + " Mo";

    /// <summary>Un hôte sans données de localisation n'a que la culture neutre : seule la virgule est alors française.</summary>
    private static CultureInfo Create()
    {
        try
        {
            return CultureInfo.GetCultureInfo("fr-FR");
        }
        catch (CultureNotFoundException)
        {
            var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.NumberFormat.NumberDecimalSeparator = ",";
            culture.NumberFormat.NumberGroupSeparator = "\u00A0";
            return CultureInfo.ReadOnly(culture);
        }
    }
}
