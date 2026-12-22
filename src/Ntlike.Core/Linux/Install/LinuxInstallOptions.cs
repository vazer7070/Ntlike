using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Install;

/// <summary>Partitionnement du disque.</summary>
public enum LinuxDiskLayout
{
    /// <summary>Tout le disque, une partition par système de fichiers.</summary>
    WholeDisk,

    /// <summary>Tout le disque, avec LVM.</summary>
    Lvm,

    /// <summary>Partitions de <see cref="LinuxInstallOptions.Partitions"/>.</summary>
    Custom,

    /// <summary>L'installeur pose la question.</summary>
    Ask,
}

/// <summary>Fin de l'installation.</summary>
public enum LinuxInstallEnd
{
    Restart,

    ShutDown,

    /// <summary>Attend une touche.</summary>
    Wait,
}

/// <summary>
/// Installation sans question (<c>linux.install</c>) : réponses de l'installeur, quel que soit son format. Langue, clavier, heure et comptes
/// viennent de <c>linux.identity</c>, le réseau de <c>linux.network</c>.
/// </summary>
public sealed class LinuxInstallOptions
{
    /// <summary>Joint un fichier de réponses au support.</summary>
    public bool Enabled { get; set; }

    /// <summary>Commence sans confirmation : le disque est effacé.</summary>
    public bool Unattended { get; set; } = true;

    /// <summary>Garde dans le menu l'installation manuelle.</summary>
    public bool KeepManual { get; set; } = true;

    /// <summary>Variante installée ; null = celle par défaut de l'image.</summary>
    public string? Variant { get; set; }

    public LinuxDiskLayout Layout { get; set; } = LinuxDiskLayout.WholeDisk;

    /// <summary>Disque : <c>largest</c>, <c>smallest</c>, <c>ssd</c>, chemin (<c>/dev/nvme0n1</c>), modèle ou numéro de série avec <c>*</c>.</summary>
    public string Disk { get; set; } = "largest";

    /// <summary>Système de fichiers de la racine : <c>ext4</c>, <c>xfs</c>, <c>btrfs</c>.</summary>
    public string FileSystem { get; set; } = "ext4";

    /// <summary>Taille de l'espace d'échange en Mo ; 0 = aucun, null = choix de l'installeur.</summary>
    public int? SwapMegabytes { get; set; }

    /// <summary>Phrase de passe du chiffrement du disque ; null = non chiffré.</summary>
    public SecretValue? DiskPassphrase { get; set; }

    /// <summary>Partitions, dans l'ordre, pour <see cref="LinuxDiskLayout.Custom"/>.</summary>
    public List<LinuxPartition> Partitions { get; set; } = new();

    /// <summary>Installe les mises à jour pendant l'installation ; null = choix de l'installeur.</summary>
    public bool? Updates { get; set; }

    /// <summary>Installe les pilotes propriétaires et les codecs.</summary>
    public bool ThirdParty { get; set; }

    public LinuxInstallEnd End { get; set; } = LinuxInstallEnd.Restart;

    /// <summary>Fichier de réponses complet, à la place de celui de NTLike.</summary>
    public string? AnswerFile { get; set; }

    /// <summary>Lignes ajoutées telles quelles au fichier de réponses (YAML, preseed ou kickstart selon l'image).</summary>
    public string? Extra { get; set; }
}

/// <summary>Partition.</summary>
public sealed class LinuxPartition
{
    /// <summary>Point de montage (<c>/</c>, <c>/home</c>) ; <c>swap</c> pour l'espace d'échange.</summary>
    public string Mount { get; set; } = string.Empty;

    /// <summary>Taille en Mo ; null = tout le reste.</summary>
    public int? Megabytes { get; set; }

    /// <summary>Système de fichiers ; null = celui de la racine.</summary>
    public string? FileSystem { get; set; }

    /// <summary>Garde le contenu existant.</summary>
    public bool Keep { get; set; }
}
