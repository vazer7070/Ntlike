using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Security;

namespace Ntlike.Core.Presets;

/// <summary>Publication sur le serveur FOG par son API : rien n'est à ressaisir dans l'interface de FOG.</summary>
public sealed class FogPublishOptions
{
    /// <summary>Publie à la fin de la construction.</summary>
    public bool Enabled { get; set; }

    /// <summary>Crée ou met à jour la définition de l'image.</summary>
    public bool CreateImage { get; set; } = true;

    /// <summary>Crée ou met à jour les snapins des logiciels de post-installation, fichiers compris.</summary>
    public bool UploadSnapins { get; set; }

    /// <summary>Envoie le WinPE du kit réseau et crée son entrée dans le menu PXE.</summary>
    public bool UploadWinPE { get; set; }

    /// <summary>Écrit les valeurs Active Directory par défaut de FOG d'après <c>domain</c>.</summary>
    public bool ActiveDirectoryDefaults { get; set; }

    /// <summary>Groupes FOG créés s'ils manquent ; leurs hôtes reçoivent l'image et les snapins.</summary>
    public List<string> Groups { get; set; } = new();

    /// <summary>Arguments du noyau de FOG donnés à ces groupes et à chacun de leurs hôtes, qui n'appliquent pas ceux du groupe ; null = inchangés.</summary>
    public string? GroupKernelArguments { get; set; }

    /// <summary>
    /// Règle du disque des hôtes de ces groupes, traduite pour FOG (<see cref="FogTargetDisk"/>) ; par numéro, rien ne change : FOG prend
    /// le premier disque interne.
    /// </summary>
    public TargetDiskOptions TargetDisk { get; set => field = value ?? new(); } = new();

    /// <summary>Donne aux hôtes de ces groupes la jonction au domaine de <c>domain</c>, faite par le client FOG.</summary>
    public bool GroupActiveDirectory { get; set; }

    /// <summary>
    /// Compte de l'interface web de FOG. Il sert à ce que l'API ne permet pas : envoyer un WinPE et donner des groupes à un
    /// profil d'inscription.
    /// </summary>
    public string? UserName { get; set; }

    /// <summary>Mot de passe de <see cref="UserName"/>.</summary>
    public SecretValue? Password { get; set; }
}

/// <summary>
/// Profil d'inscription de FOG : un poste inconnu qui démarre par le réseau s'inscrit, reçoit son nom, ses groupes et l'image,
/// puis se déploie sans intervention.
/// </summary>
public sealed class FogRegistrationOptions
{
    /// <summary>Crée ou met à jour le profil pendant la publication.</summary>
    public bool Enabled { get; set; }

    /// <summary>Identifiant du profil (minuscules, chiffres et tirets).</summary>
    public string Slug { get; set; } = "ntlike";

    /// <summary>Nom du profil ; null = nom du preset.</summary>
    public string? Name { get; set; }

    /// <summary>
    /// Nom des postes : <c>{SYSSERIAL}</c> = numéro de série, <c>***</c> = numéro à trois chiffres. Avec l'extension
    /// (<see cref="Plugin"/>), aussi les mots de Windows : <c>UC{MAC:12}</c>, <c>PC-{SERIAL:8}</c>.
    /// </summary>
    public string NameMask { get; set; } = "PC-{SYSSERIAL}";

    /// <summary>Premier numéro d'un nom numéroté.</summary>
    public int NextNumber { get; set; } = 1;

    /// <summary>Déploie l'image aussitôt après l'inscription.</summary>
    public bool DeployImmediately { get; set; } = true;

    /// <summary>Entrée du profil dans le menu PXE des postes non inscrits.</summary>
    public bool AddMenuEntry { get; set; } = true;

    /// <summary>Entrée choisie par défaut : un poste inconnu se déploie sans aucune touche.</summary>
    public bool DefaultForUnknownHosts { get; set; }

    /// <summary>Groupes rejoints par le poste.</summary>
    public List<string> Groups { get; set; } = new();

    /// <summary>Enregistre sur l'hôte la clé de produit lue dans son firmware.</summary>
    public bool UseFirmwareProductKey { get; set; }

    /// <summary>Clé de produit à enregistrer sur l'hôte. FOG n'accepte que celle du firmware (<see cref="UseFirmwareProductKey"/>).</summary>
    public string? ProductKey { get; set; }

    /// <summary>Extension du serveur FOG qui finit l'inscription : nom, domaine, unité d'organisation, disque.</summary>
    public FogRegistrationPluginOptions Plugin { get; set; } = new();

    /// <summary>
    /// Usage de l'identité SMBIOS à l'inscription (<c>FOG_HOST_IDENTIFY_SMBIOS</c>) ; null = réglage du serveur inchangé. Avec
    /// <see cref="FogSmbiosIdentity.Register"/>, un ordinateur neuf branché sur un dock déjà connu s'inscrit quand même.
    /// </summary>
    public FogSmbiosIdentity? SmbiosIdentity { get; set; }
}

/// <summary>Ce que FOG fait du numéro de série et de l'identifiant du firmware d'un poste.</summary>
public enum FogSmbiosIdentity
{
    /// <summary>Ignorés : seule l'adresse MAC compte.</summary>
    Off,

    /// <summary>Désaccords écrits dans le journal, sans effet (valeur d'origine de FOG).</summary>
    Log,

    /// <summary>Un ordinateur reconnu par son firmware garde son hôte, quel que soit le dock.</summary>
    Enforce,

    /// <summary>Comme <see cref="Enforce"/>, et un ordinateur neuf sur un dock déjà connu s'inscrit à part.</summary>
    Register,
}

/// <summary>
/// Extension « ntlike » de FOG : à l'inscription automatique d'un poste du preset, elle calcule son nom avec les mots de Windows et
/// complète l'hôte. Elle s'installe par l'accès SSH (<see cref="FogOptions.Ssh"/>) et ne contient aucun secret.
/// </summary>
public sealed class FogRegistrationPluginOptions
{
    /// <summary>Installe et active l'extension pendant la publication.</summary>
    public bool Enabled { get; set; }

    /// <summary>Images dont les postes sont concernés, en plus de celle du preset.</summary>
    public List<string> Images { get; set; } = new();

    /// <summary>Groupes dont les postes sont concernés, en plus de ceux de l'inscription.</summary>
    public List<string> Groups { get; set; } = new();

    /// <summary>
    /// Donne au poste le domaine et l'unité d'organisation de <c>domain</c>, quand la jonction est faite par le client FOG. Le compte
    /// est celui des réglages de FOG.
    /// </summary>
    public bool JoinDomain { get; set; } = true;

    /// <summary>Le client FOG applique le nom et le domaine même si une session est ouverte.</summary>
    public bool Enforce { get; set; } = true;

    /// <summary>Disque principal du poste pour FOS (<c>/dev/nvme0n1</c>) ; null = règle de la publication (<see cref="FogPublishOptions.TargetDisk"/>).</summary>
    public string? PrimaryDisk { get; set; }
}

/// <summary>Comportement du menu PXE de FOG. Une valeur null laisse le réglage du serveur.</summary>
public sealed class FogMenuOptions
{
    /// <summary>Applique ces réglages pendant la publication.</summary>
    public bool Enabled { get; set; }

    /// <summary>Durée d'affichage du menu, en secondes.</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>Menu masqué ; une touche l'affiche.</summary>
    public bool? Hidden { get; set; }

    /// <summary>Durée d'attente de la touche quand le menu est masqué, en secondes.</summary>
    public int? HiddenTimeoutSeconds { get; set; }

    /// <summary>Aucun menu pour un poste inscrit : sans tâche, il démarre directement sur son disque.</summary>
    public bool? NoMenu { get; set; }

    /// <summary>Méthode de démarrage sur le disque en BIOS (ex. <c>sanboot</c>, <c>grub</c>, <c>exit</c>).</summary>
    public string? BiosExitType { get; set; }

    /// <summary>Méthode de démarrage sur le disque en UEFI (ex. <c>refind_efi</c>, <c>exit</c>).</summary>
    public string? EfiExitType { get; set; }

    /// <summary>Entrée par défaut du menu (nom de l'entrée) ; null = inchangée.</summary>
    public string? DefaultEntry { get; set; }
}

/// <summary>Façon de faire l'image FOG.</summary>
public enum FogCaptureMethod
{
    /// <summary>Une machine Hyper-V jetable démarre par le réseau et FOG capture son disque.</summary>
    Machine,

    /// <summary>Le système Linux qui construit écrit lui-même l'image FOG, envoyée au serveur par SSH.</summary>
    Direct,
}

/// <summary>
/// Image FOG faite à la fin de la construction : l'image personnalisée est mise sur un disque virtuel, capturé par FOG ou converti
/// directement. Le système n'a jamais démarré : ni sysprep, ni préparation à la main.
/// </summary>
public sealed class FogCaptureOptions
{
    /// <summary>Fait l'image FOG à la fin de la construction.</summary>
    public bool Enabled { get; set; }

    /// <summary>Façon de faire ; null = <see cref="FogCaptureMethod.Machine"/> pour Windows, <see cref="FogCaptureMethod.Direct"/> pour Linux.</summary>
    public FogCaptureMethod? Method { get; set; }

    /// <summary>
    /// Méthode directe : accès SSH au nœud de stockage qui garde l'image, quand ce n'est pas le serveur FOG. Sans hôte, l'adresse du nœud
    /// dans FOG. Non activé, l'image passe par <see cref="FogOptions.Ssh"/>.
    /// </summary>
    public FogSshOptions Ssh { get; set; } = new();

    /// <summary>Linux : variante de l'image à employer (<c>ubuntu-server</c>) ; null = la première modifiée.</summary>
    public string? Variant { get; set; }

    /// <summary>Linux : système de fichiers de la racine (<c>ext4</c>, <c>xfs</c>, <c>btrfs</c>). FOG ne réduit que <c>ext4</c>.</summary>
    public string FileSystem { get; set; } = "ext4";

    /// <summary>Linux : partition d'échange, en Mo ; 0 = aucune.</summary>
    public int SwapMb { get; set; }

    /// <summary>Commutateur virtuel relié au réseau de FOG ; null = premier commutateur externe.</summary>
    public string? VirtualSwitch { get; set; }

    /// <summary>Nom de l'hôte FOG créé pour la capture.</summary>
    public string HostName { get; set; } = "NTLIKE-CAPTURE";

    public int MemoryMb { get; set; } = 4096;

    /// <summary>Taille du disque virtuel de Windows ou de la machine, en Go ; l'image FOG est redimensionnable.</summary>
    public int DiskSizeGb { get; set; } = 40;

    /// <summary>Index de l'édition capturée dans l'image produite ; null = première édition.</summary>
    public int? EditionIndex { get; set; }

    /// <summary>Délai maximal, en minutes.</summary>
    public int TimeoutMinutes { get; set; } = 120;

    /// <summary>Supprime la machine, son disque et l'hôte FOG à la fin.</summary>
    public bool RemoveWhenDone { get; set; } = true;
}

/// <summary>Correspondance d'un modèle avec le nom que son firmware annonce.</summary>
public enum FogModelMatch
{
    Exact,
    Prefix,
    Contains,
}

/// <summary>Pilotes d'un modèle d'ordinateur.</summary>
public sealed class FogModelDrivers
{
    /// <summary>Nom du modèle (<c>Win32_ComputerSystem.Model</c>, ex. <c>Latitude 5450</c>).</summary>
    public string Model { get; set; } = string.Empty;

    public FogModelMatch Match { get; set; } = FogModelMatch.Exact;

    /// <summary>Dossier des pilotes (.inf) sur l'ordinateur de construction ; vide avec <see cref="Pack"/>.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Pack du constructeur, téléchargé quand <see cref="Path"/> est vide.</summary>
    public DriverPackReference? Pack { get; set; }

    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Pilotes choisis au déploiement d'après le modèle du poste : FOG les copie sur le disque juste après l'image, Windows les
/// installe avant le premier redémarrage.
/// </summary>
public sealed class FogModelDriverOptions
{
    public bool Enabled { get; set; }

    public List<FogModelDrivers> Models { get; set; } = new();

    /// <summary>Dossier des pilotes sur le serveur FOG.</summary>
    public string ServerDirectory { get; set; } = "/images/drivers";
}

/// <summary>Accès SSH au serveur FOG, pour y déposer les fichiers que son API n'accepte pas (pilotes, scripts de déploiement).</summary>
public sealed class FogSshOptions
{
    public bool Enabled { get; set; }

    /// <summary>Nom ou adresse ; null = hôte de l'adresse de FOG.</summary>
    public string? Host { get; set; }

    public int Port { get; set; } = 22;

    public string? UserName { get; set; }

    public SecretValue? Password { get; set; }

    /// <summary>Clé privée OpenSSH ou PEM ; <see cref="Password"/> est alors sa phrase secrète.</summary>
    public string? KeyFile { get; set; }

    /// <summary>Empreinte SHA-256 de la clé du serveur (<c>SHA256:…</c>), exigée pour se connecter.</summary>
    public string? HostKeyFingerprint { get; set; }
}
