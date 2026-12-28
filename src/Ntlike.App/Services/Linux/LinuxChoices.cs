using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Identity;

namespace Ntlike.App.Services.Linux;

/// <summary>Langues, claviers et fuseaux horaires proposés pour une image Linux ; toute autre valeur reste acceptée.</summary>
internal static class LinuxChoices
{
    /// <summary>Langues de Windows que la bibliothèque C de Linux ne connaît pas.</summary>
    private static readonly HashSet<string> WithoutLocale = new(StringComparer.Ordinal) { "fr-CD", "fr-CI", "fr-CM", "fr-HT", "fr-MA", "fr-MC", "fr-ML", "fr-RE", "fr-SN" };

    private static readonly Lazy<IReadOnlyList<InternationalChoice>> LazyLanguages = new(() =>
    [
        .. InternationalChoices.Regions.Where(r => r.Value.Count(c => c == '-') == 1 && !WithoutLocale.Contains(r.Value)).Select(r => new InternationalChoice(LocaleOf(r.Value), r.Label)),
        new("C.UTF-8", "Aucune (anglais technique)"),
    ]);

    public static IReadOnlyList<InternationalChoice> Languages => LazyLanguages.Value;

    /// <summary>Dispositions de clavier de XKB.</summary>
    public static IReadOnlyList<InternationalChoice> Keyboards { get; } =
    [
        new("fr", "Français"),
        new("be", "Belge"),
        new("ch", "Suisse"),
        new("ca", "Canadien"),
        new("us", "Américain"),
        new("gb", "Britannique"),
        new("de", "Allemand"),
        new("at", "Autrichien"),
        new("es", "Espagnol"),
        new("latam", "Espagnol (Amérique latine)"),
        new("it", "Italien"),
        new("nl", "Néerlandais"),
        new("pt", "Portugais"),
        new("br", "Portugais (Brésil)"),
        new("ara", "Arabe"),
        new("ma", "Arabe (Maroc)"),
        new("cn", "Chinois"),
        new("kr", "Coréen"),
        new("dk", "Danois"),
        new("fi", "Finnois"),
        new("gr", "Grec"),
        new("il", "Hébreu"),
        new("hu", "Hongrois"),
        new("jp", "Japonais"),
        new("no", "Norvégien"),
        new("pl", "Polonais"),
        new("ro", "Roumain"),
        new("ru", "Russe"),
        new("sk", "Slovaque"),
        new("se", "Suédois"),
        new("cz", "Tchèque"),
        new("tr", "Turc"),
        new("ua", "Ukrainien"),
        new("vn", "Vietnamien"),
        new("fr,us", "Français et américain"),
    ];

    public static IReadOnlyList<InternationalChoice> KeyboardVariants { get; } =
    [
        new("oss", "Français ou belge, étendu"),
        new("azerty", "Français, AZERTY"),
        new("afnor", "Français, AZERTY AFNOR"),
        new("bepo", "Français, bépo"),
        new("bepo_afnor", "Français, bépo AFNOR"),
        new("fr", "Suisse romand"),
        new("multix", "Canadien multilingue"),
        new("intl", "Américain ou britannique, international"),
        new("altgr-intl", "Américain, international avec AltGr"),
        new("dvorak", "Dvorak"),
        new("colemak", "Colemak"),
        new("nodeadkeys", "Sans touches mortes"),
        new("mac", "Macintosh"),
    ];

    public static IReadOnlyList<InternationalChoice> KeyboardOptions { get; } =
    [
        new("grp:alt_shift_toggle", "Alt+Maj change de clavier"),
        new("grp:win_space_toggle", "Win+Espace change de clavier"),
        new("ctrl:nocaps", "Verr. maj. devient Ctrl"),
        new("ctrl:swapcaps", "Échange Verr. maj. et Ctrl"),
        new("caps:escape", "Verr. maj. devient Échap"),
        new("caps:none", "Sans Verr. maj."),
        new("compose:ralt", "Alt droit compose les caractères"),
        new("compose:menu", "Menu compose les caractères"),
        new("terminate:ctrl_alt_bksp", "Ctrl+Alt+Retour ferme la session graphique"),
    ];

    /// <summary>Variantes du premier clavier d'une liste (<c>oss,</c> pour <c>fr,us</c>) ; toutes pour un clavier que NTLike ne connaît pas.</summary>
    public static IReadOnlyList<InternationalChoice> VariantsOf(string? layout)
    {
        var layouts = (layout ?? string.Empty).Split(',', StringSplitOptions.TrimEntries);
        var others = new string(',', layouts.Length - 1);
        return !LinuxKeyboardNames.HasLayout(layouts[0]) ? KeyboardVariants
            : [.. KeyboardVariants.Where(v => LinuxKeyboardNames.HasVariant(layouts[0], v.Value)).Select(v => v with { Value = v.Value + others })];
    }

    /// <summary>Nom français d'une langue (<c>fr_CH.UTF-8</c>), ou null.</summary>
    public static string? DescribeLanguage(string value) => Describe(Languages, value) ?? InternationalChoices.DescribeLocale(value.Split('.', '@')[0].Replace('_', '-'));

    /// <summary>Nom français de chaque clavier d'une liste (<c>fr,us</c>), ou null.</summary>
    public static string? DescribeKeyboard(string value)
    {
        var names = value.Split(',', StringSplitOptions.TrimEntries).Select(k => Describe(Keyboards, k)).ToList();
        return Describe(Keyboards, value) ?? (names.Contains(null) ? null : string.Join(", ", names));
    }

    public static string? DescribeOptions(string value)
    {
        var names = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(o => Describe(KeyboardOptions, o)).ToList();
        return names.Count == 0 || names.Contains(null) ? null : string.Join(", ", names);
    }

    public static string? DescribeTimeZone(string value) => Describe(LinuxTimeZones.All, value);

    /// <summary>Valeur de Linux pour une saisie à la façon de Windows ou en clair : <c>fr-FR</c>, <c>fr</c>, <c>fr_FR</c> → <c>fr_FR.UTF-8</c>.</summary>
    public static InternationalChoice? SuggestLanguage(string value)
    {
        var text = value.Trim().Replace('-', '_');
        return text.Length < 2 || Languages.Any(l => l.Value == text) || text.Contains('.', StringComparison.Ordinal) ? null
            : Languages.FirstOrDefault(l => l.Value.StartsWith(text + ".", StringComparison.OrdinalIgnoreCase)) ?? Languages.FirstOrDefault(l => l.Value.StartsWith(text + "_", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Fuseau d'une ville ou d'un pays : <c>Paris</c> → <c>Europe/Paris</c>.</summary>
    public static InternationalChoice? SuggestTimeZone(string value)
    {
        var city = ChecklistViewModel.Fold(value).Trim().Replace(' ', '_');
        if (city.Length < 3 || value.Contains('/', StringComparison.Ordinal))
        {
            return null;
        }

        return LinuxTimeZones.All.FirstOrDefault(z => ChecklistViewModel.Fold(z.Value).EndsWith("/" + city, StringComparison.Ordinal))
            ?? LinuxTimeZones.All.FirstOrDefault(z => ChecklistViewModel.Fold(z.Label).EndsWith(") " + city.Replace('_', ' '), StringComparison.Ordinal))
            ?? (InternationalChoices.SuggestTimeZone(value) is { } windows ? LinuxTimeZones.All.FirstOrDefault(z => z.Value == LinuxTimeZones.Of(windows.Value)) : null);
    }

    private static string LocaleOf(string tag) => tag.Replace('-', '_') + ".UTF-8";

    private static string? Describe(IReadOnlyList<InternationalChoice> choices, string value) => choices.FirstOrDefault(c => c.Value == value.Trim())?.Label;
}
