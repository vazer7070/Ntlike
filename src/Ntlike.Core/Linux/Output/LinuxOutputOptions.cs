using System.Text.Json.Serialization;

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
    /// <summary>QEMU, Proxmox, OpenStack.</summary>
    Qcow2,

    /// <summary>Hyper-V.</summary>
    Vhdx,

    /// <summary>VMware, compressé, à importer.</summary>
    Vmdk,

    /// <summary>VirtualBox.</summary>
    Vdi,

    /// <summary>Copie brute, à écrire sur un disque.</summary>
    Raw,

    /// <summary>Hyper-V de première génération.</summary>
    Vhd,

    /// <summary>VHD de taille fixe, en Mio entiers : Azure.</summary>
    VhdFixed,
}

/// <summary>Démarrage d'un disque.</summary>
public enum LinuxDiskBoot
{
    Uefi,

    Bios,

    Both,
}

/// <summary>Partitions d'un disque.</summary>
public enum LinuxDiskPartitions
{
    /// <summary>Démarrage, espace d'échange et une racine.</summary>
    Simple,

    /// <summary>Celles de <c>linux.install</c>.</summary>
    Install,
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

    /// <summary>Archive sans compression.</summary>
    Tar,

    /// <summary>Dossier d'un système Linux, pour <c>systemd-nspawn</c> ou <c>chroot</c>.</summary>
    Folder,
}

/// <summary>Format du contenu de l'ISO livré à part.</summary>
public enum LinuxContentFormat
{
    Folder,

    TarGz,

    TarZst,

    Zip,
}

/// <summary>Résultats d'une image Linux (<c>linux.output</c>).</summary>
public sealed class LinuxOutputOptions
{
    /// <summary>Compression du système de fichiers racine.</summary>
    public LinuxCompression Compression { get; set; } = LinuxCompression.Same;

    /// <summary>Retire aussi des couches partagées ce que tous les systèmes gardés ont perdu : image plus petite, construction plus longue.</summary>
    public bool Compact { get; set; }

    /// <summary>Systèmes mis en disque et en archive ; vide = tous ceux que l'image installe.</summary>
    public List<string> Variants { get; set; } = new();

    /// <summary>
    /// Retire des disques, des archives et de l'image FOG ce qui est propre à un poste : identifiant, clés SSH, baux, journaux, historiques, état de
    /// cloud-init.
    /// </summary>
    public bool Generalize { get; set; } = true;

    public LinuxIsoOutput Iso { get; set; } = new();

    public LinuxDiskOutput Disk { get; set; } = new();

    public LinuxArchiveOutput Archive { get; set; } = new();

    public LinuxContentOutput Content { get; set; } = new();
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

    /// <summary>Autres formats du même disque.</summary>
    public List<LinuxDiskFormat> MoreFormats { get; set; } = new();

    public LinuxDiskBoot Boot { get; set; } = LinuxDiskBoot.Both;

    /// <summary>Taille en Go ; null = le contenu, 40 % de marge et 4 Go. Une image de disque ouverte garde au moins la sienne.</summary>
    public int? Gigabytes { get; set; }

    /// <summary>Partitions d'un disque neuf ; <see cref="FileSystem"/> et <see cref="SwapMegabytes"/> sont ceux du choix simple.</summary>
    public LinuxDiskPartitions Partitions { get; set; }

    /// <summary>Système de fichiers : <c>ext4</c>, <c>xfs</c>, <c>btrfs</c>.</summary>
    public string FileSystem { get; set; } = "ext4";

    /// <summary>Partition d'échange en Mo ; 0 = aucune.</summary>
    public int SwapMegabytes { get; set; }

    /// <summary>Au démarrage, le système prend la place ajoutée au disque.</summary>
    public bool Grow { get; set; } = true;

    /// <summary>D'une image de disque, refait un disque neuf au lieu de modifier une copie du sien.</summary>
    public bool Rebuild { get; set; }

    /// <summary>Fichier produit ; null = nom du preset dans <c>{output}</c>. L'extension suit le format.</summary>
    public string? Path { get; set; }

    /// <summary>Formats demandés, sans doublon.</summary>
    [JsonIgnore]
    public IReadOnlyList<LinuxDiskFormat> Formats => [.. MoreFormats.Prepend(Format).Distinct()];
}

/// <summary>Archive du système racine.</summary>
public sealed class LinuxArchiveOutput
{
    public bool Enabled { get; set; }

    public LinuxArchiveFormat Format { get; set; } = LinuxArchiveFormat.TarGz;

    /// <summary>Autres formats du même système.</summary>
    public List<LinuxArchiveFormat> MoreFormats { get; set; } = new();

    /// <summary>Fichier produit ; null = nom du preset dans <c>{output}</c>. L'extension suit le format.</summary>
    public string? Path { get; set; }

    public LinuxWslOutput Wsl { get; set; } = new();

    /// <summary>Formats demandés, sans doublon.</summary>
    [JsonIgnore]
    public IReadOnlyList<LinuxArchiveFormat> Formats => [.. MoreFormats.Prepend(Format).Distinct()];
}

/// <summary>Distribution WSL.</summary>
public sealed class LinuxWslOutput
{
    /// <summary>Nom sous lequel elle s'enregistre ; null = celui de l'image, ou la distribution et sa version.</summary>
    public string? Name { get; set; }

    /// <summary>Compte ouvert par défaut ; null = le premier compte du système.</summary>
    public string? User { get; set; }

    /// <summary>Sans compte dans le système, le premier lancement en crée un ; sinon il s'ouvre en root.</summary>
    public bool AskAccount { get; set; } = true;

    /// <summary>Démarre systemd ; null = choix de l'image, sinon oui.</summary>
    public bool? Systemd { get; set; }

    /// <summary>Icône du menu Démarrer (<c>.ico</c>).</summary>
    public string? Icon { get; set; }
}

/// <summary>Contenu de l'ISO refait, livré à part pour une installation par le réseau ou une clé USB.</summary>
public sealed class LinuxContentOutput
{
    public bool Enabled { get; set; }

    public LinuxContentFormat Format { get; set; }

    /// <summary>Seulement ce qui sert au démarrage par le réseau : noyau, initramfs et systèmes.</summary>
    public bool NetworkOnly { get; set; }

    /// <summary>Taille maximale d'un fichier du dossier en Mo ; au-delà, il est découpé en <c>.001</c>, <c>.002</c>… ; 0 = jamais.</summary>
    public int SplitMegabytes { get; set; }

    /// <summary>Fichier ou dossier produit ; null = nom du preset dans <c>{output}</c>.</summary>
    public string? Path { get; set; }
}
