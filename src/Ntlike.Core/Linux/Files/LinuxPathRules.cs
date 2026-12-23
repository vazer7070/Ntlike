using System.Text;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Files;

/// <summary>Ce qu'une liste de retraits fait d'un élément de l'image.</summary>
public enum LinuxPathState
{
    /// <summary>Aucune ligne ne le désigne.</summary>
    Unchanged,

    Removed,

    /// <summary>Gardé par une ligne « ! », alors que son dossier est retiré.</summary>
    Kept,

    /// <summary>Dossier dont une partie seulement est retirée.</summary>
    Partial,
}

/// <summary>Verdict pour un élément.</summary>
/// <param name="State">État.</param>
/// <param name="Line">Position, dans la liste, de la ligne qui en décide ; -1 s'il n'y en a pas.</param>
public readonly record struct LinuxPathVerdict(LinuxPathState State, int Line = -1);

/// <summary>
/// Liste de retraits (<c>linux.files.remove</c>) : <c>*</c> et <c>?</c> valent pour un nom, <c>**</c> pour tous les niveaux, <c>!</c> garde.
/// La dernière ligne qui désigne un élément ou un de ses dossiers l'emporte, comme dans <c>ntl_files_remove</c>.
/// </summary>
public sealed class LinuxPathRules
{
    private readonly List<Line> _lines;

    public LinuxPathRules(IEnumerable<string?> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        _lines = lines.Select(l => new Line(IsKeep(l), Bare(l))).ToList();
    }

    /// <summary>La ligne garde ce qu'elle désigne.</summary>
    public static bool IsKeep(string? line) => line is ['!', ..];

    /// <summary>Chemin ou motif d'une ligne, sans « ! » ni « / » final.</summary>
    public static string Bare(string? line) => (IsKeep(line) ? line![1..] : line ?? string.Empty) is var path && path.Length > 1 ? path.TrimEnd('/') : path;

    public static bool HasWildcards(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.AsSpan().ContainsAny('*', '?');
    }

    /// <summary>Vrai si le motif désigne l'élément lui-même.</summary>
    public static bool IsMatch(string pattern, string path) =>
        HasWildcards(pattern) ? ToRegex(Bare(pattern)).IsMatch(path) : string.Equals(Bare(pattern), path, StringComparison.Ordinal);

    public LinuxPathVerdict Evaluate(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var line = _lines.FindLastIndex(l => l.Covers(path));
        var removed = line >= 0 && !_lines[line].Keep;
        var inside = _lines.FindIndex(line + 1, l => l.Keep == removed && l.IsInside(path));
        return (removed, inside) switch
        {
            (true, >= 0) => new LinuxPathVerdict(LinuxPathState.Partial, line),
            (true, _) => new LinuxPathVerdict(LinuxPathState.Removed, line),
            (_, >= 0) => new LinuxPathVerdict(LinuxPathState.Partial, inside),
            _ when line >= 0 && _lines.FindIndex(0, line, l => !l.Keep && l.Covers(path)) >= 0 => new LinuxPathVerdict(LinuxPathState.Kept, line),
            _ => new LinuxPathVerdict(LinuxPathState.Unchanged),
        };
    }

    /// <summary>Retire un élément et son contenu.</summary>
    /// <returns>Vrai si la liste a changé.</returns>
    public static bool Remove(List<string> lines, string path) => Set(lines, path, LinuxPathState.Removed, path);

    /// <summary>Garde un élément, même si son dossier est retiré.</summary>
    public static bool Keep(List<string> lines, string path) => Set(lines, path, LinuxPathState.Kept, "!" + path);

    /// <summary>Annule les choix faits pour un élément et son contenu ; ce qu'une ligne plus large retire encore est gardé.</summary>
    public static bool Restore(List<string> lines, string path)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var before = lines.ToList();
        Forget(lines, path);
        if (new LinuxPathRules(lines).Evaluate(path).State is LinuxPathState.Removed or LinuxPathState.Partial)
        {
            lines.Add("!" + path);
        }

        return !before.SequenceEqual(lines, StringComparer.Ordinal);
    }

    private static bool Set(List<string> lines, string path, LinuxPathState state, string line)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var before = lines.ToList();
        Forget(lines, path);
        if (new LinuxPathRules(lines).Evaluate(path).State != state)
        {
            lines.Add(line);
        }

        return !before.SequenceEqual(lines, StringComparer.Ordinal);
    }

    /// <summary>Lignes écrites pour l'élément ou pour ce qu'il contient.</summary>
    private static void Forget(List<string> lines, string path) =>
        lines.RemoveAll(l => Bare(l) is var bare && (bare == path || bare.StartsWith(path + "/", StringComparison.Ordinal)));

    private static Regex ToRegex(string pattern)
    {
        var text = new StringBuilder("^");
        var parts = (pattern.EndsWith("/**", StringComparison.Ordinal) ? pattern + "/*" : pattern).Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            text.Append(part == "**" ? "(?:/[^/]+)*" : "/" + Regex.Escape(part).Replace(@"\*", "[^/]*", StringComparison.Ordinal).Replace(@"\?", "[^/]", StringComparison.Ordinal));
        }

        return new Regex(text.Append('$').ToString(), RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking);
    }

    private sealed class Line(bool keep, string path)
    {
        private readonly Regex? _pattern = HasWildcards(path) ? ToRegex(path) : null;
        private readonly string[] _parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        private readonly Dictionary<int, Regex> _folders = [];

        public bool Keep { get; } = keep;

        /// <summary>La ligne désigne l'élément ou un de ses dossiers.</summary>
        public bool Covers(string item)
        {
            if (_pattern is null)
            {
                return path.Length > 0 && item.StartsWith(path, StringComparison.Ordinal) && (item.Length == path.Length || item[path.Length] == '/');
            }

            for (var end = item.Length; end > 0; end = item.LastIndexOf('/', end - 1))
            {
                if (_pattern.IsMatch(item[..end]))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>La ligne peut désigner un élément de ce dossier. Un retrait par « ** » n'annonce rien dans les dossiers qu'il parcourt.</summary>
        public bool IsInside(string folder)
        {
            if (_pattern is null)
            {
                return path.StartsWith(folder + "/", StringComparison.Ordinal);
            }

            var depth = folder.Count(c => c == '/');
            var deep = Array.IndexOf(_parts, "**");
            if (deep >= 0 && deep < depth)
            {
                if (!Keep)
                {
                    return false;
                }

                depth = deep + 1;
            }
            else if (depth >= _parts.Length)
            {
                return false;
            }

            if (!_folders.TryGetValue(depth, out var start))
            {
                _folders.Add(depth, start = ToRegex("/" + string.Join('/', _parts[..depth])));
            }

            return start.IsMatch(folder);
        }
    }
}
