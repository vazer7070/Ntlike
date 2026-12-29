namespace Ntlike.Core.Presets;

/// <summary>Compression d'export DISM (<c>/Compress</c>).</summary>
public enum CompressionKind
{
    None,
    Fast,

    /// <summary>LZX (WIM standard).</summary>
    Maximum,

    /// <summary>LZMS « recovery » (fichier .esd, plus petit, lent, non montable).</summary>
    Recovery,
}

public enum IsoBootMode
{
    /// <summary>Démarrage BIOS (etfsboot.com) et UEFI (efisys*.bin).</summary>
    BiosAndUefi,

    UefiOnly,
}

/// <summary>
/// Certificat Secure Boot des fichiers de démarrage UEFI de l'ISO (révocation des gestionnaires de démarrage signés
/// « Microsoft Windows Production PCA 2011 », CVE-2023-24932). Un ISO ne porte qu'un seul chargeur UEFI.
/// </summary>
public enum IsoBootCertificate
{
    /// <summary>
    /// Fichiers signés « Windows UEFI CA 2023 » si boot.wim les contient (dossiers <c>Windows\Boot\EFI_EX</c>,
    /// <c>DVD_EX</c> et <c>FONTS_EX</c>, présents avec les mises à jour 2024-4B ou ultérieures), sinon fichiers d'origine.
    /// </summary>
    Auto,

    /// <summary>Fichiers d'origine du support (PCA 2011), pour les parcs dont la base Secure Boot n'a pas été mise à jour.</summary>
    Pca2011,

    /// <summary>Fichiers « Windows UEFI CA 2023 » obligatoires : la création échoue si boot.wim ne les contient pas.</summary>
    UefiCa2023,

    /// <summary>
    /// L'ISO démarre avec les fichiers de 2023, et garde le chargeur de 2011 dans <c>efi\boot2011</c> : une clé faite avec elle a les deux, le
    /// second se choisit dans le micrologiciel.
    /// </summary>
    Both,
}

/// <summary>Finalisation : reconstruction, compression, éditions, découpage et ISO.</summary>
public sealed class OutputOptions
{
    /// <summary>Réexporte l'image après modification pour récupérer l'espace (recommandé).</summary>
    public bool RebuildImage { get; set; } = true;

    public CompressionKind Compression { get; set; } = CompressionKind.Maximum;

    /// <summary>Supprime les éditions qui n'ont pas été traitées.</summary>
    public bool RemoveOtherEditions { get; set; }

    public List<EditionRename> Renames { get; set; } = new();

    /// <summary>Découpe install.wim en fichiers .swm (clé USB FAT32, fichiers &gt; 4 Go).</summary>
    public bool SplitImage { get; set; }

    public int SplitSizeMb { get; set; } = 3800;

    public bool CreateIso { get; set; }

    /// <summary>Chemin de l'ISO ; null = <c>{workspace}\Output\&lt;preset&gt;.iso</c>.</summary>
    public string? IsoPath { get; set; }

    /// <summary>Étiquette du volume (32 caractères max).</summary>
    public string IsoLabel { get; set; } = "NTLIKE_WIN";

    public IsoBootMode IsoBootMode { get; set; } = IsoBootMode.BiosAndUefi;

    /// <summary>Utilise les fichiers de démarrage sans « Press any key to boot from CD or DVD ».</summary>
    public bool IsoNoPrompt { get; set; }

    /// <summary>
    /// Certificat Secure Boot des fichiers de démarrage UEFI de l'ISO : par défaut « Windows UEFI CA 2023 » lorsque
    /// boot.wim fournit les fichiers correspondants. Un support signé 2023 ne démarre pas sur un appareil dont la base
    /// Secure Boot (DB) ne contient pas ce certificat : choisir <see cref="IsoBootCertificate.Pca2011"/> pour un parc ancien.
    /// </summary>
    public IsoBootCertificate IsoBootCertificate { get; set; } = IsoBootCertificate.Auto;

    /// <summary>Disque virtuel amorçable.</summary>
    public VirtualDiskOptions VirtualDisk { get; set; } = new();
}

/// <summary>Disque virtuel amorçable (UEFI) produit à partir de l'image personnalisée.</summary>
public sealed class VirtualDiskOptions
{
    public bool Enabled { get; set; }

    /// <summary>Fichier .vhdx ; null = <c>{output}\&lt;nom du preset&gt;.vhdx</c>.</summary>
    public string? Path { get; set; }

    public int SizeGb { get; set; } = 64;

    /// <summary>Taille fixe au lieu de dynamique.</summary>
    public bool FixedSize { get; set; }

    /// <summary>Index de l'édition dans l'image produite ; null = première édition.</summary>
    public int? EditionIndex { get; set; }

    /// <summary>Partition de récupération avec Windows RE.</summary>
    public bool RecoveryPartition { get; set; } = true;
}

public sealed class EditionRename
{
    public int Index { get; set; }

    public string? Name { get; set; }

    public string? Description { get; set; }
}

/// <summary>Images de démarrage (boot.wim) et de récupération (Winre.wim).</summary>
public sealed class BootImageOptions
{
    /// <summary>Traite boot.wim (pilotes et mises à jour ciblant Boot*, contournement des vérifications).</summary>
    public bool Enabled { get; set; }

    /// <summary>Index 1 : Windows PE.</summary>
    public bool ProcessWinPE { get; set; } = true;

    /// <summary>Index 2 : programme d'installation de Windows.</summary>
    public bool ProcessSetup { get; set; } = true;

    /// <summary>Écrit les clés LabConfig dans le registre de boot.wim (index 2) pour contourner les vérifications de Windows 11.</summary>
    public bool BypassHardwareRequirements { get; set; }

    /// <summary>
    /// Traite Winre.wim contenu dans l'image d'installation (pilotes et mises à jour ciblant WinRE), même si boot.wim n'est pas
    /// traité (<see cref="Enabled"/>).
    /// </summary>
    public bool ServiceWinRE { get; set; }
}
