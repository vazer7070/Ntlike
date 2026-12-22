using Ntlike.App.Services.Remove;
using Ntlike.Core.Media;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Desktop;

/// <summary>
/// Retraits du support (<c>media.removePaths</c>) : un dossier retiré l'est avec son contenu, un motif porte sur le dernier élément
/// du chemin. Contrairement à l'image, aucun motif ne conserve un élément : rétablir une partie réécrit les autres retraits.
/// </summary>
public static class MediaRemovals
{
    /// <summary>Chemin tel qu'il est écrit dans le preset : relatif au support.</summary>
    public static string Normalize(string path, string? mediaRoot) => PathRemovals.Normalize(path, mediaRoot);

    /// <summary>Vrai si le chemin, ou un de ses dossiers, est retiré.</summary>
    public static bool IsRemoved(IEnumerable<string> patterns, string path) => patterns.Any(p => Designates(p, path));

    /// <summary>Vrai si un élément du dossier est retiré.</summary>
    public static bool IsPartlyRemoved(IEnumerable<string> patterns, string folder) =>
        patterns.Any(p => Clean(p) is { } body && body.StartsWith(folder + '\\', StringComparison.OrdinalIgnoreCase));

    /// <summary>Retire un élément ; les retraits de son contenu deviennent inutiles.</summary>
    /// <returns>Vrai si la liste est modifiée.</returns>
    public static bool Remove(List<string> patterns, string path)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        if (IsRemoved(patterns, path))
        {
            return false;
        }

        patterns.RemoveAll(p => Clean(p) is { } body && body.StartsWith(path + '\\', StringComparison.OrdinalIgnoreCase));
        patterns.Add(path);
        return true;
    }

    /// <summary>Garde un élément et son contenu ; ce que les mêmes motifs retiraient d'autre reste retiré.</summary>
    /// <param name="children">Éléments connus d'un dossier du support (chemins relatifs ; racine si vide).</param>
    /// <returns>Vrai si la liste est modifiée.</returns>
    public static bool Restore(List<string> patterns, string path, Func<string, IReadOnlyList<string>> children)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        ArgumentNullException.ThrowIfNull(children);
        var removed = patterns.RemoveAll(p => Clean(p) is { } body && (WinPath.EqualsPath(body, path) || body.StartsWith(path + '\\', StringComparison.OrdinalIgnoreCase))) > 0;
        foreach (var pattern in patterns.Where(p => Designates(p, path)).ToList())
        {
            removed = true;
            var body = Clean(pattern)!;
            patterns.Remove(pattern);

            // Élément désigné par le motif : le chemin lui-même ou un de ses dossiers.
            var node = Ancestor(path, body.Count(c => c == '\\') + 1);
            Add(children(ImagePathMatcher.ParentOf(node)).Where(c => Designates(body, c)), node);
            while (!WinPath.EqualsPath(node, path))
            {
                var next = Ancestor(path, node.Count(c => c == '\\') + 2);
                Add(children(node), next);
                node = next;
            }
        }

        return removed;

        void Add(IEnumerable<string> siblings, string kept) =>
            patterns.AddRange(siblings.Where(s => !WinPath.EqualsPath(s, kept) && !IsRemoved(patterns, s)).ToList());
    }

    private static bool Designates(string pattern, string path) => Clean(pattern) is { } body && PathRemovals.Designates(body, path);

    /// <summary>Motif normalisé, ou null s'il n'est pas valable : le moteur ne l'applique pas.</summary>
    private static string? Clean(string pattern) => MediaPaths.TryNormalize(pattern, out _, allowWildcards: true) is { Length: > 0 } body ? body : null;

    /// <summary>Les <paramref name="depth"/> premiers éléments du chemin.</summary>
    private static string Ancestor(string path, int depth) => string.Join('\\', path.Split('\\').Take(depth));
}
