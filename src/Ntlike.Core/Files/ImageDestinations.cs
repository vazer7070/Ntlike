using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Files;

/// <summary>
/// Règles des destinations de copie dans une image : chemins relatifs à la racine de l'image, sans sortie de la racine,
/// et refus des emplacements critiques (ruches, magasin de composants, catalogues, magasin de pilotes, fichiers d'amorçage).
/// </summary>
public static class ImageDestinations
{
    /// <summary>Dossiers critiques (relatifs à la racine) : aucune copie n'est autorisée dedans.</summary>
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

    /// <summary>Fichiers critiques (relatifs à la racine) : jamais remplacés.</summary>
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
    /// vide, absolue hors de l'image, réseau, sort de la racine, désigne la racine ou contient un nom invalide.
    /// </summary>
    public static string? TryNormalize(string? destination, string? mountDirectory, out string? error)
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
            error = "un chemin réseau ne peut pas être une destination dans l'image.";
            return null;
        }

        if (text.Length >= 2 && text[1] == ':')
        {
            if (mountDirectory is not null && text.Length > 2 && WinPath.IsUnder(text, mountDirectory))
            {
                text = text[WinPath.TrimTrailingSeparator(WinPath.Normalize(mountDirectory)).Length..];
            }
            else
            {
                error = "chemin absolu hors de l'image montée : indiquez un chemin relatif à la racine de l'image (ex. Windows\\Web\\Wallpaper).";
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
                    error = "la destination sort de la racine de l'image (« .. »).";
                    return null;
                }

                segments.RemoveAt(segments.Count - 1);
                continue;
            }

            if (segment.IndexOfAny(InvalidNameCharacters) >= 0 || segment.Any(char.IsControl))
            {
                error = $"nom « {segment} » invalide (caractères interdits : < > : \" | ? *).";
                return null;
            }

            if (segment.EndsWith('.') || segment.EndsWith(' '))
            {
                error = $"nom « {segment} » invalide : Windows supprime le point ou l'espace final.";
                return null;
            }

            segments.Add(segment);
        }

        if (segments.Count == 0)
        {
            error = "la destination ne peut pas être la racine de l'image.";
            return null;
        }

        return string.Join(WinPath.Separator, segments);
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
