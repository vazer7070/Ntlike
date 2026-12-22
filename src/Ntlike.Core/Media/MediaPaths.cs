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
    public static string? CriticalFile(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        if (relativePath.Length == 0)
        {
            return null;
        }

        var depth = relativePath.Count(c => c == WinPath.Separator);
        return CriticalFiles.FirstOrDefault(f =>
        {
            // Le chemin désigne le fichier ou l'un de ses dossiers.
            var segments = f.Split(WinPath.Separator);
            return segments.Length > depth && Wildcard.IsMatch(string.Join(WinPath.Separator, segments[..(depth + 1)]), relativePath);
        });
    }
}
