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
    /// « Fichier de réponses : 4 réglages » ; vide sans différence.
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

        var lists = differences.Select(ListOf).Distinct().ToList();
        if (lists is [{ } list])
        {
            var kinds = differences.Select(d => d.Kind).Distinct().ToList();
            var count = differences.Count.ToString(CultureInfo.InvariantCulture);
            return kinds switch
            {
                [PresetDifferenceKind.Added] => $"{count} {PresetNames.Lower(list.Changes ?? list.Name)}",
                [PresetDifferenceKind.Removed] when list.Change is not null => $"{count} {PresetNames.Lower(list.Changes!)} annulés",
                [PresetDifferenceKind.Removed] => $"Suppression : {count} {PresetNames.Lower(list.Name)}",
                _ => $"{list.Name} : {count} changements",
            };
        }

        var parts = differences.Select(d => d.Part.Title).Distinct(StringComparer.Ordinal).ToList();
        var total = $"{differences.Count.ToString(CultureInfo.InvariantCulture)} réglages";
        return parts.Count == 1 ? $"{ShortText.Cut(parts[0], MaxLength - total.Length - 3)} : {total}" : total;
    }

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

    /// <summary>Liste dont un élément a changé ; null pour un réglage simple.</summary>
    private static PresetNames.Entry? ListOf(PresetDifference difference)
    {
        var bracket = difference.Path.IndexOf('[', StringComparison.Ordinal);
        return bracket < 0 ? null : PresetNames.Find(difference.Path[..bracket]);
    }
}
