using Ntlike.Core.Utilities;

namespace Ntlike.Core.Files;

/// <summary>Noms et chemins raccourcis pour tenir dans un message de 120 caractères ; la valeur entière va dans le détail.</summary>
internal static class ShortText
{
    /// <summary>Longueur maximale d'un message (voir <see cref="Validation.ValidationIssue"/>).</summary>
    public const int MaxMessageLength = 120;

    /// <summary>Texte entre guillemets, coupé à la fin au-delà de <paramref name="max"/> caractères.</summary>
    public static string Quote(string? value, int max = 40) => "« " + Cut(value, max) + " »";

    /// <summary>Texte coupé à la fin, sans saut de ligne.</summary>
    public static string Cut(string? value, int max = 40)
    {
        var text = (value ?? string.Empty).ReplaceLineEndings(" ").Trim();
        return text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>Chemin coupé au début : la fin (nom du fichier) reste lisible.</summary>
    public static string Path(string? value, int max = 48)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length <= max)
        {
            return text;
        }

        var tail = text[^(max - 1)..];
        var separator = tail.IndexOf(WinPath.Separator);
        return "…" + (separator > 0 && separator < tail.Length - 1 ? tail[separator..] : tail);
    }

    /// <summary>Message ramené à <see cref="MaxMessageLength"/> caractères ; le texte entier est rendu en détail s'il a été coupé.</summary>
    public static (string Message, string? Detail) Fit(string message, string? detail = null) =>
        message.Length <= MaxMessageLength ? (message, detail) : (Cut(message, MaxMessageLength), detail is null ? message : message + " " + detail);
}
