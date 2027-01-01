using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Imaging;
using Ntlike.Core.Security;

namespace Ntlike.Core.Presets;

/// <summary>Disposition de disque appliquée par le programme d'installation (passe windowsPE).</summary>
public enum DiskLayoutKind
{
    /// <summary>Aucune : le partitionnement est laissé à l'utilisateur.</summary>
    None,

    /// <summary>UEFI/GPT : EFI (FAT32), MSR, Windows.</summary>
    UefiGpt,

    /// <summary>UEFI/GPT avec partition de récupération (WinRE).</summary>
    UefiGptWithRecovery,

    /// <summary>BIOS/MBR : partition système réservée + Windows.</summary>
    BiosMbr,

    /// <summary>BIOS/MBR avec partition de récupération (WinRE, type 0x27) : récupération, système réservée, Windows.</summary>
    BiosMbrWithRecovery,
}

/// <summary>Stratégie de nommage des ordinateurs.</summary>
public enum ComputerNameMode
{
    /// <summary>Nom aléatoire généré par Windows (<c>*</c>).</summary>
    Random,

    /// <summary>Nom fixe (<see cref="UnattendOptions.ComputerName"/>).</summary>
    Fixed,

    /// <summary>Nom demandé pendant l'installation ; <see cref="UnattendOptions.ComputerName"/> est proposé.</summary>
    Prompt,

    /// <summary>Modèle calculé après l'installation, ex. <c>PC-{SERIAL:8}</c>, <c>LAB-{MAC:6}</c>, <c>WS-{RANDOM:5}</c>.</summary>
    Pattern,
}

/// <summary>Carte réseau dont l'adresse donne le nom de l'ordinateur (jeton <c>{MAC}</c>).</summary>
public enum ComputerNameAddress
{
    /// <summary>Carte filaire intégrée d'abord, puis Wi-Fi intégré, puis adaptateur USB ; à égalité, une carte connectée.</summary>
    BuiltInWiredFirst,

    /// <summary>Carte filaire intégrée seulement.</summary>
    BuiltInWiredOnly,

    /// <summary>N'importe quelle carte connectée, station d'accueil comprise.</summary>
    AnyConnected,

    /// <summary>Adresse principale de l'hôte FOG, déposée sur le poste au déploiement ; à défaut, carte filaire intégrée.</summary>
    FogHost,
}

/// <summary>Conduite à tenir quand l'identifiant demandé par le modèle de nom manque.</summary>
public enum ComputerNameFallback
{
    /// <summary>L'autre identifiant (numéro de série ou adresse), sinon des caractères aléatoires.</summary>
    OtherIdentifier,

    /// <summary>Aucun : l'ordinateur n'est pas renommé et sa jonction au domaine attend.</summary>
    None,
}

/// <summary>Valeur de <c>ProtectYourPC</c> (paramètres de confidentialité/mises à jour proposés à l'OOBE).</summary>
public enum ProtectYourPcLevel
{
    /// <summary>1 : paramètres recommandés.</summary>
    Recommended = 1,

    /// <summary>2 : mises à jour de sécurité uniquement.</summary>
    UpdatesOnly = 2,

    /// <summary>3 : désactivé (aucun envoi automatique).</summary>
    Off = 3,
}

/// <summary>Options du fichier de réponses Windows.</summary>
public sealed class UnattendOptions
{
    public bool Enabled { get; set; }

    /// <summary>Architecture des composants ; null = déduite de l'image.</summary>
    public ImageArchitecture? Architecture { get; set; }

    // ----- Langue et région -----
    public string UILanguage { get; set; } = "fr-FR";

    /// <summary>Clavier (ex. <c>040c:0000040c</c> pour Français (France) AZERTY).</summary>
    public string InputLocale { get; set; } = "040c:0000040c";

    public string SystemLocale { get; set; } = "fr-FR";

    public string UserLocale { get; set; } = "fr-FR";

    /// <summary>Identifiant Windows du fuseau horaire.</summary>
    public string TimeZone { get; set; } = "Romance Standard Time";

    // ----- Installation (windowsPE) -----
    public bool AcceptEula { get; set; } = true;

    /// <summary>Clé de produit (installation ou KMS/GVLK). Null = aucune.</summary>
    public string? ProductKey { get; set; }

    /// <summary>Sélection de l'édition par index (<c>/IMAGE/INDEX</c>).</summary>
    public int? EditionIndex { get; set; }

    /// <summary>Sélection de l'édition par nom (<c>/IMAGE/NAME</c>).</summary>
    public string? EditionName { get; set; }

    /// <summary>
    /// Sans clé fournie, insère pour une édition Windows Server sélectionnée la clé client KMS (GVLK) publiée par Microsoft
    /// (catalogue <c>product-keys.json</c>) ; l'activation nécessite alors un serveur KMS. Les éditions clientes reçoivent
    /// une clé vide (le programme d'installation ne demande pas de clé).
    /// </summary>
    public bool AutoProductKey { get; set; } = true;

    public DiskLayoutKind DiskLayout { get; set; } = DiskLayoutKind.None;

    /// <summary>Disque cible quand <see cref="TargetDisk"/> choisit par numéro.</summary>
    public int DiskId { get; set; }

    /// <summary>
    /// Règle qui choisit le disque effacé. Autre qu'un simple numéro, un script du fichier de réponses choisit le disque et
    /// installe l'image ; sans disque certain, l'installation de Windows le demande.
    /// </summary>
    public TargetDiskOptions TargetDisk { get; set => field = value ?? new(); } = new();

    /// <summary>Efface le disque cible (indispensable avec une disposition automatique).</summary>
    public bool WipeDisk { get; set; } = true;

    public int EfiPartitionSizeMb { get; set; } = 300;

    public int RecoveryPartitionSizeMb { get; set; } = 1024;

    /// <summary>Taille (Mo) de la partition système active des dispositions BIOS/MBR.</summary>
    public int SystemPartitionSizeMb { get; set; } = 500;

    /// <summary>Contourne les vérifications matérielles de Windows 11 (TPM, Secure Boot, RAM, CPU, stockage) via LabConfig.</summary>
    public bool BypassHardwareRequirements { get; set; }

    /// <summary>Désactive la mise à jour dynamique pendant l'installation.</summary>
    public bool DisableDynamicUpdate { get; set; }

    /// <summary>Dossiers de pilotes chargés pendant l'installation (ex. contrôleur de stockage).</summary>
    public List<string> WinPEDriverPaths { get; set; } = new();

    // ----- Spécialisation -----
    public ComputerNameMode ComputerNameMode { get; set; } = ComputerNameMode.Random;

    /// <summary>Nom fixe, modèle, ou texte proposé (nom ou modèle, facultatif), selon <see cref="ComputerNameMode"/>.</summary>
    public string? ComputerName { get; set; }

    /// <summary>Modèle : carte dont l'adresse remplace <c>{MAC}</c>.</summary>
    public ComputerNameAddress ComputerNameAddress { get; set; } = ComputerNameAddress.BuiltInWiredFirst;

    /// <summary>Modèle : adresses ou préfixes de constructeur jamais utilisés pour le nom (stations d'accueil, adaptateurs USB), ex. <c>00:50:B6</c>.</summary>
    public List<string> ComputerNameIgnoredAddresses { get; set; } = new();

    /// <summary>Modèle : nom de repli quand l'identifiant demandé manque.</summary>
    public ComputerNameFallback ComputerNameFallback { get; set; } = ComputerNameFallback.OtherIdentifier;

    public string? RegisteredOwner { get; set; }

    public string? RegisteredOrganization { get; set; }

    /// <summary>Copie le profil de l'administrateur personnalisé vers le profil par défaut (scénario sysprep).</summary>
    public bool CopyProfile { get; set; }

    public bool EnableRemoteDesktop { get; set; }

    /// <summary>Exige l'authentification au niveau du réseau (NLA) pour le Bureau à distance (recommandé, en particulier pour les postes d'un domaine).</summary>
    public bool RemoteDesktopRequireNla { get; set; } = true;

    /// <summary>Désactive le contrôle de compte d'utilisateur (déconseillé).</summary>
    public bool DisableUac { get; set; }

    public bool SkipAutoActivation { get; set; }

    public bool DisableCeip { get; set; } = true;

    // ----- Généralisation (scénario sysprep) -----

    /// <summary>Conserve les pilotes de périphériques installés lors de la généralisation (<c>PersistAllDeviceInstalls</c>) : matériel identique uniquement.</summary>
    public bool PersistAllDeviceInstalls { get; set; }

    /// <summary>Conserve les périphériques absents lors de la généralisation (<c>DoNotCleanUpNonPresentDevices</c>), avec <see cref="PersistAllDeviceInstalls"/>.</summary>
    public bool DoNotCleanUpNonPresentDevices { get; set; }

    /// <summary>Ne réinitialise pas l'état d'activation lors de la généralisation (<c>SkipRearm</c>) : itérations de laboratoire uniquement, jamais en production.</summary>
    public bool SkipRearm { get; set; }

    // ----- OOBE -----
    public bool HideEulaPage { get; set; } = true;

    public bool HideOemRegistration { get; set; } = true;

    public bool HideOnlineAccountScreens { get; set; } = true;

    /// <summary>
    /// Masque la page de connexion à un réseau, qui arrête l'installation d'un poste sans réseau ; null = si un compte est fourni
    /// (<see cref="Unattend.UnattendAccounts.AreProvided"/>).
    /// </summary>
    public bool? HideWirelessSetup { get; set; }

    public bool HideLocalAccountScreen { get; set; } = true;

    public ProtectYourPcLevel ProtectYourPc { get; set; } = ProtectYourPcLevel.Off;

    /// <summary>Permet de terminer l'OOBE sans connexion Internet (BypassNRO ; efficacité variable selon la build).</summary>
    public bool BypassNetworkRequirement { get; set; }

    public List<LocalAccount> LocalAccounts { get; set; } = new();

    /// <summary>Mot de passe du compte Administrateur intégré.</summary>
    public SecretValue? AdministratorPassword { get; set; }

    /// <summary>Active le compte Administrateur intégré (désactivé par défaut par Windows).</summary>
    public bool EnableBuiltInAdministrator { get; set; }

    public AutoLogonOptions AutoLogon { get; set; } = new();

    /// <summary>Commandes exécutées dans Windows PE (passe windowsPE).</summary>
    public List<UnattendCommand> WinPECommands { get; set; } = new();

    /// <summary>Commandes exécutées en SYSTEM pendant la passe specialize.</summary>
    public List<UnattendCommand> SpecializeCommands { get; set; } = new();

    /// <summary>Commandes exécutées à la première ouverture de session (FirstLogonCommands).</summary>
    public List<UnattendCommand> FirstLogonCommands { get; set; } = new();

    // ----- Placement -----

    /// <summary>Copie le fichier dans l'image (<c>Windows\Panther\unattend.xml</c>).</summary>
    public bool EmbedInImage { get; set; }

    /// <summary>Supprime les fichiers de réponses déjà dans l'image, même si aucun n'est généré.</summary>
    public bool RemoveExisting { get; set; }

    /// <summary>Écrit <c>autounattend.xml</c> à la racine du support (ISO/clé USB).</summary>
    public bool WriteToMedia { get; set; } = true;

    /// <summary>Utilise ce fichier de réponses tel quel au lieu d'en générer un.</summary>
    public string? CustomAnswerFile { get; set; }

    /// <summary>Fragments XML ajoutés au fichier généré : n'importe quel composant, dans n'importe quelle passe.</summary>
    public List<UnattendFragment> Fragments { get; set; } = new();

    /// <summary>Masque les mots de passe des comptes (PlainText=false, encodage base64). Ce n'est pas un chiffrement.</summary>
    public bool HidePasswords { get; set; } = true;
}

public sealed class LocalAccount
{
    public string Name { get; set; } = string.Empty;

    public string? DisplayName { get; set; }

    public string? Description { get; set; }

    public SecretValue? Password { get; set; }

    /// <summary>Membre du groupe Administrateurs (sinon Utilisateurs).</summary>
    public bool IsAdministrator { get; set; } = true;
}

public sealed class AutoLogonOptions
{
    public bool Enabled { get; set; }

    public string? Username { get; set; }

    public SecretValue? Password { get; set; }

    public int LogonCount { get; set; } = 1;

    public string? Domain { get; set; }
}

/// <summary>Commande insérée dans le fichier de réponses.</summary>
public sealed class UnattendCommand
{
    public bool Enabled { get; set; } = true;

    public int Order { get; set; }

    public string CommandLine { get; set; } = string.Empty;

    public string? Description { get; set; }

    /// <summary>FirstLogonCommands uniquement.</summary>
    public bool RequiresUserInput { get; set; }

    /// <summary>RunSynchronous (specialize) : <c>Never</c>, <c>Always</c> ou <c>OnRequest</c>. Null = non précisé.</summary>
    public string? WillReboot { get; set; }
}

/// <summary>Passe de configuration de Windows.</summary>
public enum UnattendPass
{
    WindowsPE,
    OfflineServicing,
    Generalize,
    Specialize,
    AuditSystem,
    AuditUser,
    OobeSystem,
}

/// <summary>Fragment ajouté au fichier de réponses : un ou plusieurs éléments <c>&lt;component&gt;</c>.</summary>
public sealed class UnattendFragment
{
    public string Name { get; set; } = string.Empty;

    public UnattendPass Pass { get; set; } = UnattendPass.Specialize;

    /// <summary>Éléments <c>&lt;component&gt;</c>, fusionnés avec ceux du fichier généré.</summary>
    public string Xml { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;
}
