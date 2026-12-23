using System.Globalization;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Champs de texte des pages Linux qui portent une liste ou un nombre du preset.</summary>
internal static class LinuxText
{
    public static List<string> Words(string? text) =>
        [.. (text ?? string.Empty).Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal)];

    public static List<string> Lines(string? text) =>
        [.. (text ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>Remplace le contenu d'une liste du preset.</summary>
    public static void Replace(List<string> list, List<string> items)
    {
        list.Clear();
        list.AddRange(items);
    }

    /// <summary>Nombre entier positif, facultatif.</summary>
    public static Func<string, string?> Number(Action<int?> write) => text =>
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            write(null);
            return null;
        }

        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            return "Nombre entier attendu.";
        }

        write(value);
        return null;
    };

    /// <summary>Texte de plusieurs lignes, enregistré avec des fins de ligne LF.</summary>
    public static Func<string, string?> Block(Action<string> write) => text =>
    {
        write(text.ReplaceLineEndings("\n"));
        return null;
    };
}
