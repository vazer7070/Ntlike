using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Place occupée par des fichiers désignés comme dans <see cref="LinuxPackageOptions.ExcludeFiles"/>.</summary>
public static class LinuxFileSizes
{
    /// <summary>Taille en octets des fichiers et du contenu des dossiers.</summary>
    /// <param name="root">Système.</param>
    /// <param name="paths">Chemins ; <c>*</c> et <c>{l}</c> (toute langue non gardée) acceptés.</param>
    /// <param name="except">Exceptions.</param>
    /// <param name="languages">Langues gardées.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static long Measure(ILinuxRoot root, IEnumerable<string> paths, IEnumerable<string>? except = null, IEnumerable<string>? languages = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(paths);
        var kept = (except ?? []).Select(e => new Regex($"^{Regex.Escape(e.TrimEnd('/')).Replace(@"\*", ".*", StringComparison.Ordinal)}(/|$)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)).ToList();
        var known = languages?.ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var size = 0L;
        foreach (var path in paths.SelectMany(p => Expand(root, p, known)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Add(path);
        }

        return size;

        void Add(string path)
        {
            if (!seen.Add(path) || root.Find(path, follow: false) is not { } entry || kept.Any(k => k.IsMatch(path)))
            {
                return;
            }

            if (entry.Type == LinuxEntryType.File)
            {
                size += entry.Size;
            }
            else if (entry.Type == LinuxEntryType.Directory)
            {
                foreach (var child in root.List(path))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Add($"{path}/{child.Name}");
                }
            }
        }
    }

    private static List<string> Expand(ILinuxRoot root, string pattern, List<string>? languages)
    {
        var found = new List<string> { string.Empty };
        foreach (var part in pattern.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!LinuxPackagePattern.IsWildcard(part))
            {
                found = found.ConvertAll(f => $"{f}/{part}");
                continue;
            }

            var names = new LinuxPackagePattern(part, languages);
            found = found.SelectMany(f => root.List(f.Length == 0 ? "/" : f).Where(e => names.Matches(e.Name)).Select(e => $"{f}/{e.Name}")).ToList();
        }

        return found;
    }
}
