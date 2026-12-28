using Ntlike.Core.Utilities;

namespace Ntlike.Core.Components;

/// <summary>Raison d'un avis sur un retrait.</summary>
internal enum RemovalReason
{
    /// <summary>Le motif désigne tout, ou presque.</summary>
    TooBroad,

    /// <summary>Un logiciel de la post-installation a besoin de ce qui est retiré.</summary>
    RequiredByWinget,

    /// <summary>Windows ou d'autres composants dépendent de ce qui est retiré.</summary>
    Protected,

    /// <summary>Retrait risqué d'après le catalogue.</summary>
    Risky,

    /// <summary>WebView2 est retiré.</summary>
    WebView,

    /// <summary>Chemin utile au démarrage de Windows.</summary>
    CriticalPath,

    /// <summary>Chemin mal formé : rien ne peut être retiré.</summary>
    InvalidPath,
}

/// <summary>Avis sur un élément d'une liste de retrait.</summary>
/// <param name="Reason">Raison.</param>
/// <param name="Path">Propriété du preset, ex. <c>components.removeAppx[2]</c>.</param>
/// <param name="Message">Phrase courte.</param>
/// <param name="Detail">Précision montrée à la demande.</param>
internal sealed record RemovalNotice(RemovalReason Reason, string Path, string Message, string? Detail);

/// <summary>
/// Avis sur les listes de retrait, communs à la validation du preset et à la planification : mêmes phrases, pour qu'un plan ne
/// les répète pas. Aucun n'empêche un retrait, sauf un chemin mal formé.
/// </summary>
internal static class RemovalAdvice
{
    private const int MaxNames = 2;

    /// <summary>Avis sur une liste de motifs : au plus un par motif, le plus important.</summary>
    /// <param name="kind">Type de composant.</param>
    /// <param name="patterns">Liste du preset.</param>
    /// <param name="listPath">Propriété, ex. <c>components.removeAppx</c>.</param>
    /// <param name="build">Build de l'image, ou null si elle est inconnue.</param>
    /// <param name="usesWinget">Des logiciels de la post-installation sont installés avec winget.</param>
    public static IEnumerable<RemovalNotice> ForPatterns(ComponentKind kind, IReadOnlyList<string?>? patterns, string listPath, int? build, bool usesWinget)
    {
        var set = RemovalPatterns.Parse(patterns);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < (patterns?.Count ?? 0); i++)
        {
            var pattern = patterns![i]?.Trim() ?? string.Empty;
            if (pattern.Length == 0 || RemovalPatterns.IsKeep(pattern) || !seen.Add(pattern))
            {
                continue;
            }

            var path = $"{listPath}[{i}]";
            var hits = CatalogMatcher.FindEntries(kind, pattern)
                .Where(e => (e.Protected || e.AppliesToBuild(build)) && !CatalogMatcher.IsKept(e, set))
                .ToList();
            var verb = kind == ComponentKind.Feature ? "désactive" : "retire";
            var needed = usesWinget ? hits.OfType<AppxCatalogEntry>().Where(e => e.RequiredByWinget).ToList() : [];
            var guarded = hits.Where(e => e.Protected).ToList();
            var risky = hits.Where(e => e.WarnsOnRemoval).ToList();
            if (IsBroad(pattern))
            {
                yield return new RemovalNotice(
                    RemovalReason.TooBroad,
                    path,
                    $"{Quote(pattern)} {verb} la plupart des {KindLabel(kind)} de l'image.",
                    guarded.Count == 0 ? null : $"Dont : {string.Join(", ", guarded.Select(e => e.Name))}. Un motif précédé de « ! » conserve ce qu'il désigne.");
            }
            else if (needed.Count > 0)
            {
                yield return new RemovalNotice(
                    RemovalReason.RequiredByWinget,
                    path,
                    $"{Quote(pattern)} retire {Names(needed)} : les logiciels winget ne s'installeront pas.",
                    Notes(needed));
            }
            else if (guarded.Count > 0)
            {
                yield return new RemovalNotice(RemovalReason.Protected, path, $"{Quote(pattern)} {verb} {Names(guarded)} : Windows en dépend.", Notes(guarded));
            }
            else if (pattern.Contains("webview", StringComparison.OrdinalIgnoreCase))
            {
                yield return new RemovalNotice(
                    RemovalReason.WebView,
                    path,
                    $"{Quote(pattern)} retire WebView2, utilisé par Windows et de nombreuses applications.",
                    null);
            }
            else if (risky.Count > 0)
            {
                yield return new RemovalNotice(RemovalReason.Risky, path, $"{Quote(pattern)} {verb} {Names(risky)} : risque {RiskLabel(risky)}.", Notes(risky));
            }
        }
    }

    /// <summary>Avis sur les chemins à supprimer.</summary>
    public static IEnumerable<RemovalNotice> ForPaths(IReadOnlyList<string?>? paths, string listPath)
    {
        for (var i = 0; i < (paths?.Count ?? 0); i++)
        {
            if (string.IsNullOrWhiteSpace(paths![i]))
            {
                continue;
            }

            var check = ImagePathGuard.Check(paths[i]);
            var path = $"{listPath}[{i}]";
            if (check.Verdict == ImagePathVerdict.Invalid)
            {
                yield return new RemovalNotice(RemovalReason.InvalidPath, path, $"Chemin {Quote(paths[i]!.Trim())} incorrect.", Sentence(check.Problem!));
            }
            else if (check.Verdict == ImagePathVerdict.Critical && !check.IsKept)
            {
                yield return new RemovalNotice(
                    RemovalReason.CriticalPath,
                    path,
                    $"Sans {Quote(check.RelativePath!)}, Windows peut ne plus démarrer.",
                    Sentence(check.Problem!));
            }
        }
    }

    /// <summary>Vrai si le motif ne contient presque que des jokers (moins de trois caractères significatifs).</summary>
    public static bool IsBroad(string pattern, int minimumLiteral = 3) =>
        !RemovalPatterns.IsKeep(pattern) && Wildcard.HasWildcards(pattern) && pattern.Count(char.IsLetterOrDigit) < minimumLiteral;

    /// <summary>Texte entre guillemets, raccourci pour tenir dans une phrase.</summary>
    public static string Quote(string value) => PlanningSupport.QuoteShort(value);

    /// <summary>« Conservé pour l'impression : Spooler, PrintNotify et 3 autres. »</summary>
    public static string KeptSentence(Protections.ProtectedFunction function, IEnumerable<string> names)
    {
        var list = names.Select(n => n.Contains('\\', StringComparison.Ordinal) ? n[(n.TrimEnd('\\').LastIndexOf('\\') + 1)..] : n)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var start = $"Conservé pour {function.Purpose} : ";
        var shown = 1;
        while (shown < list.Count && start.Length + list.Take(shown + 1).Sum(n => n.Length + 2) <= 100)
        {
            shown++;
        }

        var rest = list.Count - shown;
        return start + string.Join(", ", list.Take(shown)) + (rest == 0 ? "." : rest == 1 ? " et 1 autre." : $" et {rest} autres.");
    }

    /// <summary>Nom affiché d'un niveau de retrait.</summary>
    public static string LevelLabel(Presets.RemovalLevel level) => level switch
    {
        Presets.RemovalLevel.Native => "Natif",
        Presets.RemovalLevel.KeepUpdates => "Mises à jour conservées",
        _ => "Sans limite",
    };

    private static string? Notes(IReadOnlyList<ComponentCatalogEntry> entries)
    {
        var lines = entries.Select(e => e.Notes is { } notes ? $"{e.Name} : {notes}" : e.Name).ToList();
        return lines.Count == 1 && entries[0].Notes is null ? null : string.Join("\n", lines);
    }

    private static string Names(IReadOnlyList<ComponentCatalogEntry> entries)
    {
        var names = entries.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return names.Count <= MaxNames && names.Sum(n => n.Length) <= 40 ? string.Join(" et ", names)
            : names.Count == 1 ? names[0] is { Length: <= 40 } name ? name : names[0][..39] + "…"
            : $"{names.Count} composants utiles";
    }

    private static string RiskLabel(IReadOnlyList<ComponentCatalogEntry> entries) => entries.Max(e => e.Risk) switch
    {
        Catalog.RiskLevel.Dangerous => "très élevé",
        _ => "élevé",
    };

    private static string KindLabel(ComponentKind kind) => kind switch
    {
        ComponentKind.Appx => "applications",
        ComponentKind.Capability => "capacités",
        ComponentKind.Feature => "fonctionnalités",
        _ => "paquets",
    };

    private static string Sentence(string text) => char.ToUpperInvariant(text[0]) + text[1..] + (text.EndsWith('.') ? string.Empty : ".");
}
