namespace Ntlike.Core.Media.Usb;

/// <summary>Codes des problèmes signalés par <see cref="UsbKeyPlanner"/>.</summary>
public static class UsbIssues
{
    /// <summary>Erreur : ISO ou dossier absent, vide ou au chemin incomplet.</summary>
    public const string SourceNotFound = "NTL-USB-001";

    /// <summary>Erreur : disque de Windows, de l'image ou de l'espace de travail.</summary>
    public const string DiskRefused = "NTL-USB-002";

    /// <summary>Erreur : étiquette que FAT32 n'accepte pas.</summary>
    public const string InvalidLabel = "NTL-USB-003";

    /// <summary>Erreur : disque trop petit, ou plus de 32 Go sur FAT32.</summary>
    public const string NotEnoughSpace = "NTL-USB-004";

    /// <summary>Erreur : fichier de plus de 4 Go qui ne peut pas être découpé, sur FAT32.</summary>
    public const string FileTooLarge = "NTL-USB-005";

    /// <summary>Avertissement : le dossier n'a pas les fichiers de démarrage.</summary>
    public const string NotBootable = "NTL-USB-006";

    /// <summary>Avertissement : le disque n'est ni une clé USB ni une carte SD.</summary>
    public const string NotRemovable = "NTL-USB-007";

    /// <summary>Erreur : la copie brute part d'un fichier.</summary>
    public const string RawNeedsFile = "NTL-USB-008";

    /// <summary>Avertissement : cette image ne garde pas ses changements sur une clé.</summary>
    public const string NoPersistence = "NTL-USB-009";

    /// <summary>Avertissement : la copie brute d'un fichier de machine virtuelle (qcow2, VHDX…) ne démarre pas.</summary>
    public const string VirtualDisk = "NTL-USB-010";
}
