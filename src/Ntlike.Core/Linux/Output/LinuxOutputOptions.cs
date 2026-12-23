namespace Ntlike.Core.Linux.Output;

/// <summary>Compression du système de fichiers racine.</summary>
public enum LinuxCompression
{
    /// <summary>Celle de la source.</summary>
    Same,

    Zstd,

    Xz,

    Gzip,
}

/// <summary>Format d'un disque.</summary>
public enum LinuxDiskFormat
{
    Qcow2,

    Vhdx,

    Vmdk,

    Vdi,

    Raw,
}

/// <summary>Démarrage d'un disque.</summary>
public enum LinuxDiskBoot
{
    Uefi,

    Bios,

    Both,
}

/// <summary>Format d'une archive du système racine.</summary>
public enum LinuxArchiveFormat
{
    TarGz,

    TarXz,

    TarZst,

    /// <summary>Distribution WSL (<c>.wsl</c>).</summary>
    Wsl,

    SquashFs,
}

/// <summary>Résultats d'une image Linux (<c>linux.output</c>).</summary>
public sealed class LinuxOutputOptions
{
    /// <summary>Compression du système de fichiers racine.</summary>
    public LinuxCompression Compression { get; set; } = LinuxCompression.Same;

    /// <summary>Retire aussi des couches partagées ce que tous les systèmes gardés ont perdu : image plus petite, construction plus longue.</summary>
    public bool Compact { get; set; }

    public LinuxIsoOutput Iso { get; set; } = new();

    public LinuxDiskOutput Disk { get; set; } = new();

    public LinuxArchiveOutput Archive { get; set; } = new();
}

/// <summary>ISO.</summary>
public sealed class LinuxIsoOutput
{
    /// <summary>Refait l'ISO ; sans effet si la source n'en est pas une.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Fichier produit ; null = nom du preset dans <c>{output}</c>.</summary>
    public string? Path { get; set; }

    /// <summary>Étiquette ; null = celle de la source, que les chargeurs de démarrage recherchent.</summary>
    public string? Label { get; set; }

    /// <summary>Contrôle l'ISO avant de la livrer (démarrage, sommes, systèmes, menus, dépôt) ; un défaut arrête la construction.</summary>
    public bool Check { get; set; } = true;
}

/// <summary>Disque prêt à démarrer.</summary>
public sealed class LinuxDiskOutput
{
    public bool Enabled { get; set; }

    public LinuxDiskFormat Format { get; set; } = LinuxDiskFormat.Qcow2;

    public LinuxDiskBoot Boot { get; set; } = LinuxDiskBoot.Uefi;

    /// <summary>Taille en Go ; null = le contenu et 30 % de marge.</summary>
    public int? Gigabytes { get; set; }

    /// <summary>Système de fichiers : <c>ext4</c>, <c>xfs</c>, <c>btrfs</c>.</summary>
    public string FileSystem { get; set; } = "ext4";

    /// <summary>Fichier produit ; null = nom du preset dans <c>{output}</c>.</summary>
    public string? Path { get; set; }
}

/// <summary>Archive du système racine.</summary>
public sealed class LinuxArchiveOutput
{
    public bool Enabled { get; set; }

    public LinuxArchiveFormat Format { get; set; } = LinuxArchiveFormat.TarGz;

    /// <summary>Fichier produit ; null = nom du preset dans <c>{output}</c>.</summary>
    public string? Path { get; set; }
}
