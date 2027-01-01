using Ntlike.Core.Presets;

namespace Ntlike.Core.Inventory;

/// <summary>Service ou pilote de service inscrit dans la ruche SYSTEM d'une image.</summary>
public sealed record ImageServiceInfo(string Name)
{
    /// <summary>Nom affiché dans la langue de l'image, ou null s'il est introuvable.</summary>
    public string? DisplayName { get; init; }

    public string? Description { get; init; }

    /// <summary>Mode de démarrage ; null s'il est absent.</summary>
    public ServiceStartMode? StartMode { get; init; }

    /// <summary>Pilote de noyau ou de système de fichiers (et non programme).</summary>
    public bool IsDriver { get; init; }

    /// <summary>Modèle de service créé pour chaque utilisateur.</summary>
    public bool IsPerUser { get; init; }

    public string? ImagePath { get; init; }

    /// <summary>Bibliothèque chargée par svchost.exe (<c>Parameters\ServiceDll</c>).</summary>
    public string? ServiceDll { get; init; }

    /// <summary>Type natif (<c>Type</c>) : 0x1 noyau, 0x2 système de fichiers, 0x10 processus propre, 0x20 processus partagé, 0x40 par utilisateur.</summary>
    public int? Type { get; init; }

    /// <summary>Compte d'exécution (<c>ObjectName</c>).</summary>
    public string? Account { get; init; }

    /// <summary>Groupe de démarrage.</summary>
    public string? Group { get; init; }

    /// <summary>Services ou pilotes requis (<c>DependOnService</c>).</summary>
    public IReadOnlyList<string> Dependencies { get; init; } = [];

    /// <summary>Groupes dont un service au moins doit démarrer avant (<c>DependOnGroup</c>).</summary>
    public IReadOnlyList<string> GroupDependencies { get; init; } = [];

    /// <summary>Pilotes (.inf) qui installent ce service (<c>Owners</c>).</summary>
    public IReadOnlyList<string> Owners { get; init; } = [];

    /// <summary>Démarré ou arrêté par des déclencheurs (<c>TriggerInfo</c>).</summary>
    public bool HasTriggers { get; init; }
}

/// <summary>Tâche planifiée d'une image.</summary>
/// <param name="Path">Chemin complet (ex. <c>\Microsoft\Windows\Defrag\ScheduledDefrag</c>).</param>
public sealed record ImageTaskInfo(string Path)
{
    public bool Enabled { get; init; } = true;

    public string? Description { get; init; }

    public string? Author { get; init; }

    /// <summary>Programme ou gestionnaire COM lancé.</summary>
    public string? Action { get; init; }

    /// <summary>Déclencheurs actifs, en clair.</summary>
    public IReadOnlyList<string> Triggers { get; init; } = [];

    /// <summary>Compte ou groupe d'exécution (nom ou SID).</summary>
    public string? Account { get; init; }

    public bool IsHidden { get; init; }

    /// <summary>Identifiant dans le cache du registre (<c>TaskCache\Tasks</c>) ; null si la tâche n'y est pas inscrite.</summary>
    public string? Id { get; init; }

    /// <summary>La définition XML existe (<c>Windows\System32\Tasks</c>).</summary>
    public bool HasDefinitionFile { get; init; }
}

/// <summary>Application système (<c>Windows\SystemApps</c>, ou autre dossier inscrit dans <c>InboxApplications</c>).</summary>
/// <param name="FolderName">Nom du dossier (le plus souvent le nom de famille du paquet), motif de <c>components.removeSystemApps</c>.</param>
public sealed record ImageSystemAppInfo(string FolderName)
{
    /// <summary>Nom complet du paquet inscrit, ou null s'il ne l'est pas.</summary>
    public string? PackageFullName { get; init; }

    /// <summary>Dossier relatif à la racine de l'image ; null s'il n'existe pas.</summary>
    public string? RelativePath { get; init; }

    public string? DisplayName { get; init; }

    public string? Version { get; init; }

    public long? SizeBytes { get; init; }

    /// <summary>Applications du manifeste d'un composant au nom codé (<see cref="ShellPart"/>), sinon vide.</summary>
    public IReadOnlyList<string> Applications { get; init; } = [];
}

/// <summary>Paquet du magasin de composants, masqués compris (ruche SOFTWARE).</summary>
public sealed record ImageCbsPackageInfo(string Identity)
{
    /// <summary>État d'un paquet installé.</summary>
    public const int InstalledState = 112;

    /// <summary>État où DISM laisse souvent un paquet ajouté à une image : le premier démarrage finit de l'installer.</summary>
    public const int InstallPendingState = 96;

    /// <summary>État (<c>CurrentState</c>) : 112 = installé, 96 = installation à finir au démarrage.</summary>
    public int? State { get; init; }

    /// <summary>Paquet que <c>dism /Get-Packages</c> ne montre pas (<c>Visibility</c> = 2).</summary>
    public bool IsHidden { get; init; }

    /// <summary>Paquet déclaré permanent (sous-clé <c>Owners</c>).</summary>
    public bool IsPermanent { get; init; }

    public DateTimeOffset? InstalledAt { get; init; }

    /// <summary>Article d'une mise à jour, que donne le manifeste du paquet (<c>Windows\servicing\Packages</c>).</summary>
    public int? Kb { get; init; }

    /// <summary>Paquet que l'image a : installé, ou à finir au premier démarrage.</summary>
    public bool IsInstalled => State is InstalledState or InstallPendingState;
}

/// <summary>Pilote du magasin de pilotes d'une image, fournis avec Windows compris.</summary>
/// <param name="InfName">Nom du .inf d'origine.</param>
public sealed record ImageDriverInfo(string InfName)
{
    /// <summary>Nom publié (<c>oem12.inf</c>) d'un pilote tiers ; null pour un pilote fourni avec Windows.</summary>
    public string? PublishedName { get; init; }

    public bool IsInbox => PublishedName is null;

    /// <summary>Dossier du paquet dans <c>DriverStore\FileRepository</c>.</summary>
    public string? PackageFolder { get; init; }

    /// <summary>Version retenue par Windows quand le magasin en contient plusieurs du même .inf.</summary>
    public bool IsActive { get; init; } = true;

    public string? ClassName { get; init; }

    public string? Provider { get; init; }

    public string? Version { get; init; }

    public DateOnly? Date { get; init; }

    public string? Architecture { get; init; }

    public long? SizeBytes { get; init; }
}

/// <summary>Fichier ou dossier d'une image montée.</summary>
/// <param name="RelativePath">Chemin relatif à la racine de l'image.</param>
public sealed record ImageFileInfo(string RelativePath)
{
    public string Name => RelativePath[(RelativePath.LastIndexOf('\\') + 1)..];

    public bool IsDirectory { get; init; }

    /// <summary>Jonction ou lien symbolique : sa cible n'est jamais parcourue.</summary>
    public bool IsLink { get; init; }

    public long? SizeBytes { get; init; }

    public DateTimeOffset? ModifiedAt { get; init; }

    public bool IsHidden { get; init; }

    public bool IsSystem { get; init; }
}

/// <summary>Valeur d'une clé de registre hors ligne.</summary>
/// <param name="Name">Nom ; null pour la valeur par défaut.</param>
public sealed record OfflineRegistryValue(string? Name, Registry.RegistryValueType Type, string Data)
{
    /// <summary>Type natif (<c>REG_*</c>) ; un type sans équivalent donne <see cref="Registry.RegistryValueType.Binary"/>.</summary>
    public int? RawType { get; init; }
}

/// <summary>Contenu d'une clé de registre hors ligne.</summary>
/// <param name="Key">Clé « en ligne » (ex. <c>HKLM\SOFTWARE\Microsoft</c>).</param>
public sealed record OfflineRegistryKey(string Key, IReadOnlyList<string> SubKeys, IReadOnlyList<OfflineRegistryValue> Values);

/// <summary>Fichier de ruche d'une image.</summary>
/// <param name="Kind">Ruche.</param>
/// <param name="RelativePath">Chemin relatif à la racine de l'image.</param>
public sealed record ImageHiveInfo(Registry.OfflineHiveKind Kind, string RelativePath)
{
    /// <summary>État à l'ouverture ; null si la ruche est illisible (<see cref="Error"/>).</summary>
    public Hives.RegistryHiveState? State { get; init; }

    public long SizeBytes { get; init; }

    public string? Error { get; init; }
}
