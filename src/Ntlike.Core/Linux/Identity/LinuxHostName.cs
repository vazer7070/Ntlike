using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Identity;

/// <summary>Nom de l'ordinateur : nom court ou complet, avec des jetons calculés sur chaque poste.</summary>
public static partial class LinuxHostName
{
    /// <summary>Jetons connus.</summary>
    public static IReadOnlyList<string> Tokens { get; } = ["{SERIAL:8}", "{MAC:6}", "{ASSET}", "{RAND:4}"];

    [GeneratedRegex(@"\{(?<name>[A-Za-z]+)(:(?<count>[0-9]+))?\}", RegexOptions.CultureInvariant)]
    internal static partial Regex Token();

    /// <summary>Raison pour laquelle ce nom est impossible, ou null.</summary>
    public static string? Problem(string? name)
    {
        var text = name?.Trim() ?? string.Empty;
        foreach (Match token in Token().Matches(text))
        {
            if (token.Groups["name"].Value.ToUpperInvariant() is not ("SERIAL" or "MAC" or "ASSET" or "RAND" or "RANDOM"))
            {
                return $"jeton {token.Value} inconnu";
            }
        }

        var labels = Token().Replace(text, "0").Split('.');
        return labels switch
        {
            [""] => "nom vide",
            _ when labels.Any(l => l.Length == 0) => "point mal placé",
            _ when labels.Any(l => !l.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) => "lettres sans accent, chiffres et tirets seulement",
            _ when labels.Any(l => l[0] == '-' || l[^1] == '-') => "tiret au début ou à la fin",
            _ when labels.Any(l => l.Length > 63) => "plus de 63 caractères",
            _ when text.Length > 253 => "nom trop long",
            _ => null,
        };
    }
}
