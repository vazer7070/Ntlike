using Ntlike.Core.Components;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Remove;

/// <summary>
/// Retrait de fichiers et de dossiers (<c>components.removePaths</c>). Un dossier retiré ou conservé l'est avec son contenu ; un
/// motif ne porte que sur le dernier élément du chemin.
/// </summary>
public static class PathRemovals
{
    /// <summary>Chemin tel qu'il est écrit dans le preset : relatif à l'image, sans <c>\</c> de bord.</summary>
    /// <param name="imageRoot">Dossier de montage retiré du début d'un chemin complet, ou null.</param>
    public static string Normalize(string path, string? imageRoot = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        var text = path.Trim().Trim('"').Trim().Replace('/', '\\');
        if (imageRoot is not null && WinPath.IsUnder(text, imageRoot))
        {
            text = text[imageRoot.TrimEnd('\\').Length..];
        }
        else if (text.Length >= 3 && char.IsAsciiLetter(text[0]) && text[1] == ':' && text[2] == '\\')
        {
            // « C:\Windows\… » recopié depuis un poste.
            text = text[2..];
        }

        return text.StartsWith(@"\\", StringComparison.Ordinal) ? text : text.Trim('\\');
    }

    /// <summary>Vrai si le motif désigne l'élément ou un de ses dossiers parents.</summary>
    public static bool Designates(string pattern, string path)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(path);
        var body = pattern.Replace('/', '\\').Trim('\\');
        var separators = body.Count(c => c == '\\');
        var end = -1;
        for (var i = 0; i <= separators; i++)
        {
            end = path.IndexOf('\\', end + 1);
            if (end < 0)
            {
                if (i < separators)
                {
                    return false;
                }

                end = path.Length;
            }
        }

        var candidate = path[..end];
        var parent = body.LastIndexOf('\\');
        return candidate.LastIndexOf('\\') == parent
            && (parent < 0 || string.Compare(candidate, 0, body, 0, parent, StringComparison.OrdinalIgnoreCase) == 0)
            && Wildcard.IsMatch(candidate[(parent + 1)..], body[(parent + 1)..]);
    }

    public static RemovalVerdict Evaluate(string path, RemovalRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var verdict = RemovalListEditor.Evaluate(new RemovalUnit(path, p => Designates(p, path)), rules);
        return verdict.State switch
        {
            RemovalState.Removed when rules.Kept.Any(r => IsInside(r.Pattern, path)) => verdict with { State = RemovalState.Partial },
            RemovalState.None when rules.Removed.Any(r => IsInside(r.Pattern, path)) => new RemovalVerdict(RemovalState.Partial),
            _ => verdict,
        };
    }

    /// <summary>Retire un élément ; s'il était conservé avec d'autres, ceux-ci le restent.</summary>
    /// <param name="siblings">Éléments connus du même dossier que le chemin donné, lui compris.</param>
    public static bool Remove(List<string> list, string path, IReadOnlyList<BundlePatterns> bundles, Func<string, IReadOnlyList<string>> siblings)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(siblings);
        var before = list.ToList();
        Forget(list, path);
        foreach (var pattern in list.Where(p => RemovalPatterns.IsKeep(p) && Designates(RemovalPatterns.Bare(p), path)).ToList())
        {
            list.Remove(pattern);
            var body = RemovalPatterns.Bare(pattern).Replace('/', '\\').Trim('\\');
            var rules = new RemovalRules(list, bundles);
            for (var node = path; node.Length >= 0 && node.Count(c => c == '\\') >= body.Count(c => c == '\\'); node = ImagePathMatcher.ParentOf(node))
            {
                RemovalListEditor.AddMissing(list, siblings(node)
                    .Where(s => !WinPath.EqualsPath(s, node) && Designates(body, s) && Evaluate(s, rules).State == RemovalState.Removed)
                    .Select(RemovalPatterns.ToKeep));
                if (!node.Contains('\\'))
                {
                    break;
                }
            }
        }

        if (Evaluate(path, new RemovalRules(list, bundles)).State != RemovalState.Removed)
        {
            list.Add(path);
        }

        return !before.SequenceEqual(list, StringComparer.Ordinal);
    }

    /// <summary>Annule le choix fait sur un élément et son contenu ; ce qu'un motif plus large retire encore est conservé.</summary>
    public static bool Restore(List<string> list, string path, IReadOnlyList<BundlePatterns> bundles)
    {
        ArgumentNullException.ThrowIfNull(list);
        var before = list.ToList();
        var wasKept = Evaluate(path, new RemovalRules(list, bundles)).State == RemovalState.Kept;
        Forget(list, path);
        if (!wasKept && Evaluate(path, new RemovalRules(list, bundles)).State != RemovalState.None)
        {
            RemovalListEditor.AddMissing(list, [RemovalPatterns.ToKeep(path)]);
        }

        return !before.SequenceEqual(list, StringComparer.Ordinal);
    }

    public static bool Keep(List<string> list, string path, IReadOnlyList<BundlePatterns> bundles)
    {
        ArgumentNullException.ThrowIfNull(list);
        var before = list.ToList();
        Forget(list, path);
        if (Evaluate(path, new RemovalRules(list, bundles)).State != RemovalState.Kept)
        {
            list.Add(RemovalPatterns.ToKeep(path));
        }

        return !before.SequenceEqual(list, StringComparer.Ordinal);
    }

    /// <summary>Retire les motifs écrits pour l'élément ou pour ce qu'il contient.</summary>
    private static void Forget(List<string> list, string path) => list.RemoveAll(p =>
        !string.IsNullOrWhiteSpace(p) && RemovalPatterns.Bare(p) is { Length: > 0 } body
        && (WinPath.EqualsPath(body.Trim('\\'), path) || IsInside(body, path)));

    private static bool IsInside(string pattern, string folder)
    {
        var body = pattern.Replace('/', '\\').Trim('\\');
        return body.Length > folder.Length && body[folder.Length] == '\\' && body.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
    }
}
