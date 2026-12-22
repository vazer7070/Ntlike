using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Integrate;

/// <summary>Effet d'une liste de motifs sur un élément.</summary>
internal enum PatternState
{
    /// <summary>Aucun motif ne le désigne.</summary>
    None,

    /// <summary>Un motif le désigne.</summary>
    Matched,

    /// <summary>Un motif précédé de <c>!</c> le conserve.</summary>
    Kept,
}

/// <param name="Pattern">Motif qui décide, tel qu'il est écrit dans le preset ; null si aucun.</param>
internal readonly record struct PatternHit(PatternState State, string? Pattern);

/// <summary>
/// Liste de noms et de motifs du preset, modifiée depuis une liste d'éléments : <c>*</c> et <c>?</c> remplacent des caractères,
/// et un motif précédé de <c>!</c> conserve ce qu'il désigne, quelle que soit sa place.
/// </summary>
internal static class PatternEditing
{
    private const char KeepPrefix = '!';

    public static bool IsKeep(string? pattern) => pattern?.Trim() is [KeepPrefix, ..];

    /// <summary>Motif sans son <c>!</c>.</summary>
    public static string Bare(string? pattern)
    {
        var text = pattern?.Trim() ?? string.Empty;
        return text is [KeepPrefix, ..] ? text[1..].Trim() : text;
    }

    /// <param name="names">Noms de l'élément reconnus par les motifs.</param>
    public static PatternHit Find(IEnumerable<string> patterns, IReadOnlyList<string> names)
    {
        string? removal = null;
        foreach (var pattern in patterns.Where(p => Designates(p, names)))
        {
            if (IsKeep(pattern))
            {
                return new PatternHit(PatternState.Kept, pattern.Trim());
            }

            removal ??= pattern.Trim();
        }

        return new PatternHit(removal is null ? PatternState.None : PatternState.Matched, removal);
    }

    /// <summary>Vrai si le motif (avec ou sans <c>!</c>) désigne l'un des noms.</summary>
    public static bool Designates(string? pattern, IReadOnlyList<string> names)
    {
        var bare = Bare(pattern);
        return bare.Length > 0 && names.Any(n => Wildcard.IsMatch(n, bare));
    }

    /// <summary>Fait en sorte que l'élément soit désigné, sans changer l'effet de la liste sur les autres.</summary>
    /// <param name="patterns">Liste du preset, modifiée sur place.</param>
    /// <param name="names">Noms de l'élément ; le premier est celui qui est écrit.</param>
    /// <param name="others">Noms des autres éléments connus.</param>
    /// <param name="written">Nombre de noms écrits : plus d'un si la ligne réunit plusieurs éléments de Windows (une fonctionnalité par architecture).</param>
    public static void Include(List<string> patterns, IReadOnlyList<string> names, IEnumerable<IReadOnlyList<string>> others, int written = 1)
    {
        var keeping = patterns.Where(p => IsKeep(p) && Designates(p, names)).ToList();
        if (keeping.Count > 0)
        {
            // Un motif qui conserve aussi d'autres éléments est remplacé par leurs noms.
            var broad = keeping.Where(p => Wildcard.HasWildcards(Bare(p))).ToList();
            var stillKept = broad.Count == 0
                ? []
                : others.Where(o => !o.Intersect(names, StringComparer.OrdinalIgnoreCase).Any()
                        && broad.Any(p => Designates(p, o))
                        && patterns.Any(p => !IsKeep(p) && Designates(p, o)))
                    .Select(o => KeepPrefix + o[0])
                    .ToList();
            patterns.RemoveAll(keeping.Contains);
            patterns.AddRange(stillKept.Where(p => !patterns.Contains(p, StringComparer.OrdinalIgnoreCase)));
        }

        foreach (var name in names.Take(written))
        {
            if (Find(patterns, written > 1 ? [name] : names).State != PatternState.Matched)
            {
                patterns.Add(name);
            }
        }
    }

    /// <summary>
    /// Fait en sorte que l'élément ne soit plus désigné : son nom est retiré de la liste et, si un motif à jokers le désigne
    /// encore, <c>!nom</c> est ajouté.
    /// </summary>
    /// <param name="written">Comme pour <see cref="Include"/>.</param>
    public static void Exclude(List<string> patterns, IReadOnlyList<string> names, int written = 1)
    {
        patterns.RemoveAll(p => !IsKeep(p) && names.Contains(Bare(p), StringComparer.OrdinalIgnoreCase));
        foreach (var name in names.Take(written))
        {
            if (Find(patterns, written > 1 ? [name] : names).State == PatternState.Matched)
            {
                patterns.Add(KeepPrefix + name);
            }
        }
    }

    /// <summary>Motifs qui ne désignent aucun des éléments.</summary>
    public static IReadOnlyList<string> Unmatched(IEnumerable<string> patterns, IReadOnlyCollection<IReadOnlyList<string>> items) =>
        patterns.Where(p => Bare(p).Length > 0 && !items.Any(names => Designates(p, names))).Select(p => p.Trim()).ToList();

    /// <summary>Contrôle d'un motif saisi : message d'erreur, ou null. Un motif large est accepté.</summary>
    public static string? Validate(string value) =>
        Bare(value).Length == 0 ? "motif vide."
        : value.Any(char.IsControl) ? "caractère de contrôle interdit."
        : value.Contains('"') ? "guillemets interdits."
        : null;
}
