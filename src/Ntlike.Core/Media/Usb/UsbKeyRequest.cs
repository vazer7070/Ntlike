using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Media.Usb;

/// <summary>Partitions d'une clé USB amorçable.</summary>
public enum UsbKeyLayout
{
    /// <summary>MBR, une partition FAT32 active : ordinateurs UEFI et BIOS.</summary>
    MbrFat32,

    /// <summary>GPT, une partition FAT32 : ordinateurs UEFI.</summary>
    GptFat32,

    /// <summary>MBR, une partition FAT32 de démarrage et une partition NTFS : UEFI et BIOS, fichiers de plus de 4 Go gardés entiers.</summary>
    Fat32Ntfs,

    /// <summary>Copie de l'image telle quelle, table des partitions comprise : ISO de Linux, ou disque brut.</summary>
    Raw,
}

/// <summary>Clé USB à créer.</summary>
public sealed record UsbKeyRequest
{
    /// <summary>Fichier ISO, ou dossier d'un support d'installation ou WinPE.</summary>
    public required string Source { get; init; }

    /// <summary>Disque choisi, tel que <see cref="IUsbDiskReader"/> l'a décrit.</summary>
    public required UsbDisk Disk { get; init; }

    /// <summary>Étiquette ; vide : <see cref="UsbVolumeLabel.Fallback"/>.</summary>
    public string? Label { get; init; }

    public UsbKeyLayout Layout { get; init; } = UsbKeyLayout.MbrFat32;

    /// <summary>Image Linux lue dans la source ; null pour Windows, ou si elle n'est pas reconnue.</summary>
    public LinuxImageInfo? Linux { get; init; }

    /// <summary>Garde les changements de la session live sur la clé (Ubuntu et dérivés).</summary>
    public bool Persistent { get; init; }

    /// <summary>Chargeur UEFI d'un support de Windows ; null : celui de l'image.</summary>
    public IsoBootCertificate? Loader { get; init; }

    /// <summary>Espace de travail : fichiers temporaires et journaux.</summary>
    public string WorkspaceRoot { get; init; } = @"C:\NTLike";

    /// <summary>Date du plan ; null = maintenant.</summary>
    public DateTimeOffset? Timestamp { get; init; }

    /// <summary>La source est un fichier ISO (d'après son extension).</summary>
    public bool IsIso => Source.Trim().EndsWith(".iso", StringComparison.OrdinalIgnoreCase);
}
