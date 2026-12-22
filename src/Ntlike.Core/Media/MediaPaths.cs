using Ntlike.Core.Components;
using Ntlike.Core.Files;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Media;

/// <summary>Chemins relatifs à la racine du support d'installation (<c>media.files</c>, <c>media.removePaths</c>).</summary>
public static class MediaPaths
{
    /// <summary>Clé de produit : cinq groupes de cinq caractères.</summary>
    internal const string ProductKeyPattern = "^[A-Za-z0-9]{5}(-[A-Za-z0-9]{5}){4}$";

    /// <summary>Fichiers sans lesquels le support ne démarre pas ou n'installe plus Windows.</summary>
    public static readonly IReadOnlyList<string> CriticalFiles =
    [
        "bootmgr", "bootmgr.efi", @"boot\bcd", @"boot\boot.sdi", @"boot\etfsboot.com", @"efi\boot\bootx64.efi", @"efi\boot\bootaa64.efi", @"efi\boot\bootia32.efi",
        @"efi\microsoft\boot\bcd", @"efi\microsoft\boot\efisys.bin", "setup.exe", @"sources\setup.exe", @"sources\boot.wim", @"sources\install.wim",
    ];

    /// <summary>
    /// Chemin normalisé ; <c>.</c> et <c>\</c> désignent la racine (chaîne vide). Null, avec l'erreur en français, si le chemin est
    /// vide, absolu, réseau, sort de la racine ou contient un nom invalide.
    /// </summary>
    public static string? TryNormalize(string? path, out string? error, bool allowWildcards = false) =>
        ImageDestinations.TryNormalizeRelative(path, rootDirectory: null, "du support", allowRoot: true, allowWildcards, out error);

    /// <summary>Premier fichier critique remplacé ou retiré par ce chemin (jokers acceptés dans le dernier élément), ou null.</summary>
    public static string? CriticalFile(string relativePath) => CriticalFile(relativePath, []);

    /// <summary>Premier fichier critique retiré par ce chemin, sauf ceux que <paramref name="kept"/> conserve, ou null.</summary>
    /// <param name="relativePath">Chemin normalisé (jokers acceptés dans le dernier élément).</param>
    /// <param name="kept">Chemins normalisés à conserver, avec leur contenu.</param>
    public static string? CriticalFile(string relativePath, IReadOnlyCollection<string> kept)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        ArgumentNullException.ThrowIfNull(kept);
        if (relativePath.Length == 0)
        {
            return null;
        }

        return CriticalFiles.FirstOrDefault(f => Covers(relativePath, f) && !kept.Any(k => Covers(k, f)));
    }

    /// <summary>
    /// Chemins de <c>media.removePaths</c> qui conservent (préfixe <c>!</c>), normalisés et sans leur <c>!</c> ; les chemins
    /// inutilisables sont ignorés.
    /// </summary>
    internal static List<string> Kept(IEnumerable<string?>? removePaths) =>
        (removePaths ?? [])
            .Where(RemovalPatterns.IsKeep)
            .Select(p => TryNormalize(RemovalPatterns.Bare(p!), out _, allowWildcards: true))
            .OfType<string>()
            .Where(p => p.Length > 0)
            .ToList();

    /// <summary>Le chemin désigne le fichier ou l'un de ses dossiers.</summary>
    private static bool Covers(string relativePath, string file)
    {
        var depth = relativePath.Count(c => c == WinPath.Separator);
        var segments = file.Split(WinPath.Separator);
        return segments.Length > depth && Wildcard.IsMatch(string.Join(WinPath.Separator, segments[..(depth + 1)]), relativePath);
    }
}
