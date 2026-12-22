using System.Globalization;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Unattend;

namespace Ntlike.App.Services.Registry;

/// <summary>Valeur proposée pour un paramètre international.</summary>
/// <param name="Value">Valeur technique écrite dans le preset (ex. <c>fr-FR</c>, <c>040c:0000040c</c>, <c>Romance Standard Time</c>).</param>
/// <param name="Label">Nom français (ex. « Français (France) »).</param>
public sealed record InternationalChoice(string Value, string Label)
{
    public override string ToString() => Value;
}

/// <summary>
/// Langues, claviers et fuseaux horaires proposés par la page « Paramètres système », tirés des catalogues de NTLike, et
/// traduction en clair des valeurs saisies. Toute autre valeur reste acceptée par la page.
/// </summary>
public static class InternationalChoices
{
    /// <summary>Valeurs les plus utilisées, en tête des listes (les autres suivent par ordre alphabétique).</summary>
    private static readonly string[] Common =
    [
        "fr-FR", "fr-BE", "fr-CH", "fr-CA", "fr-LU", "en-US", "en-GB", "de-DE", "es-ES", "it-IT", "nl-NL", "pt-PT", "pt-BR",
    ];

    private static readonly Lazy<IReadOnlyList<LocaleEntry>> Locales = new(() =>
    [
        .. LocaleCatalog.All.OrderBy(l => Array.IndexOf(Common, l.Tag) is >= 0 and var rank ? rank : Common.Length)
            .ThenBy(l => l.Name, StringComparer.Create(CultureInfo.GetCultureInfo("fr-FR"), ignoreCase: true)),
    ]);

    private static readonly Lazy<IReadOnlyList<InternationalChoice>> LazyDisplayLanguages =
        new(() => [.. Locales.Value.Where(l => l.IsDisplayLanguage).Select(l => new InternationalChoice(l.Tag, l.Name))]);

    private static readonly Lazy<IReadOnlyList<InternationalChoice>> LazyRegions =
        new(() => [.. Locales.Value.Select(l => new InternationalChoice(l.Tag, l.Name))]);

    private static readonly Lazy<IReadOnlyList<InternationalChoice>> LazyKeyboards =
        new(() => [.. Locales.Value.Select(l => new InternationalChoice(l.DefaultInputLocale, l.Name)).DistinctBy(c => c.Value)]);

    private static readonly Lazy<IReadOnlyList<InternationalChoice>> LazyTimeZones =
        new(() => [.. TimeZoneCatalog.All.Select(z => new InternationalChoice(z.WindowsId, z.Name))]);

    /// <summary>Langues d'affichage fournies par Microsoft (support d'installation ou module linguistique).</summary>
    public static IReadOnlyList<InternationalChoice> DisplayLanguages => LazyDisplayLanguages.Value;

    /// <summary>Langues et formats régionaux.</summary>
    public static IReadOnlyList<InternationalChoice> Regions => LazyRegions.Value;

    /// <summary>Clavier habituel de chaque langue (<c>langue:clavier</c>).</summary>
    public static IReadOnlyList<InternationalChoice> Keyboards => LazyKeyboards.Value;

    /// <summary>Fuseaux horaires de Windows, d'ouest en est.</summary>
    public static IReadOnlyList<InternationalChoice> TimeZones => LazyTimeZones.Value;

    /// <summary>Nom français d'une langue (ex. « Français (Suisse) »), ou null si elle est inconnue.</summary>
    public static string? DescribeLocale(string? tag) => LocaleCatalog.Find(tag)?.Name;

    /// <summary>Nom français d'un fuseau horaire, avec son décalage, ou null s'il est inconnu.</summary>
    public static string? DescribeTimeZone(string? windowsId) => TimeZoneCatalog.Find(windowsId)?.Name;

    /// <summary>
    /// Traduction d'une disposition de clavier : <c>0409:0000040c</c> → « Anglais (États-Unis), clavier Français (France) ».
    /// Null si aucune partie n'est connue.
    /// </summary>
    public static string? DescribeInputLocale(string? value)
    {
        var parts = (value ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var names = parts.Select(DescribeInputPart).ToList();
        return names.Count == 0 || names.All(n => n is null)
            ? null
            : string.Join(" ; ", names.Select((n, i) => n ?? parts[i]));
    }

    /// <summary>
    /// Fuseau horaire dont le nom français contient le texte saisi (ville ou pays), ou null. Accepte aussi un identifiant IANA :
    /// <c>Paris</c> et <c>Europe/Paris</c> → <c>Romance Standard Time</c>.
    /// </summary>
    public static InternationalChoice? SuggestTimeZone(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || TimeZoneCatalog.Find(text) is not null)
        {
            return null;
        }

        var city = ChecklistViewModel.Fold(text[(text.LastIndexOf('/') + 1)..].Replace('_', ' ').Trim());
        if (city.Length < 3)
        {
            return null;
        }

        return TimeZones.FirstOrDefault(z => Cities(z.Label).Any(c => c == city))
            ?? TimeZones.FirstOrDefault(z => Cities(z.Label).Any(c => c.StartsWith(city, StringComparison.Ordinal)));
    }

    private static string? DescribeInputPart(string part)
    {
        var separator = part.IndexOf(':');
        if (separator < 0)
        {
            return DescribeLocale(part) is { } name ? $"{name}, clavier par défaut" : null;
        }

        var language = LocaleCatalog.All.FirstOrDefault(l => l.Lcid.Equals(part[..separator], StringComparison.OrdinalIgnoreCase));
        var layout = part[(separator + 1)..];
        if (language?.KeyboardLayout is { } usual && usual.Equals(layout, StringComparison.OrdinalIgnoreCase))
        {
            return $"{language.Name}, clavier par défaut";
        }

        // Les quatre derniers chiffres d'une disposition désignent sa langue ; les premiers, une variante (AZERTY AFNOR, bépo…).
        var keyboard = LocaleCatalog.All.FirstOrDefault(l => layout.Equals(l.KeyboardLayout, StringComparison.OrdinalIgnoreCase) && layout.EndsWith(l.Lcid, StringComparison.OrdinalIgnoreCase))
            ?? LocaleCatalog.All.FirstOrDefault(l => layout.Equals(l.KeyboardLayout, StringComparison.OrdinalIgnoreCase));
        return (language, keyboard) switch
        {
            (null, null) => null,
            (null, not null) => $"clavier {keyboard.Name}",
            (not null, null) => $"{language.Name}, clavier {layout}",
            _ => $"{language.Name}, clavier {keyboard.Name}",
        };
    }

    /// <summary>Villes et pays d'un nom de fuseau (« (UTC+01:00) Bruxelles, Copenhague, Madrid, Paris »), sans accents ni majuscules.</summary>
    private static IEnumerable<string> Cities(string label) =>
        label[(label.IndexOf(')') + 1)..].Split([',', '(', ')', '-'], StringSplitOptions.RemoveEmptyEntries).Select(c => ChecklistViewModel.Fold(c.Trim())).Where(c => c.Length > 0);
}
