using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Media;

/// <summary>Fichier ou dossier du support.</summary>
/// <param name="Path">Chemin depuis la racine, qui commence par « / ».</param>
/// <param name="IsFolder">Vrai pour un dossier.</param>
/// <param name="Size">Taille en octets ; 0 pour un dossier.</param>
public sealed record LinuxMediaEntry(string Path, bool IsFolder, long Size);

/// <summary>Contenu d'un support, lu dans l'ISO ou dans le dossier où elle a été extraite.</summary>
public static class LinuxMediaContents
{
    /// <summary>Tous les éléments, dossiers avant leur contenu ; vide si la source n'est ni une ISO ni un dossier.</summary>
    /// <exception cref="IOException">Lecture impossible.</exception>
    public static IReadOnlyList<LinuxMediaEntry> Read(string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        var entries = new List<LinuxMediaEntry>();
        if (Directory.Exists(path))
        {
            foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true }))
            {
                cancellationToken.ThrowIfCancellationRequested();
                entries.Add(new LinuxMediaEntry("/" + Path.GetRelativePath(path, item.FullName).Replace(Path.DirectorySeparatorChar, '/'), item is DirectoryInfo, item is FileInfo file ? file.Length : 0));
            }
        }
        else if (Iso9660Image.IsIso(path))
        {
            using var image = Iso9660Image.Open(path);
            foreach (var entry in image.Walk())
            {
                cancellationToken.ThrowIfCancellationRequested();
                entries.Add(new LinuxMediaEntry(entry.Path, entry.Kind == IsoEntryKind.Directory, entry.Size));
            }
        }

        entries.RemoveAll(e => e.Path.Trim('/').Length == 0);
        entries.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return entries;
    }
}

/// <summary>
/// Retraits du support (<c>linux.media.remove</c>), avec les règles de <c>ntl_iso_plan</c> : <c>*</c> et <c>?</c> valent aussi pour
/// « / », un dossier emporte son contenu, « ! » garde quelle que soit sa place.
/// </summary>
public sealed class LinuxMediaRules
{
    private readonly List<Regex> _removed;
    private readonly List<Regex> _kept;

    public LinuxMediaRules(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var patterns = lines.Select(l => l.Trim()).Where(l => l.TrimStart('!').Length > 0).ToList();
        _removed = patterns.Where(p => p[0] != '!').Select(ToRegex).ToList();
        _kept = patterns.Where(p => p[0] == '!').Select(p => ToRegex(p[1..])).ToList();
    }

    /// <summary>Vrai si ce fichier est retiré.</summary>
    public bool IsRemoved(string path) => _removed.Exists(r => r.IsMatch(path)) && !IsKept(path);

    /// <summary>Vrai si une ligne « ! » garde ce fichier.</summary>
    public bool IsKept(string path) => _kept.Exists(r => r.IsMatch(path));

    /// <summary>Retire un élément et son contenu.</summary>
    public static void Remove(List<string> lines, string path)
    {
        Forget(lines, path);
        if (!new LinuxMediaRules(lines).IsRemoved(path))
        {
            lines.Add(path);
        }
    }

    /// <summary>Annule les choix faits pour un élément et son contenu ; ce qu'une ligne plus large retire encore est gardé.</summary>
    public static void Restore(List<string> lines, string path)
    {
        Forget(lines, path);
        if (new LinuxMediaRules(lines).IsRemoved(path))
        {
            lines.Add("!" + path);
        }
    }

    private static void Forget(List<string> lines, string path)
    {
        ArgumentNullException.ThrowIfNull(lines);
        lines.RemoveAll(l => "/" + l.Trim().TrimStart('!').Trim('/') is var bare && (bare == path || bare.StartsWith(path + "/", StringComparison.Ordinal)));
    }

    private static Regex ToRegex(string pattern)
    {
        var text = new StringBuilder("^");
        foreach (var c in "/" + pattern.Trim('/'))
        {
            text.Append(c switch { '*' => ".*", '?' => ".", _ => Regex.Escape(c.ToString()) });
        }

        return new Regex(text.Append("(/.*)?$").ToString(), RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking);
    }
}
