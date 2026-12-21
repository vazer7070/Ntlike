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

    /// <summary>Traite Winre.wim contenu dans l'image d'installation (pilotes et mises à jour ciblant WinRE).</summary>
    public bool ServiceWinRE { get; set; }
}
