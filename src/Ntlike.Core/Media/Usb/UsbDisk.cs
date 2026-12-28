using System.Globalization;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Media.Usb;

/// <summary>Raccordement d'un disque (<c>MSFT_Disk.BusType</c>).</summary>
public enum UsbDiskBus
{
    Usb,

    /// <summary>Carte SD ou mémoire MMC.</summary>
    Sd,

    /// <summary>Disque interne, réseau ou virtuel.</summary>
    Other,
}

/// <summary>Ce qu'un volume contient, d'après quelques fichiers.</summary>
public enum UsbVolumeContent
{
    Files,

    /// <summary>Un Windows installé.</summary>
    Windows,

    /// <summary>Un support d'installation ou WinPE (<c>sources\boot.wim</c>).</summary>
    Setup,
}

/// <summary>Partition d'un disque et son volume.</summary>
public sealed record UsbPartition
{
    public int Number { get; init; }

    /// <summary>Lettre du volume, ou null.</summary>
    public char? Letter { get; init; }

    /// <summary>Étiquette du volume, ou null.</summary>
    public string? Label { get; init; }

    /// <summary>Système de fichiers, ou null s'il est inconnu (volume chiffré, non formaté).</summary>
    public string? FileSystem { get; init; }

    public long SizeBytes { get; init; }

    public long? FreeBytes { get; init; }

    public UsbVolumeContent Content { get; init; }

    /// <summary>Chemins qui mènent au volume : racine (<c>E:\</c>) et dossiers de montage.</summary>
    public IReadOnlyList<string> AccessPaths { get; init; } = [];

    /// <summary>« E: WIN11 (FAT32, installation de Windows, 5,2 Go utilisés) ».</summary>
    public string Description
    {
        get
        {
            var name = string.Join(' ', new[] { Letter is { } letter ? letter + ":" : null, Label }.Where(t => !string.IsNullOrEmpty(t)));
            var details = new[]
            {
                FileSystem ?? "illisible",
                Content switch { UsbVolumeContent.Windows => "Windows", UsbVolumeContent.Setup => "installation de Windows", _ => null },
                FreeBytes is { } free && FileSystem is not null ? UsbDisk.FormatSize(Math.Max(0, SizeBytes - free)) + " utilisés" : null,
            };
            return $"{(name.Length == 0 ? "Sans lettre" : name)} ({string.Join(", ", details.Where(t => t is not null))})";
        }
    }
}

/// <summary>Disque sur lequel une clé peut être créée, tel que Windows le décrit.</summary>
public sealed record UsbDisk
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>Numéro donné par Windows ; il peut changer quand un disque est débranché.</summary>
    public required int Number { get; init; }

    public string Model { get; init; } = string.Empty;

    public string? SerialNumber { get; init; }

    /// <summary>Taille ; 0 si elle est inconnue.</summary>
    public long SizeBytes { get; init; }

    public UsbDiskBus Bus { get; init; }

    /// <summary>Nom du raccordement (<c>USB</c>, <c>SD</c>, <c>NVMe</c>…).</summary>
    public string BusName { get; init; } = string.Empty;

    /// <summary>Chemin du périphérique : il désigne ce disque, sur ce port.</summary>
    public string? DevicePath { get; init; }

    /// <summary>Signature MBR ou identifiant GPT, ou null pour un disque vierge.</summary>
    public string? DiskId { get; init; }

    /// <summary>Disque de démarrage ou du Windows en cours.</summary>
    public bool IsSystem { get; init; }

    /// <summary>Disque dynamique : Windows ne dit pas quels volumes il porte.</summary>
    public bool IsDynamic { get; init; }

    public bool IsOffline { get; init; }

    public bool IsReadOnly { get; init; }

    public IReadOnlyList<UsbPartition> Partitions { get; init; } = [];

    /// <summary>Clé USB ou carte SD : proposée d'office.</summary>
    public bool IsRemovable => Bus is UsbDiskBus.Usb or UsbDiskBus.Sd;

    /// <summary>« E:, F: », ou vide.</summary>
    public string Letters => string.Join(", ", Partitions.Where(p => p.Letter is not null).Select(p => p.Letter + ":"));

    /// <summary>Modèle, ou « Disque 3 » s'il n'est pas connu.</summary>
    public string Name => string.IsNullOrWhiteSpace(Model) ? FormattableString.Invariant($"Disque {Number}") : Model;

    public string SizeText => SizeBytes > 0 ? FormatSize(SizeBytes) : "taille inconnue";

    /// <summary>Contenu, volume par volume ; « Vide » sans partition.</summary>
    public string Contents =>
        IsOffline ? "Hors connexion"
        : Partitions.Count == 0 ? "Vide"
        : string.Join(", ", (Partitions.Any(p => p.Letter is not null) ? Partitions.Where(p => p.Letter is not null) : Partitions).Select(p => p.Description));

    /// <summary>Tout ce qui permet de reconnaître le disque : « SanDisk Ultra, 28,7 Go, n° 4C53…, E: ».</summary>
    public string Identity => string.Join(", ", new[]
    {
        FormattableString.Invariant($"disque {Number}"),
        string.IsNullOrWhiteSpace(Model) ? null : Model,
        SizeText,
        string.IsNullOrWhiteSpace(SerialNumber) ? null : "n° " + SerialNumber,
        Letters.Length == 0 ? null : Letters,
    }.Where(t => t is not null));

    /// <summary>
    /// Raison pour laquelle ce disque ne peut pas être effacé (« disque de Windows », « contient l'image »…), ou null.
    /// </summary>
    /// <param name="source">Image à copier (ISO ou dossier).</param>
    /// <param name="workspaceRoot">Espace de travail.</param>
    public string? FindBlocker(string? source, string? workspaceRoot) =>
        IsSystem ? "disque de Windows"
        : IsDynamic ? "disque dynamique"
        : Holds(workspaceRoot) ? "contient l'espace de travail"
        : Holds(source) ? "contient l'image"
        : null;

    /// <summary>Le chemin se trouve sur ce disque.</summary>
    public bool Holds(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var normalized = WinPath.ComparisonPath(path.Trim());
        return Partitions.SelectMany(p => p.AccessPaths).Any(root => WinPath.IsUnder(normalized, WinPath.ComparisonPath(root)));
    }

    /// <summary>Taille en Go ou en Mo (« 28,7 Go »).</summary>
    public static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024
        ? (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", French) + " Go"
        : (bytes / (1024.0 * 1024)).ToString("0", French) + " Mo";
}
