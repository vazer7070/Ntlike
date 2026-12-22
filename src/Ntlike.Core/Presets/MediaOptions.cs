namespace Ntlike.Core.Presets;

/// <summary>Contenu du support d'installation (hors images).</summary>
public sealed class MediaOptions
{
    /// <summary>Fichiers et dossiers copiés sur le support ; destination relative à sa racine.</summary>
    public List<MediaFile> Files { get; set; } = new();

    /// <summary>Fichiers et dossiers retirés du support, relatifs à sa racine ; jokers dans le dernier élément.</summary>
    public List<string> RemovePaths { get; set; } = new();

    /// <summary>Fichier <c>sources\ei.cfg</c> : édition et canal proposés par le programme d'installation ; null = inchangé.</summary>
    public EditionConfigOptions? EditionConfig { get; set; }

    /// <summary>Clé de produit écrite dans <c>sources\PID.txt</c> ; null = inchangé.</summary>
    public string? SetupProductKey { get; set; }
}

public sealed class MediaFile
{
    /// <summary>Fichier ou dossier source sur l'ordinateur de construction.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Destination relative à la racine du support.</summary>
    public string Destination { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;
}

public enum LicenseChannel
{
    Retail,
    Oem,
    Volume,
}

public sealed class EditionConfigOptions
{
    /// <summary>Édition imposée (<c>EditionID</c>, ex. <c>Professional</c>) ; null = choix proposé à l'installation.</summary>
    public string? EditionId { get; set; }

    public LicenseChannel Channel { get; set; } = LicenseChannel.Retail;

    /// <summary>Licence en volume (section <c>[VL]</c>).</summary>
    public bool VolumeLicense { get; set; }
}
