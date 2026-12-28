namespace Ntlike.Core.Unattend;

/// <summary>Adresses MAC et préfixes de constructeur, écrits avec ou sans séparateurs.</summary>
public static class NetworkAddress
{
    /// <summary>Chiffres d'une adresse complète.</summary>
    public const int Length = 12;

    /// <summary>Chiffres d'un préfixe de constructeur (OUI).</summary>
    public const int VendorLength = 6;

    /// <summary>Chiffres hexadécimaux en majuscules, sans séparateur ; null si le texte contient autre chose.</summary>
    public static string? Digits(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var digits = string.Concat(text.Where(c => c is not (':' or '-' or '.' or ' ' or '*'))).ToUpperInvariant();
        return digits.Length is > 0 and <= Length && digits.All(char.IsAsciiHexDigit) ? digits : null;
    }

    /// <summary>Adresse complète et propre à une carte : douze chiffres, pas tous identiques.</summary>
    public static string? Complete(string? text) =>
        Digits(text) is { Length: Length } digits && digits.Any(c => c != digits[0]) ? digits : null;

    /// <summary>Écriture usuelle, deux chiffres séparés par « : ».</summary>
    public static string Format(string digits)
    {
        ArgumentNullException.ThrowIfNull(digits);
        return string.Join(':', digits.Chunk(2).Select(pair => new string(pair)));
    }

    /// <summary>Adresses et préfixes utilisables d'une liste, sans doublon ; les autres lignes sont écartées.</summary>
    public static IReadOnlyList<string> Prefixes(IEnumerable<string>? entries) =>
        [.. (entries ?? []).Select(Digits).OfType<string>().Distinct(StringComparer.Ordinal)];

    /// <summary>Vrai si l'adresse commence par l'une des entrées (<see cref="Prefixes"/>).</summary>
    public static bool IsIgnored(string? address, IEnumerable<string> prefixes) =>
        Digits(address) is { } digits && prefixes.Any(p => digits.StartsWith(p, StringComparison.Ordinal));
}
