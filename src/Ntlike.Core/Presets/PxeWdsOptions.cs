namespace Ntlike.Core.Presets;

/// <summary>Entrée du menu servi par WDS.</summary>
public enum PxeWdsEntry
{
    /// <summary>Script iPXE : menu de FOG, ou installation de l'image Linux.</summary>
    Script,

    /// <summary>Images de démarrage de WDS.</summary>
    Windows,

    /// <summary>Disque du poste.</summary>
    Disk,
}

/// <summary>iPXE comme programme de démarrage d'un serveur WDS.</summary>
public sealed class PxeWdsOptions
{
    /// <summary>
    /// Programmes iPXE : dossier, archive (<c>.zip</c>, <c>.tar.gz</c>) ou adresse (<c>http</c>, <c>https</c>, <c>tftp</c>) ; null = ceux du
    /// serveur FOG du preset, sinon ceux que FOG publie.
    /// </summary>
    public string? BootFiles { get; set; }

    /// <summary>Montre le menu pendant ce nombre de secondes (0 = sans fin) ; null = aucun menu.</summary>
    public int? MenuSeconds { get; set; } = 10;

    /// <summary>Entrée démarrée sans choix.</summary>
    public PxeWdsEntry DefaultEntry { get; set; }

    /// <summary>Entrée du menu qui démarre les images de WDS.</summary>
    public bool WindowsEntry { get; set; } = true;

    /// <summary>Entrée du menu qui démarre le disque du poste.</summary>
    public bool DiskEntry { get; set; } = true;

    /// <summary>Publie par IIS, sur le serveur WDS, ses images de démarrage et le dossier de l'adresse web du script iPXE.</summary>
    public bool Iis { get; set; }

    /// <summary>Dossier publié par IIS, sur le serveur ; null = celui de l'image, à côté du script.</summary>
    public string? WebFolder { get; set; }
}
