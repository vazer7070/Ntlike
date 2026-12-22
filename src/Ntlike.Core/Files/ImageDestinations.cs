using Ntlike.Core.Components;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Files;

/// <summary>
/// Règles des destinations de copie dans une image : chemins relatifs à la racine de l'image, sans sortie de la racine ni
/// passage par un lien de compatibilité. Les emplacements critiques (ruches, magasin de composants, catalogues, magasin de
/// pilotes, fichiers d'amorçage) sont acceptés avec un avertissement.
/// </summary>
public static class ImageDestinations
{
    /// <summary>Dossiers critiques (relatifs à la racine) : une copie dedans peut rendre l'image inutilisable.</summary>
    public static IReadOnlyList<string> CriticalDirectories { get; } =
    [
        @"Windows\System32\config",
        @"Windows\WinSxS",
        @"Windows\servicing",
        @"Windows\System32\CatRoot",
        @"Windows\System32\CatRoot2",
        @"Windows\System32\DriverStore",
        @"Windows\Boot",
    ];

    /// <summary>Fichiers critiques (relatifs à la racine) : les remplacer peut rendre l'image inutilisable.</summary>
    public static IReadOnlyList<string> CriticalFiles { get; } =
    [
        @"Users\Default\NTUSER.DAT",
        @"Windows\System32\ntoskrnl.exe",
        @"Windows\System32\hal.dll",
        @"Windows\System32\winload.exe",
        @"Windows\System32\winload.efi",
        @"Windows\System32\ntdll.dll",
    ];

    /// <summary>Emplacements produits par d'autres modules de NTLike : une copie y est possible mais peut être remplacée.</summary>
    public static IReadOnlyList<string> ManagedLocations { get; } =
    [
        ImagePaths.SetupCompleteCmd,
        PayloadConventions.RootInImage,
        ImagePaths.PantherUnattend,
    ];

    /// <summary>
    /// Normalise une destination : séparateurs, segments <c>.</c> et <c>..</c> ; un chemin absolu situé dans
    /// <paramref name="mountDirectory"/> est rendu relatif. Retourne null (et l'erreur, en français) si la destination est
    /// vide, absolue hors de l'image, réseau, sort de la racine, désigne la racine, contient un nom invalide ou passe par un
    /// lien de compatibilité de Windows (<see cref="CompatibilityLinkOf"/>).
    /// </summary>
    public static string? TryNormalize(string? destination, string? mountDirectory, out string? error)
    {
        var relative = TryNormalizeRelative(destination, mountDirectory, "de l'image", allowRoot: false, allowWildcards: false, out error);
        if (relative is not null && CompatibilityLinkOf(relative) is { } link)
        {
            error = $"{ShortText.Quote(link, 32)} est un lien ; chemin réel : {ShortText.Path(FollowCompatibilityLinks(relative), 40)}";
            return null;
        }

        return relative;
    }

    /// <summary>Chemin relatif à une racine (image ou support) ; <paramref name="owner"/> complète « la racine … » dans l'erreur.</summary>
    internal static string? TryNormalizeRelative(string? destination, string? rootDirectory, string owner, bool allowRoot, bool allowWildcards, out string? error)
    {
        error = null;
        var text = destination?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            error = "destination vide.";
            return null;
        }

        text = WinPath.Normalize(text);
        if (WinPath.IsUnc(text))
        {
            error = "chemin réseau, chemin relatif à la racine attendu.";
            return null;
        }

        if (text.Length >= 2 && text[1] == ':')
        {
            if (rootDirectory is not null && text.Length > 2 && WinPath.IsUnder(text, rootDirectory))
            {
                text = text[WinPath.TrimTrailingSeparator(WinPath.Normalize(rootDirectory)).Length..];
            }
            else
            {
                error = rootDirectory is null ? "chemin absolu, chemin relatif à la racine attendu." : "chemin absolu hors de l'image montée.";
                return null;
            }
        }

        var segments = new List<string>();
        foreach (var segment in text.Split(WinPath.Separator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (segments.Count == 0)
                {
                    error = $"le chemin sort de la racine {owner}.";
                    return null;
                }

                segments.RemoveAt(segments.Count - 1);
                continue;
            }

            if (segment.Any(c => InvalidNameCharacters.Contains(c) && !(allowWildcards && c is '*' or '?')) || segment.Any(char.IsControl))
            {
                error = $"nom {ShortText.Quote(segment, 24)} invalide.";
                return null;
            }

            if (segment.EndsWith('.') || segment.EndsWith(' '))
            {
                error = $"nom {ShortText.Quote(segment, 24)} : Windows supprime le point ou l'espace final.";
                return null;
            }

            segments.Add(segment);
        }

        if (segments.Count == 0 && !allowRoot)
        {
            error = $"c'est la racine {owner}.";
            return null;
        }

        if (allowWildcards && segments.Take(segments.Count - 1).Any(Wildcard.HasWildcards))
        {
            error = "jokers acceptés dans le dernier élément seulement.";
            return null;
        }

        return string.Join(WinPath.Separator, segments);
    }

    /// <summary>
    /// Lien de compatibilité de Windows (<see cref="ImagePathGuard.CompatibilityLinks"/>) désigné ou traversé, ou null. Sa cible
    /// est un chemin absolu : dans une image montée, la copie irait dans un dossier de l'ordinateur de construction.
    /// </summary>
    public static string? CompatibilityLinkOf(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        return ImagePathGuard.CompatibilityLinks.Keys.FirstOrDefault(l => WinPath.IsUnder(relativePath, l));
    }

    /// <summary>Chemin réel dans l'image : liens de compatibilité remplacés par leur cible.</summary>
    public static string FollowCompatibilityLinks(string relativePath)
    {
        while (CompatibilityLinkOf(relativePath) is { } link)
        {
            relativePath = ImagePathGuard.CompatibilityLinks[link] + relativePath[link.Length..];
        }

        return relativePath;
    }

    /// <summary>Vrai si le chemin relatif est un fichier critique, un dossier critique ou se trouve dans un dossier critique.</summary>
    public static bool IsCritical(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        return CriticalDirectories.Any(d => WinPath.IsUnder(relativePath, d))
            || CriticalFiles.Any(f => WinPath.EqualsPath(relativePath, f));
    }

    /// <summary>Vrai si le chemin relatif contient (est un dossier parent d') un emplacement critique, ex. <c>Windows\System32</c>.</summary>
    public static bool ContainsCritical(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        return CriticalDirectories.Concat(CriticalFiles).Any(c => !WinPath.EqualsPath(c, relativePath) && WinPath.IsUnder(c, relativePath));
    }

    /// <summary>Vrai si le chemin relatif est (ou se trouve dans) un emplacement produit par un autre module.</summary>
    public static bool IsManaged(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        return ManagedLocations.Any(m => WinPath.IsUnder(relativePath, m));
    }

    private static readonly char[] InvalidNameCharacters = ['<', '>', ':', '"', '|', '?', '*'];
}
