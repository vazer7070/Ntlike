using System.Globalization;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Registry;
using Ntlike.Core.Compose;
using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;
using Ntlike.Core.Trials;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Downloads;

/// <summary>Textes d'une composition : éditions nommées en français, état de l'image, ce que demande une construction.</summary>
internal static class CompositionText
{
    /// <summary>Toutes les éditions du support.</summary>
    public const string All = "Toutes";

    private const string Separator = " ; ";

    private static readonly string[] Client = ["Core", "Professional", "Enterprise", "Education"];

    private static readonly string[] Server = ["ServerStandard", "ServerDatacenter"];

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>Éditions proposées ; toute autre se tape, par son identifiant ou son index.</summary>
    public static IReadOnlyList<string> Editions(WindowsFamily family) => [All, .. (family == WindowsFamily.Server ? Server : Client).Select(Edition)];

    public static string Editions(IReadOnlyList<string> editions) => editions.Count == 0 ? All : string.Join(Separator, editions.Select(Edition));

    /// <summary>« Pro ; Éducation » donne des identifiants ; un texte inconnu reste tel quel, contrôlé avec la composition.</summary>
    public static IReadOnlyList<string> ParseEditions(string? text)
    {
        var parts = Split(text);
        return parts.Contains(All, StringComparer.CurrentCultureIgnoreCase) ? [] : [.. parts.Select(ParseEdition).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    public static IReadOnlyList<string> ParseLanguages(string? text) => [.. Split(text).Distinct(StringComparer.OrdinalIgnoreCase)];

    public static string Languages(IReadOnlyList<string> languages) => string.Join(Separator, languages);

    /// <summary>Version, date et essai de l'image gardée.</summary>
    public static string Image(KeptComposition kept)
    {
        var state = kept.State;
        return state.Built is not { } built ? "Pas encore construite"
            : string.Join(" · ", new[]
            {
                state.Version,
                FrenchFormat.DateAndTime(built),
                state.Trial switch { null => null, TrialCheckState.Right => "essai réussi", TrialCheckState.Review => "essai à regarder", TrialCheckState.Failed => "essai en échec", _ => "sans essai" },
                kept.Composition.Preset is { Length: > 0 } preset ? WinPath.GetFileNameWithoutExtension(WinPath.Normalize(preset)) : null,
            }.Where(t => !string.IsNullOrEmpty(t)));
    }

    /// <summary>« 5,2 Go à télécharger, 62 Go de place, environ 1 h 40 min ».</summary>
    public static string Needs(CompositionLook look)
    {
        ArgumentNullException.ThrowIfNull(look);
        var isPartial = look.Items.Any(i => i is { IsPresent: false, Size: null });
        return string.Join(", ", new[]
        {
            look.DownloadBytes > 0 ? $"{(isPartial ? "au moins " : string.Empty)}{DownloadText.Size(look.DownloadBytes)} à télécharger" : null,
            look.DiskBytes > 0 ? DownloadText.Size(look.DiskBytes) + " de place" : null,
            Duration(look.Duration, look.IsMeasured),
        }.Where(t => t is not null));
    }

    /// <summary>Fichiers à recevoir, un par ligne ; null s'il n'y en a pas.</summary>
    public static string? Files(CompositionLook look)
    {
        ArgumentNullException.ThrowIfNull(look);
        return string.Join('\n', look.Items.Where(i => !i.IsPresent).Select(i => i.Name + (i.Size is { } size ? $", {DownloadText.Size(size)}" : string.Empty))) is { Length: > 0 } text ? text : null;
    }

    /// <summary>Durée arrondie : une estimation n'a pas de secondes.</summary>
    public static string Duration(TimeSpan duration, bool isMeasured) =>
        (isMeasured ? string.Empty : "environ ") + FinishText.Duration(TimeSpan.FromMinutes(duration.TotalMinutes < 1 ? 1 : Math.Round(duration.TotalMinutes)));

    private static string Edition(string edition) =>
        Composition.ShortEdition(edition) is var name && name != edition.Trim() && !name.StartsWith('#') ? name : EditionChoices.DescribeEdition(edition.Trim()) ?? edition.Trim();

    private static string ParseEdition(string text) => text switch
    {
        _ when text.Equals("Professionnel", StringComparison.CurrentCultureIgnoreCase) => "Professional",
        _ => Client.Concat(Server).Concat(EditionChoices.Editions(null).Select(e => e.Value)).FirstOrDefault(e => string.Compare(Edition(e), text, French, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0)
            ?? text.TrimStart('#'),
    };

    private static List<string> Split(string? text) => [.. (text ?? string.Empty).Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
