using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Additions;
using Ntlike.Core.Media;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Desktop;

/// <summary>Messages affichés sous un champ, où le chemin est déjà visible ; celui du moteur est en infobulle.</summary>
internal static class DesktopText
{
    private static readonly Dictionary<string, string> Short = new(StringComparer.Ordinal)
    {
        [AdditionIssues.FileNotFound] = "Fichier introuvable.",
        [AdditionIssues.FileNotRead] = "Lecture impossible.",
        [AdditionIssues.NothingFound] = "Rien à ajouter dans ce dossier.",
        [MediaIssues.ContentSourceNotFound] = "Fichier introuvable.",
        [MediaIssues.ContentWithoutMedia] = "Contenu du support ignoré : la source est une image seule.",
    };

    public static FieldIssue ToField(ValidationIssue issue) => Short.TryGetValue(issue.Code, out var message)
        ? new FieldIssue(issue.Severity, message, $"{issue.Detail ?? issue.Message} ({issue.Code})")
        : FieldIssue.From(issue);

    public static string Count(int count, string one, string many) => $"{count} {(count > 1 ? many : one)}";
}
