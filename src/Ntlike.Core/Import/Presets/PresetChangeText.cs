using System.Globalization;
using Ntlike.Core.Files;

namespace Ntlike.Core.Import;

/// <summary>Dit en quelques mots ce qu'une modification a changé, pour une liste d'annulations ou de modifications.</summary>
public static class PresetChangeText
{
    /// <summary>Longueur la plus grande.</summary>
    public const int MaxLength = 60;

    /// <summary>
    /// « Fuseau horaire », « Retrait : Microsoft.BingNews », « 12 retraits », « Ensemble : Edge », « Suppression : Atelier »,
    /// « Compte Alice : 2 changements », « Fichier de réponses : 4 réglages » ; vide sans différence.
    /// </summary>
    public static string Of(IReadOnlyList<PresetDifference> differences)
    {
        ArgumentNullException.ThrowIfNull(differences);
        return ShortText.Cut(Text(differences), MaxLength);
    }

    private static string Text(IReadOnlyList<PresetDifference> differences)
    {
        if (differences.Count == 0)
        {
            return string.Empty;
        }

        if (differences.Count == 1)
        {
            return One(differences[0]);
        }

        var count = differences.Count.ToString(CultureInfo.InvariantCulture);

        // Des éléments entiers se comptent ; des réglages à l'intérieur d'un élément, non.
        if (differences.All(d => d.Path.EndsWith(']')) && differences.Select(ListOf).Distinct().ToList() is [{ } list])
        {
            return differences.Select(d => d.Kind).Distinct().ToList() switch
            {
                [PresetDifferenceKind.Added] => $"{count} {PresetNames.Lower(list.Changes ?? list.Name)}",
                [PresetDifferenceKind.Removed] when list.Change is not null => $"{count} {PresetNames.Lower(list.Changes!)} annulés",
                [PresetDifferenceKind.Removed] => $"Suppression : {count} {PresetNames.Lower(list.Name)}",
                _ => $"{list.Name} : {count} changements",
            };
        }

        if (differences.Select(OwnerOf).Distinct().ToList() is [{ } owner])
        {
            return Counted(owner.Name, $"{count} changements");
        }

        if (differences.Select(d => d.Path.IndexOf('[', StringComparison.Ordinal) is > 0 and var bracket ? d.Path[..bracket] : null).Distinct().ToList() is [{ } path] && PresetNames.Find(path) is { } common)
        {
            return $"{common.Name} : {count} changements";
        }

        return differences.Select(d => d.Part.Title).Distinct(StringComparer.Ordinal).ToList() is [var part] ? Counted(part, $"{count} réglages") : $"{count} réglages";
    }

    private static string Counted(string name, string count) => $"{ShortText.Cut(name, MaxLength - count.Length - 3)} : {count}";

    private static string One(PresetDifference difference)
    {
        var value = difference.Kind == PresetDifferenceKind.Removed ? difference.BeforeText : difference.AfterText;
        if (!difference.Path.EndsWith(']') || string.IsNullOrEmpty(value) || difference.Kind is not (PresetDifferenceKind.Added or PresetDifferenceKind.Removed))
        {
            return difference.Name;
        }

        var change = ListOf(difference)?.Change;
        return difference.Kind == PresetDifferenceKind.Added ? $"{change ?? difference.Name} : {value}"
            : change is not null ? $"{change} annulé : {value}"
            : $"Suppression : {value}";
    }

    /// <summary>Liste dont un élément est ajouté, retiré ou remplacé, au plus profond du chemin.</summary>
    private static PresetNames.Entry? ListOf(PresetDifference difference) => PresetNames.Find(difference.Path[..difference.Path.LastIndexOf('[')]);

    /// <summary>Élément à l'intérieur duquel un réglage a changé ; null pour un élément entier ou un réglage simple.</summary>
    private static (string Path, string Name)? OwnerOf(PresetDifference difference) =>
        difference.Owner is { } name ? (difference.Path[..(difference.Path.IndexOf(']', StringComparison.Ordinal) + 1)], name) : null;
}
