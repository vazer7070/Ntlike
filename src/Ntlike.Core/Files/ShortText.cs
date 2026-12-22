using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Files;

/// <summary>Noms, chemins et messages ramenés à la longueur d'un message ; la suite va dans le détail.</summary>
internal static class ShortText
{
    /// <summary>Longueur maximale d'un message (voir <see cref="ValidationIssue"/>).</summary>
    public const int MaxMessageLength = 120;

    /// <summary>Séparateurs où couper un message, du plus naturel au moins naturel.</summary>
    private static readonly string[] Boundaries = [". ", " : ", " ; ", " ("];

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

    /// <summary>
    /// Message ramené à <see cref="MaxMessageLength"/> caractères : la première phrase (ou proposition) reste, la suite passe au
    /// début du détail. Sans coupure naturelle, le message est tronqué et le texte entier est rendu en détail.
    /// </summary>
    public static (string Message, string? Detail) Fit(string message, string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Length <= MaxMessageLength)
        {
            return (message, detail);
        }

        string Join(string rest) => string.IsNullOrWhiteSpace(detail) ? rest : rest + " " + detail;
        foreach (var boundary in Boundaries)
        {
            var position = message.LastIndexOf(boundary, MaxMessageLength - 1, StringComparison.Ordinal);
            if (position < 24)
            {
                continue;
            }

            if (boundary == " (")
            {
                return (message[..position].TrimEnd() + ".", Join(message[(position + 1)..].Trim()));
            }

            var rest = message[(position + boundary.Length)..].Trim();
            return (message[..position].TrimEnd() + ".", Join(char.ToUpperInvariant(rest[0]) + rest[1..]));
        }

        return (Cut(message, MaxMessageLength), Join(message));
    }

    /// <summary>Problème dont le message respecte la longueur maximale (<see cref="Fit(string, string?)"/>).</summary>
    public static ValidationIssue Fit(ValidationIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);
        if (issue.Message.Length <= MaxMessageLength)
        {
            return issue;
        }

        var (message, detail) = Fit(issue.Message, issue.Detail);
        return issue with { Message = message, Detail = detail };
    }
}
