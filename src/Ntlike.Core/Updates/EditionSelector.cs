using System.Globalization;
using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Updates;

/// <summary>Éditions choisies dans un preset : index d'install.wim, ou identifiants (jokers <c>*</c> et <c>?</c>).</summary>
public static class EditionSelector
{
    /// <summary>L'édition est choisie ; une liste vide les choisit toutes. Une copie suit l'édition d'où elle vient.</summary>
    /// <param name="editions">Choix du preset.</param>
    /// <param name="index">Index de l'édition.</param>
    /// <param name="info">Ses informations, si elles ont été lues.</param>
    public static bool Matches(IReadOnlyCollection<string>? editions, int index, WimImageInfo? info)
    {
        var choices = editions?.Where(e => !string.IsNullOrWhiteSpace(e)).ToList();
        return choices is not { Count: > 0 } || choices.Exists(e => Matches(e, index, info));
    }

    /// <summary>Choix qui ne désignent aucune de ces éditions.</summary>
    public static IReadOnlyList<string> Unmatched(IReadOnlyCollection<string>? editions, IReadOnlyCollection<(int Index, WimImageInfo? Info)> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        return [.. (editions ?? []).Where(e => !string.IsNullOrWhiteSpace(e) && !images.Any(i => Matches(e, i.Index, i.Info))).Select(e => e.Trim())];
    }

    /// <summary>Le texte peut désigner une édition : un index à partir de 1, ou un identifiant sans espace.</summary>
    public static bool IsValid(string? edition)
    {
        var text = edition?.Trim() ?? string.Empty;
        return text.Length > 0 && (TryIndex(text, out var index) ? index > 0 : text.All(c => char.IsAsciiLetterOrDigit(c) || c is '*' or '?'));
    }

    private static bool Matches(string edition, int index, WimImageInfo? info) =>
        TryIndex(edition, out var number) ? number == (info?.CopyOf ?? index) : info?.EditionId is { Length: > 0 } id && Wildcard.IsMatch(id.Trim(), edition.Trim());

    private static bool TryIndex(string text, out int index) => int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out index);
}
