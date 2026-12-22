using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Source;

/// <summary>Volume qui contient un dossier.</summary>
/// <param name="Name">Racine du volume (ex. <c>C:\</c>).</param>
/// <param name="Type">Type de lecteur (fixe, amovible, réseau, CD).</param>
/// <param name="Format">Système de fichiers (ex. <c>NTFS</c>), ou null s'il est inconnu.</param>
/// <param name="FreeBytes">Espace disponible pour l'utilisateur, ou null.</param>
/// <param name="TotalBytes">Taille du volume, ou null.</param>
public sealed record DriveDetails(string Name, DriveType Type, string? Format, long? FreeBytes, long? TotalBytes);

/// <summary>Lecture des informations d'un volume (remplaçable dans les tests).</summary>
public interface IDriveProbe
{
    /// <summary>Volume du chemin, ou null s'il est inconnu (chemin réseau, lecteur absent, système autre que Windows).</summary>
    DriveDetails? Find(string path);
}

/// <summary>Implémentation par <see cref="DriveInfo"/>, sous Windows uniquement ; ne lève pas d'exception.</summary>
public sealed class SystemDriveProbe : IDriveProbe
{
    public DriveDetails? Find(string path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path) || WinPath.IsUnc(path) || path is not [_, ':', ..] || !char.IsAsciiLetter(path[0]))
        {
            return null;
        }

        try
        {
            var drive = new DriveInfo(path[..1]);
            var type = drive.DriveType;
            if (type == DriveType.NoRootDirectory)
            {
                return null;
            }

            // Un partage injoignable bloquerait plusieurs secondes ; NTLike n'utilise de toute façon que des disques locaux.
            return type != DriveType.Network && drive.IsReady
                ? new DriveDetails(drive.Name, type, drive.DriveFormat, drive.AvailableFreeSpace, drive.TotalSize)
                : new DriveDetails(drive.Name, type, null, null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return null;
        }
    }
}

/// <summary>Résultat du contrôle d'un dossier de travail.</summary>
/// <param name="Path">Chemin nettoyé.</param>
/// <param name="Drive">Volume, s'il est connu.</param>
/// <param name="Notices">Problèmes relevés, des plus graves aux moins graves.</param>
public sealed record WorkspaceCheck(string Path, DriveDetails? Drive, IReadOnlyList<SourceNotice> Notices)
{
    /// <summary>Vrai si le dossier peut être utilisé (aucune erreur ; des avertissements sont possibles).</summary>
    public bool IsUsable => Notices.All(n => n.Severity < IssueSeverity.Error);
}

/// <summary>Contrôle du dossier de travail : chemin complet, volume local NTFS et espace libre.</summary>
public sealed class WorkspaceChecker
{
    /// <summary>Espace libre conseillé : support extrait, image montée, fichiers temporaires et ISO produit.</summary>
    public const long RecommendedFreeBytes = 40L * 1024 * 1024 * 1024;

    /// <summary>En dessous, la construction échoue presque sûrement faute de place.</summary>
    public const long MinimumFreeBytes = 15L * 1024 * 1024 * 1024;

    /// <summary>Au-delà, les chemins des fichiers de l'image dépassent facilement 260 caractères.</summary>
    private const int LongPathLength = 60;

    private readonly IDriveProbe _drives;

    public WorkspaceChecker(IDriveProbe drives)
    {
        _drives = drives ?? throw new ArgumentNullException(nameof(drives));
    }

    /// <summary>Contrôle un dossier saisi par l'utilisateur (il n'a pas besoin d'exister).</summary>
    public WorkspaceCheck Check(string? input)
    {
        var path = SourceClassifier.CleanPath(input);
        if (path.Length == 0)
        {
            return Fail(path, "Indiquez un dossier.");
        }

        if (WinPath.IsUnc(path))
        {
            return Fail(path, "Un dossier réseau ne convient pas : DISM ne monte les images que sur un disque local.");
        }

        if (path is not [_, ':', '\\', ..] || !char.IsAsciiLetter(path[0]))
        {
            return Fail(path, @"Indiquez un chemin complet, par exemple C:\NTLike.");
        }

        if (path[3..].IndexOfAny(['<', '>', ':', '"', '|', '?', '*', '%']) >= 0 || path.Any(char.IsControl))
        {
            return Fail(path, "Le chemin contient un caractère interdit (< > : \" | ? * %).");
        }

        var notices = new List<SourceNotice>();
        if (path.Length == 3)
        {
            notices.Add(Error($"Choisissez un sous-dossier, par exemple {WinPath.Combine(path, "NTLike")} : NTLike y crée et y supprime ses propres dossiers."));
        }
        else if (IsSystemFolder(path))
        {
            notices.Add(Error("Ce dossier est réservé à Windows ou aux programmes : choisissez un dossier dédié, par exemple C:\\NTLike."));
        }
        else if (path.Contains(@"\OneDrive", StringComparison.OrdinalIgnoreCase))
        {
            notices.Add(Warn("Ce dossier est synchronisé par OneDrive, qui tenterait d'envoyer les images et de verrouiller leurs fichiers : choisissez un dossier non synchronisé."));
        }

        if (path.Length > LongPathLength)
        {
            notices.Add(Warn("Chemin long : certains fichiers de l'image pourraient dépasser la limite de 260 caractères. Préférez un dossier proche de la racine."));
        }

        var drive = _drives.Find(path);
        if (drive is not null)
        {
            AddDriveNotices(drive, notices);
        }

        return new WorkspaceCheck(path, drive, notices.OrderByDescending(n => n.Severity).ToList());
    }

    private static void AddDriveNotices(DriveDetails drive, List<SourceNotice> notices)
    {
        var format = drive.Format?.ToUpperInvariant();
        if (drive.Type == DriveType.Network)
        {
            notices.Add(Error($"{drive.Name} est un lecteur réseau : DISM ne monte les images que sur un disque local."));
            return;
        }

        if (drive.Type == DriveType.CDRom)
        {
            notices.Add(Error($"{drive.Name} est un lecteur en lecture seule (CD, DVD ou ISO)."));
            return;
        }

        if (format is null)
        {
            notices.Add(Warn($"Le lecteur {drive.Name} n'est pas prêt : NTLike n'a pas pu lire son espace libre."));
            return;
        }

        if (format.StartsWith("FAT", StringComparison.Ordinal) || format == "EXFAT")
        {
            notices.Add(Error($"{drive.Name} est formaté en {drive.Format} : DISM exige un volume NTFS pour monter une image."));
        }
        else if (format != "NTFS")
        {
            notices.Add(Warn($"{drive.Name} est formaté en {drive.Format} : Microsoft ne garantit le montage des images que sur un volume NTFS."));
        }

        if (drive.Type == DriveType.Removable)
        {
            notices.Add(Warn($"{drive.Name} est un disque amovible : les opérations seront lentes, et l'image serait endommagée s'il était débranché."));
        }

        if (drive.FreeBytes is { } free)
        {
            if (free < MinimumFreeBytes)
            {
                notices.Add(Warn(
                    $"Espace libre insuffisant : {SizeText.Format(free)} sur {drive.Name}. Prévoyez {SizeText.Format(RecommendedFreeBytes)} "
                    + "pour le support extrait, l'image montée et l'ISO produit."));
            }
            else if (free < RecommendedFreeBytes)
            {
                notices.Add(Warn(
                    $"Espace libre limité : {SizeText.Format(free)} sur {drive.Name}, {SizeText.Format(RecommendedFreeBytes)} conseillés. "
                    + "Traitez une seule édition à la fois."));
            }
        }
    }

    private static bool IsSystemFolder(string path)
    {
        var first = path[3..].Split('\\')[0];
        return first.ToUpperInvariant() is "WINDOWS" or "PROGRAM FILES" or "PROGRAM FILES (X86)" or "PROGRAMDATA" or "$RECYCLE.BIN" or "SYSTEM VOLUME INFORMATION"
            || string.Equals(path[3..], "Users", StringComparison.OrdinalIgnoreCase);
    }

    private static WorkspaceCheck Fail(string path, string text) => new(path, null, [Error(text)]);

    private static SourceNotice Error(string text) => new(IssueSeverity.Error, text);

    private static SourceNotice Warn(string text) => new(IssueSeverity.Warning, text);
}

/// <summary>Tailles lisibles en français (« 5,4 Go », « 812 Mo »).</summary>
internal static class SizeText
{
    private static readonly System.Globalization.CultureInfo French = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");

    public static string Format(long bytes)
    {
        const double Kilo = 1024;
        return bytes switch
        {
            < 0 => "0 o",
            < 1024 => $"{bytes} o",
            < 1024 * 1024 => (bytes / Kilo).ToString("0", French) + " Ko",
            < 1024L * 1024 * 1024 => (bytes / (Kilo * Kilo)).ToString("0", French) + " Mo",
            < 1024L * 1024 * 1024 * 1024 => (bytes / (Kilo * Kilo * Kilo)).ToString("0.#", French) + " Go",
            _ => (bytes / (Kilo * Kilo * Kilo * Kilo)).ToString("0.##", French) + " To",
        };
    }
}
