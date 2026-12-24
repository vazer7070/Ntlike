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

/// <summary>Répartition des données entre plusieurs disques.</summary>
public enum LinuxRaid
{
    None,

    /// <summary>Réparties, sans copie.</summary>
    Raid0,

    /// <summary>Copiées sur chaque disque.</summary>
    Raid1,

    Raid5,

    Raid6,

    Raid10,
}

/// <summary>Partitions de démarrage créées.</summary>
public enum LinuxFirmware
{
    /// <summary>Celles qu'il faut au poste.</summary>
    Automatic,

    Uefi,

    Bios,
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

    /// <summary>
    /// Variante installée ; null = celle par défaut de l'image. Installeur Debian : tâches séparées par des virgules (<c>standard, ssh-server</c>),
    /// <c>minimal</c> = aucune ; ubiquity : <c>minimal</c>.
    /// </summary>
    public string? Variant { get; set; }

    public LinuxDiskLayout Layout { get; set; } = LinuxDiskLayout.WholeDisk;

    /// <summary>Disque : <c>largest</c>, <c>smallest</c>, <c>ssd</c>, chemin (<c>/dev/nvme0n1</c>), modèle ou numéro de série avec <c>*</c>.</summary>
    public string Disk { get; set; } = "largest";

    /// <summary>Autres disques, dans l'ordre, choisis par les mêmes règles : ils agrandissent le groupe LVM ou forment le RAID.</summary>
    public List<string> MoreDisks { get; set; } = new();

    /// <summary>RAID logiciel sur tous les disques choisis.</summary>
    public LinuxRaid Raid { get; set; }

    /// <summary>Garde ce que contient le disque et s'installe dans la plus grande place libre.</summary>
    public bool KeepExisting { get; set; }

    /// <summary>Partitions de démarrage : UEFI, BIOS, ou celles du poste.</summary>
    public LinuxFirmware Firmware { get; set; }

    /// <summary>Taille de la partition EFI en Mo ; null = 512.</summary>
    public int? EfiMegabytes { get; set; }

    /// <summary>Taille de <c>/boot</c> à part, en Mo ; 0 = aucune, null = seulement s'il en faut une (chiffrement, ou « / » que le chargeur ne lit pas).</summary>
    public int? BootMegabytes { get; set; }

    /// <summary>Disque ou partition du chargeur de démarrage ; <c>none</c> = aucun, null = le disque du système.</summary>
    public string? Bootloader { get; set; }

    /// <summary>Copie le chargeur au chemin de secours de l'UEFI (<c>EFI/BOOT/BOOTX64.EFI</c>) : le disque démarre sur un autre poste.</summary>
    public bool RemovableBootloader { get; set; }

    /// <summary>Système de fichiers de la racine : <c>ext4</c>, <c>xfs</c>, <c>btrfs</c>, <c>zfs</c>.</summary>
    public string FileSystem { get; set; } = "ext4";

    /// <summary>Taille de l'espace d'échange en Mo ; 0 = aucun, null = choix de l'installeur.</summary>
    public int? SwapMegabytes { get; set; }

    /// <summary>Phrase de passe du chiffrement du disque ; null = non chiffré.</summary>
    public SecretValue? DiskPassphrase { get; set; }

    /// <summary>Seconde phrase de passe du disque, gardée par l'administrateur.</summary>
    public SecretValue? RecoveryPassphrase { get; set; }

    /// <summary>Le TPM du poste ouvre le disque chiffré ; la phrase de passe reste valable.</summary>
    public bool Tpm { get; set; }

    /// <summary>Remplit d'abord le disque chiffré de données aléatoires : des heures sur un grand disque.</summary>
    public bool EraseDisk { get; set; }

    /// <summary>Nom du groupe LVM ; null = choix de l'installeur.</summary>
    public string? VolumeGroup { get; set; }

    /// <summary>Partitions, dans l'ordre, pour <see cref="LinuxDiskLayout.Custom"/>.</summary>
    public List<LinuxPartition> Partitions { get; set; } = new();

    /// <summary>Installe les mises à jour pendant l'installation ; null = choix de l'installeur.</summary>
    public bool? Updates { get; set; }

    /// <summary>Installe les pilotes propriétaires et les codecs.</summary>
    public bool ThirdParty { get; set; }

    /// <summary>Miroir employé par l'installeur ; null = celui de <c>linux.repositories</c>, sinon le choix de l'installeur.</summary>
    public string? Mirror { get; set; }

    /// <summary>Proxy de l'installeur ; null = celui de <c>linux.network</c>.</summary>
    public string? Proxy { get; set; }

    /// <summary>L'installeur ne cherche aucun paquet sur le réseau (<c>true</c>) ou en prend sur un miroir (<c>false</c>) ; null = selon l'image.</summary>
    public bool? Offline { get; set; }

    /// <summary>Le compte est créé par l'utilisateur au premier démarrage.</summary>
    public bool Oem { get; set; }

    /// <summary>
    /// Écrans gardés, avec la réponse déjà remplie : <c>storage</c>, <c>identity</c>, <c>network</c>, <c>locale</c>, <c>keyboard</c>…, ou nom
    /// d'une question de l'installeur Debian (<c>netcfg/get_hostname</c>).
    /// </summary>
    public List<string> Questions { get; set; } = new();

    /// <summary>Commandes exécutées par l'installeur avant le partitionnement.</summary>
    public List<string> CommandsBefore { get; set; } = new();

    /// <summary>Commandes exécutées par l'installeur à la fin ; le système installé est dans <c>/target</c> (Fedora, Red Hat : <c>/mnt/sysimage</c> ; openSUSE, SUSE, Arch : <c>/mnt</c>).</summary>
    public List<string> CommandsAfter { get; set; } = new();

    /// <summary>Paquets retirés du support de l'installeur Debian ; <c>*</c> accepté.</summary>
    public List<string> RemoveFromMedia { get; set; } = new();

    public LinuxInstallEnd End { get; set; } = LinuxInstallEnd.Restart;

    /// <summary>Fichier de réponses complet, à la place de celui de NTLike.</summary>
    public string? AnswerFile { get; set; }

    /// <summary>Lignes ajoutées telles quelles au fichier de réponses (YAML, preseed ou kickstart selon l'image) ; objet JSON pour Agama et archinstall, sections XML pour AutoYaST.</summary>
    public string? Extra { get; set; }

    /// <summary>Autres installations proposées dans le menu, chacune avec ses différences.</summary>
    public List<LinuxInstallProfile> Profiles { get; set; } = new();

    /// <summary>Copie dont chaque propriété peut être remplacée ; les listes sont partagées.</summary>
    internal LinuxInstallOptions Copy() => (LinuxInstallOptions)MemberwiseClone();
}

/// <summary>Installation de plus dans le menu : les réglages de la première, sauf ceux donnés ici.</summary>
public sealed class LinuxInstallProfile
{
    /// <summary>Titre dans le menu.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Nom de l'ordinateur.</summary>
    public string? HostName { get; set; }

    public string? Variant { get; set; }

    public LinuxDiskLayout? Layout { get; set; }

    public string? Disk { get; set; }

    public string? FileSystem { get; set; }

    /// <summary>Partitions ; vide = celles de la première installation.</summary>
    public List<LinuxPartition> Partitions { get; set; } = new();

    public LinuxInstallEnd? End { get; set; }

    /// <summary>Fichier de réponses complet.</summary>
    public string? AnswerFile { get; set; }

    /// <summary>Lignes ajoutées au fichier de réponses, à la place de celles de la première installation.</summary>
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

    /// <summary>Garde le contenu existant ; <see cref="Device"/> dit de quelle partition.</summary>
    public bool Keep { get; set; }

    /// <summary>
    /// Partition existante employée : numéro (<c>3</c>) sur son disque ; étiquette, UUID ou chemin (<c>/dev/sdb1</c>), sur n'importe lequel ;
    /// null = nouvelle.
    /// </summary>
    public string? Device { get; set; }

    /// <summary>Nom du volume logique ; null = d'après le point de montage.</summary>
    public string? Name { get; set; }

    /// <summary>Étiquette du système de fichiers.</summary>
    public string? Label { get; set; }

    /// <summary>Options de montage (<c>noatime,nodev</c>).</summary>
    public string? Options { get; set; }

    /// <summary>Numéro du disque choisi, à partir de 1 : le principal, puis les autres dans l'ordre.</summary>
    public int Disk { get; set; } = 1;

    /// <summary>Dans le groupe LVM ; null = oui si le disque est chiffré ou si <see cref="LinuxInstallOptions.VolumeGroup"/> est donné.</summary>
    public bool? Lvm { get; set; }
}
