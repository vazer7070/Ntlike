using System.Globalization;

namespace Ntlike.Core.Utilities;

/// <summary>Nombres des messages, écrits en français quelle que soit la langue de l'ordinateur.</summary>
public static class FrenchFormat
{
    /// <summary>Culture des textes de NTLike.</summary>
    public static CultureInfo Culture { get; } = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>« 12,5 Go ».</summary>
    public static string Gigabytes(long bytes) => (bytes / (double)(1L << 30)).ToString("#,##0.#", Culture) + " Go";

    /// <summary>« 1 200 Mo ».</summary>
    public static string Megabytes(long bytes) => (bytes / (double)(1L << 20)).ToString("#,##0", Culture) + " Mo";
}
