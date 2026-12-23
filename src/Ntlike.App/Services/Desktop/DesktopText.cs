using System.Text.RegularExpressions;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Additions;
using Ntlike.Core.Media;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Desktop;

/// <summary>Messages affichés sous un champ, où le chemin est déjà visible ; celui du moteur est en infobulle.</summary>
internal static partial class DesktopText
{
    /// <summary>Une erreur sur un champ vide : la valeur manque.</summary>
    public const string Missing = "À indiquer.";

    public const string FileNotFound = "Fichier introuvable.";

    private static readonly Dictionary<string, string> Short = new(StringComparer.Ordinal)
    {
        [AdditionIssues.FileNotFound] = FileNotFound,
        [AdditionIssues.FileNotRead] = "Lecture impossible.",
        [AdditionIssues.NothingFound] = "Rien à ajouter dans ce dossier.",
        [AdditionIssues.WifiKeyUnreadable] = "Clé illisible sur un autre poste.",
        [MediaIssues.ContentSourceNotFound] = FileNotFound,
        ["NTL-PRESET-024"] = "En clair dans le preset.",
    };

    public static FieldIssue ToField(ValidationIssue issue)
    {
        if (Short.TryGetValue(issue.Code, out var message))
        {
            return new FieldIssue(issue.Severity, message, $"{issue.Detail ?? issue.Message} ({issue.Code})");
        }

        var field = FieldIssue.From(issue);
        return field with { Message = FrenchSpace().Replace(field.Message, "\u00A0") };
    }

    /// <summary>Espaces que la typographie française garde sur la ligne : « mot », « : ».</summary>
    [GeneratedRegex("(?<=«) | (?=[»:;?!])")]
    private static partial Regex FrenchSpace();

    public static string Count(int count, string one, string many) => $"{count} {(count > 1 ? many : one)}";
}
