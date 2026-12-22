using System.Text.RegularExpressions;

namespace Ntlike.App.Services.Registry;

/// <summary>
/// Mise en forme des remarques des catalogues : leurs renvois vers les notes de recherche du projet (« Réf. R01 et R02. »,
/// « (A12) ») n'intéressent pas l'utilisateur de l'interface.
/// </summary>
public static partial class CatalogText
{
    /// <summary>Remarque sans les renvois internes, ou null s'il ne reste rien.</summary>
    public static string? WithoutReferences(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            return null;
        }

        var text = LeadingReferences().Replace(notes.Trim(), string.Empty);
        text = InlineReference().Replace(text, string.Empty).Trim();

        // « Réf. R56 (0 = masqué, 1 = icône). » : la parenthèse devient la remarque.
        if (text.StartsWith('(') && text.EndsWith(").", StringComparison.Ordinal) && text.IndexOf(')', StringComparison.Ordinal) == text.Length - 2)
        {
            text = text[1..^2] + ".";
        }

        return text.Length == 0 ? null : text;
    }

    [GeneratedRegex(@"^Réf\. (?:(?:R\d+|Tableau \d+)(?: \(Windows \d+\))?(?:, | et )?)+\.?\s*", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingReferences();

    [GeneratedRegex(@" \([A-Z]\d{2}\)", RegexOptions.CultureInvariant)]
    private static partial Regex InlineReference();
}
