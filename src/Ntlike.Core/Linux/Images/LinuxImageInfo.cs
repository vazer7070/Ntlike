using System.Text.Json.Serialization;
using Ntlike.Core.Linux.Images.Disks;

namespace Ntlike.Core.Linux.Images;

/// <summary>Nature d'une image, qui décide où s'appliquent les modifications.</summary>
public enum LinuxImageKind
{
    /// <summary>Ubuntu et dérivées : couches squashfs dans <c>casper/</c>.</summary>
    Casper,

    /// <summary>Debian live et dérivées : <c>live/filesystem.squashfs</c>.</summary>
    DebianLive,

    /// <summary>Installeur Debian : paquets dans <c>pool/</c>, aucun système racine.</summary>
    DebianInstaller,

    /// <summary>Fedora, RHEL et dérivées : installeur Anaconda (<c>images/install.img</c>), aucun système racine à livrer.</summary>
    Anaconda,

    /// <summary>Fedora live et dérivées : <c>LiveOS/squashfs.img</c>.</summary>
    LiveOs,

    /// <summary>openSUSE et SLES : installeur YaST ou Agama.</summary>
    SuseInstaller,

    /// <summary>Arch Linux et dérivées : <c>arch/x86_64/airootfs.sfs</c>.</summary>
    Archiso,

    /// <summary>Système racine seul : squashfs, archive, distribution WSL.</summary>
    RootFileSystem,

    /// <summary>Disque : raw, qcow2, vhdx, vmdk.</summary>
    Disk,
}

/// <summary>Famille de paquets.</summary>
public enum LinuxFamily
{
    Unknown,

    /// <summary>dpkg et apt.</summary>
    Debian,

    /// <summary>rpm et dnf.</summary>
    RedHat,

    /// <summary>rpm et zypper.</summary>
    Suse,

    /// <summary>pacman.</summary>
    Arch,
}

/// <summary>Programme d'installation d'une image : il décide du format des réponses.</summary>
public enum LinuxInstaller
{
    None,

    /// <summary>Ubuntu Server : <c>autoinstall</c>.</summary>
    Subiquity,

    /// <summary>Ubuntu Desktop depuis 23.04 : <c>autoinstall</c>.</summary>
    DesktopProvision,

    /// <summary>Ubuntu Desktop jusqu'à 22.04, Linux Mint : preseed.</summary>
    Ubiquity,

    /// <summary>Kubuntu, Lubuntu, Debian live… : aucune installation sans question.</summary>
    Calamares,

    /// <summary>Debian et Ubuntu Server « legacy » : preseed.</summary>
    DebianInstaller,

    /// <summary>Fedora, RHEL et dérivées : kickstart.</summary>
    Anaconda,

    /// <summary>openSUSE Leap 15, SLES 15 : AutoYaST.</summary>
    Yast,

    /// <summary>openSUSE Leap 16, SLES 16 : profil JSON.</summary>
    Agama,

    /// <summary>Arch Linux : configuration JSON d'<c>archinstall</c>.</summary>
    Archinstall,
}

/// <summary>Format d'une couche.</summary>
public enum LinuxLayerFormat
{
    SquashFs,

    Erofs,

    /// <summary>Image d'un système de fichiers (ext4…), parfois elle-même dans un squashfs.</summary>
    FileSystem,

    /// <summary>Archive tar, compressée ou non : tout le fichier de l'image.</summary>
    Archive,

    /// <summary>Dossier de l'ordinateur où le système racine est déjà extrait.</summary>
    Directory,
}

/// <summary>Couche du système racine à l'intérieur d'une image.</summary>
/// <param name="Name">Nom sans extension (<c>minimal.standard</c>), unique dans l'image.</param>
/// <param name="Offset">Position dans le fichier de l'image.</param>
/// <param name="Size">Taille en octets.</param>
public sealed record LinuxLayer(string Name, long Offset, long Size)
{
    /// <summary>Chemin sur le support (<c>casper/minimal.standard.squashfs</c>).</summary>
    public string? Path { get; init; }

    public LinuxLayerFormat Format { get; init; }
}

/// <summary>Système que l'image sait installer (« Ubuntu Server », « Ubuntu Desktop (minimal) ») : l'équivalent d'une édition de Windows.</summary>
public sealed record LinuxVariant
{
    /// <summary>Identifiant stable, celui de l'image (<c>ubuntu-server-minimal</c>).</summary>
    public required string Id { get; init; }

    public string? Name { get; init; }

    public string? Description { get; init; }

    /// <summary>Noms des couches (<see cref="LinuxLayer.Name"/>), de la plus basse à la plus haute, sans celle d'une langue.</summary>
    public IReadOnlyList<string> Layers { get; init; } = [];

    /// <summary>Langues livrées dans une couche à part, avec le nom de cette couche ; vide si l'image n'en a pas.</summary>
    public IReadOnlyDictionary<string, string> Languages { get; init; } = new Dictionary<string, string>();

    /// <summary>Couches que l'installeur emploie à la place de <see cref="Layers"/> dans certains cas (chiffrement par TPM), sans celles des langues.</summary>
    public IReadOnlyList<string> Alternates { get; init; } = [];

    /// <summary>Taille du système déplié, en octets.</summary>
    public long? Size { get; init; }

    public bool IsDefault { get; init; }
}

/// <summary>Disque d'une machine.</summary>
/// <param name="Format">Format du fichier.</param>
/// <param name="Size">Taille du disque, en octets.</param>
public sealed record LinuxDiskInfo(DiskFormat Format, long Size)
{
    /// <summary>Partitions ; vide si le système de fichiers occupe tout le disque.</summary>
    public IReadOnlyList<DiskPartition> Partitions { get; init; } = [];
}

/// <summary>Image Linux reconnue : tout ce qu'un plan a besoin de savoir d'elle, lu une fois à l'ouverture.</summary>
public sealed record LinuxImageInfo
{
    public required LinuxImageKind Kind { get; init; }

    public LinuxFamily Family { get; init; }

    /// <summary>Distribution, comme <c>ID</c> d'os-release (<c>ubuntu</c>, <c>debian</c>, <c>linuxmint</c>, <c>fedora</c>, <c>almalinux</c>, <c>opensuse-leap</c>, <c>arch</c>).</summary>
    public string? Distribution { get; init; }

    /// <summary>Nom complet (« Ubuntu 24.04.5 LTS »).</summary>
    public string? Name { get; init; }

    public string? Version { get; init; }

    /// <summary>Nom de code (<c>noble</c>).</summary>
    public string? Codename { get; init; }

    /// <summary>Édition (<c>server</c>, <c>desktop</c>, <c>netinst</c>, <c>workstation</c>).</summary>
    public string? Edition { get; init; }

    /// <summary>Architecture, avec les noms de Debian (<c>amd64</c>, <c>arm64</c>).</summary>
    public string? Architecture { get; init; }

    /// <summary>Date de fabrication (<c>20260826</c>).</summary>
    public string? Date { get; init; }

    public LinuxInstaller Installer { get; init; }

    /// <summary>Étiquette du volume ISO, que les chargeurs de démarrage recherchent parfois.</summary>
    public string? Label { get; init; }

    /// <summary>Système live de l'installeur Agama, que NTLike ne modifie pas ; null pour les autres images.</summary>
    public string? InstallerPath { get; init; }

    /// <summary>Couches présentes dans l'image.</summary>
    public IReadOnlyList<LinuxLayer> Layers { get; init; } = [];

    /// <summary>Systèmes installables ; vide si l'image n'en contient pas (installeur) ou n'en décrit qu'un (toutes ses couches).</summary>
    public IReadOnlyList<LinuxVariant> Variants { get; init; } = [];

    /// <summary>Couches de la session live, de la plus basse à la plus haute.</summary>
    public IReadOnlyList<string> LiveLayers { get; init; } = [];

    /// <summary>
    /// Petits fichiers texte du support dont un plan a besoin (menus de démarrage, <c>casper/install-sources.yaml</c>, <c>.treeinfo</c>,
    /// <c>md5sum.txt</c>), par chemin : les modifications de texte se calculent en C#, avant l'exécution.
    /// </summary>
    public IReadOnlyDictionary<string, string> Texts { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Fichiers rangés à côté des menus isolinux et syslinux, par chemin (<c>isolinux/vesamenu.c32</c>) : un menu qui nomme un module
    /// absent ne démarre pas.
    /// </summary>
    public IReadOnlyList<string> BootFiles { get; init; } = [];

    /// <summary>Dossiers du support, sans « / » au début (<c>casper</c>, <c>pool/main</c>) : un fichier copié au nom de l'un d'eux va dedans.</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];

    /// <summary>Disque, pour une image de cette nature ; les couches sont alors des partitions, placées par rapport au début du disque.</summary>
    public LinuxDiskInfo? Disk { get; init; }

    /// <summary>Vrai si l'image contient un système racine modifiable tout de suite ; sinon les étapes s'exécutent à la fin de l'installation.</summary>
    [JsonIgnore]
    public bool HasRoot => Kind is not (LinuxImageKind.DebianInstaller or LinuxImageKind.Anaconda or LinuxImageKind.SuseInstaller);
}
