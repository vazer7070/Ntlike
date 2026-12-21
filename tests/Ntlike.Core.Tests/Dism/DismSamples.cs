namespace Ntlike.Core.Tests.Dism;

/// <summary>Sorties DISM de référence (TestData/Dism) et variantes de fins de ligne.</summary>
internal static class DismSamples
{
    /// <summary>Lit un échantillon (fins de ligne normalisées en LF).</summary>
    public static string Read(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "Dism", name);
        return File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>Convertit les fins de ligne en CRLF (sortie redirigée réelle de dism.exe).</summary>
    public static string Crlf(string text) => Lf(text).Replace("\n", "\r\n", StringComparison.Ordinal);

    /// <summary>Convertit les fins de ligne en LF.</summary>
    public static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>Applique la variante de fins de ligne demandée (<c>lf</c>, <c>crlf</c> ou <c>cr</c>).</summary>
    public static string WithLineEndings(string text, string kind) => kind switch
    {
        "lf" => Lf(text),
        "crlf" => Crlf(text),
        "cr" => Lf(text).Replace("\n", "\r", StringComparison.Ordinal),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Barres de progression redessinées par CR seul, comme dans une sortie redirigée.</summary>
    public const string ProgressRedraw =
        "\r[==                         4.0%                           ]"
        + "\r[=====                     10.0%                           ]"
        + "\r[=============             45,5%                           ]"
        + "\r[==========================100.0%==========================] The restore operation completed successfully.\r\n"
        + "The operation completed successfully.\r\n";
}
