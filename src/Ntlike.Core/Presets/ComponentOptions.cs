namespace Ntlike.Core.Presets;

/// <summary>
/// Suppression de composants. Chaque entrée est un motif à jokers (<c>*</c>, <c>?</c>) insensible à la casse ; précédé de
/// <c>!</c>, il désigne ce qui est conservé (<c>["*", "!Microsoft.WindowsStore*"]</c> : tout sauf le Store).
/// </summary>
public sealed class ComponentOptions
{
    /// <summary>
    /// Ensembles du catalogue retirés en entier : applications, paquets, fichiers, services, tâches et registre (ex. <c>edge</c>,
    /// <c>onedrive</c>).
    /// </summary>
    public List<string> RemoveBundles { get; set; } = new();

    /// <summary>Applications Appx provisionnées à supprimer (motif comparé au DisplayName puis au PackageName), ex. <c>Microsoft.BingWeather*</c>.</summary>
    public List<string> RemoveAppx { get; set; } = new();

    /// <summary>Capacités (Features on Demand) à supprimer, ex. <c>App.StepsRecorder~~~~*</c>.</summary>
    public List<string> RemoveCapabilities { get; set; } = new();

    /// <summary>Fonctionnalités facultatives à désactiver, ex. <c>SMB1Protocol*</c>.</summary>
    public List<string> DisableFeatures { get; set; } = new();

    /// <summary>Supprime aussi la charge utile des fonctionnalités désactivées (<c>/Remove</c>).</summary>
    public bool RemoveFeaturePayload { get; set; }

    /// <summary>Paquets CBS à supprimer (avancé), motif comparé à l'identité du paquet.</summary>
    public List<string> RemovePackages { get; set; } = new();

    /// <summary>
    /// Rend supprimables les paquets CBS masqués ou permanents (Visibility=1, suppression de la sous-clé Owners) avant suppression.
    /// Risqué : peut casser la maintenance (mises à jour cumulatives).
    /// </summary>
    public bool UnhidePackages { get; set; }

    /// <summary>
    /// Fichiers/dossiers à supprimer, relatifs à la racine de l'image (ex. <c>Windows\System32\OneDriveSetup.exe</c>).
    /// Très risqué : aucun contrôle de dépendances, peut être restauré par une mise à jour.
    /// </summary>
    public List<string> RemovePaths { get; set; } = new();

    /// <summary>Applications système (<c>Windows\SystemApps</c>) à supprimer ; motif comparé au nom du dossier.</summary>
    public List<string> RemoveSystemApps { get; set; } = new();

    /// <summary>Tâches planifiées à supprimer ; motif comparé au chemin, ex. <c>\Microsoft\Windows\Application Experience\*</c>.</summary>
    public List<string> RemoveTasks { get; set; } = new();

    /// <summary>Tâches planifiées à désactiver pendant la post-installation ; mêmes motifs que <see cref="RemoveTasks"/>.</summary>
    public List<string> DisableTasks { get; set; } = new();

    /// <summary>
    /// Tâches planifiées à activer pendant la post-installation ; mêmes motifs que <see cref="RemoveTasks"/>. Une tâche aussi dans
    /// <see cref="DisableTasks"/> est activée.
    /// </summary>
    public List<string> EnableTasks { get; set; } = new();
    /// <summary>
    /// Réduit le magasin de composants (<c>WinSxS</c>) au strict nécessaire : l'image n'accepte plus ni mise à jour, ni
    /// fonctionnalité, ni langue.
    /// </summary>
    public bool TrimComponentStore { get; set; }

    /// <summary>
    /// Fonctions protégées (identifiants du catalogue, ex. <c>printing</c>) : un retrait qui leur prendrait quelque chose le laisse
    /// en place, le reste est retiré.
    /// </summary>
    public List<string> Protect { get; set; } = new();

    /// <summary>Limite des retraits : ceux qui la dépassent ne sont pas faits.</summary>
    public RemovalLevel Level { get; set; }

    /// <summary>
    /// Supprime de l'image les versions d'applications qui ne servent plus et fusionne les fichiers identiques des autres
    /// (<c>/Optimize-ProvisionedAppxPackages</c>).
    /// </summary>
    public bool CleanApps { get; set; }

    /// <summary>
    /// Refait ces retraits après chaque mise à jour de Windows, qui remet une partie de ce qui a été retiré : une tâche planifiée de
    /// l'ordinateur s'en charge, sans NTLike.
    /// </summary>
    public bool RemoveAgain { get; set; }

    /// <summary>
    /// Interdit par stratégie le retour des applications retirées que la stratégie de Microsoft connaît (Windows 11 24H2 et suivants,
    /// Entreprise et Éducation).
    /// </summary>
    public bool BlockAppsReturn { get; set; }
}

/// <summary>Ce que les retraits d'un preset peuvent toucher.</summary>
public enum RemovalLevel
{
    /// <summary>Tout.</summary>
    Unlimited,

    /// <summary>
    /// Applications, capacités, fonctionnalités, fichiers, applications système, tâches et services, sans rien de ce que demande
    /// l'ajout d'une mise à jour ou d'une fonctionnalité.
    /// </summary>
    KeepUpdates,

    /// <summary>Seulement ce que DISM sait retirer : applications, capacités, fonctionnalités et pilotes ajoutés.</summary>
    Native,
}

/// <summary>Activation de fonctionnalités et ajouts hors ligne.</summary>
public sealed class FeatureOptions
{
    /// <summary>Fonctionnalités facultatives à activer (avec <c>/All</c>), ex. <c>NetFx3</c>.</summary>
    public List<string> EnableFeatures { get; set; } = new();

    /// <summary>Source des charges utiles. Jetons : <c>{media}</c> (racine du support), <c>{workspace}</c>. Par défaut <c>{media}\sources\sxs</c>.</summary>
    public string? FeatureSource { get; set; } = @"{media}\sources\sxs";

    /// <summary>N'utilise pas Windows Update pour récupérer les sources (<c>/LimitAccess</c>).</summary>
    public bool LimitAccess { get; set; } = true;

    /// <summary>Capacités à ajouter, ex. <c>OpenSSH.Server~~~~0.0.1.0</c>, <c>Language.Basic~~~fr-FR~0.0.1.0</c>.</summary>
    public List<string> AddCapabilities { get; set; } = new();

    /// <summary>Dossier ou ISO source des capacités (« Languages and Optional Features »).</summary>
    public string? CapabilitySource { get; set; }

    /// <summary>
    /// Programme d'installation de .NET Framework 3.5, lancé au premier démarrage à partir de Windows 11 26H1, qui ne l'a plus parmi ses
    /// fonctionnalités ; null = celui que NTLike télécharge.
    /// </summary>
    public string? NetFx3Installer { get; set; }

    /// <summary>Démarre la surveillance de Sysmon (<c>sysmon -i</c>) au premier démarrage : la fonctionnalité <c>Sysmon</c> seule n'enregistre rien.</summary>
    public bool StartSysmon { get; set; }

    /// <summary>Fichier de configuration XML de Sysmon ; null = configuration d'origine.</summary>
    public string? SysmonConfiguration { get; set; }

    /// <summary>Applications Appx/MSIX à provisionner hors ligne.</summary>
    public List<AppxProvisioning> AddAppx { get; set; } = new();
}

/// <summary>Application Appx/MSIX à provisionner dans l'image.</summary>
public sealed class AppxProvisioning
{
    public string PackagePath { get; set; } = string.Empty;

    public List<string> DependencyPackagePaths { get; set; } = new();

    /// <summary>Fichier de licence (.xml). Null = <c>/SkipLicense</c>.</summary>
    public string? LicensePath { get; set; }

    /// <summary>Régions (ex. <c>all</c>), null = non précisé.</summary>
    public string? Regions { get; set; }

    public bool Enabled { get; set; } = true;
}

/// <summary>Intégration de mises à jour.</summary>
public sealed class UpdateOptions
{
    public List<UpdatePackage> Packages { get; set; } = new();

    /// <summary>Ordonne automatiquement (pile de maintenance, cumulatives de point de contrôle, cumulative, .NET, autres).</summary>
    public bool AutoOrder { get; set; } = true;

    /// <summary>Nettoyage du magasin de composants (<c>/Cleanup-Image /StartComponentCleanup</c>).</summary>
    public bool StartComponentCleanup { get; set; }

    /// <summary>Avec <c>/ResetBase</c> : réduit la taille, mais les mises à jour intégrées ne pourront plus être désinstallées.</summary>
    public bool ResetBase { get; set; }

    /// <summary>Le poste installé fait lui-même <c>/ResetBase</c>, en arrière-plan, après sa première ouverture de session.</summary>
    public bool ResetBaseAtFirstStart { get; set; }

    /// <summary>
    /// Garde l'image une fois ses mises à jour intégrées : une construction de la même source, avec les mêmes mises à jour et les mêmes
    /// retraits, repart d'elle au lieu de les intégrer de nouveau.
    /// </summary>
    public bool KeepServicedImage { get; set; }

    /// <summary>Mises à jour cherchées chez Microsoft à chaque construction.</summary>
    public OnlineUpdateOptions Online { get; set; } = new();

    /// <summary>Antivirus Microsoft Defender : plateforme, moteur et définitions.</summary>
    public DefenderUpdateOptions Defender { get; set; } = new();

    /// <summary>Composants que Microsoft publie à part, ajoutés dans leur dernière version par winget.</summary>
    public List<WindowsComponent> Components { get; set; } = new();
}

/// <summary>Mise à jour de l'antivirus Microsoft Defender.</summary>
public sealed class DefenderUpdateOptions
{
    /// <summary>Met à jour la plateforme, le moteur et les définitions dans l'image (kit de Microsoft, KB4568292).</summary>
    public bool InImage { get; set; }

    /// <summary>Kit <c>defender-update-kit-*.zip</c>, ou son <c>defender-dism-*.cab</c> ; null = téléchargé chez Microsoft.</summary>
    public string? Kit { get; set; }

    /// <summary>Installe les dernières définitions au premier démarrage (<c>mpam-fe.exe</c>).</summary>
    public bool AtFirstStart { get; set; }

    /// <summary>Fichier <c>mpam-fe.exe</c> ; null = téléchargé chez Microsoft.</summary>
    public string? Installer { get; set; }
}

/// <summary>Composant de Windows publié à part par Microsoft.</summary>
public enum WindowsComponent
{
    /// <summary>Programme d'installation d'application, qui contient winget ; intégré à l'image.</summary>
    AppInstaller,

    /// <summary>Terminal Windows ; intégré à l'image.</summary>
    Terminal,

    /// <summary>Windows App Runtime ; installé au premier démarrage.</summary>
    WindowsAppRuntime,

    /// <summary>PowerShell 7 ; installé au premier démarrage.</summary>
    PowerShell,

    /// <summary>Sous-système Windows pour Linux ; ses fonctionnalités sont activées dans l'image, le reste installé au premier démarrage.</summary>
    Wsl,
}

/// <summary>Mises à jour cherchées dans le catalogue Microsoft Update et téléchargées avant chaque construction.</summary>
public sealed class OnlineUpdateOptions
{
    /// <summary>Ajoute à chaque construction les dernières mises à jour de la version de Windows traitée.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Types cherchés : <c>cumulative</c>, <c>dotNet</c>, <c>servicingStack</c>, <c>safeOS</c> (WinRE) et
    /// <c>setupDynamicUpdate</c> (support). Un type dont l'image n'est pas traitée n'est pas cherché.
    /// </summary>
    public List<UpdateKind> Kinds { get; set; } =
        [UpdateKind.Cumulative, UpdateKind.DotNet, UpdateKind.ServicingStack, UpdateKind.SafeOS, UpdateKind.SetupDynamicUpdate];

    /// <summary>Accepte les préversions.</summary>
    public bool IncludePreviews { get; set; }

    /// <summary>
    /// Build à atteindre (<c>26100.4349</c>), ou article de sa mise à jour cumulative (<c>KB5060842</c>), au lieu du plus récent ; les autres mises à
    /// jour sont celles publiées au plus tard le même jour.
    /// </summary>
    public string? Build { get; set; }

    /// <summary>Dossier des fichiers téléchargés ; null = <c>{workspace}\Updates</c>.</summary>
    public string? Folder { get; set; }
}

/// <summary>Paquet de mise à jour à intégrer.</summary>
public sealed class UpdatePackage
{
    /// <summary>Fichier .msu/.cab ou dossier (tous les .msu/.cab qu'il contient).</summary>
    public string Path { get; set; } = string.Empty;

    public ImageTargets Targets { get; set; } = ImageTargets.Install;

    /// <summary>
    /// Éditions d'install.wim qui le reçoivent, et leur WinRE : index (<c>6</c>) ou identifiants (<c>Professional</c>, <c>Enterprise*</c>).
    /// Vide = toutes. Sans effet sur boot.wim ni sur le support, qui n'ont qu'une version.
    /// </summary>
    public List<string> Editions { get; set; } = new();

    /// <summary>Ordre manuel (prioritaire sur l'ordre automatique).</summary>
    public int? Order { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Type du paquet. <see cref="UpdateKind.Auto"/> (par défaut) : détection d'après le nom du fichier (KB, <c>ssu-</c>,
    /// <c>ndp</c>, <c>-package~</c>…) puis le nom des dossiers (<c>SSU</c>, <c>LCU</c>, <c>SafeOS</c>, <c>SetupDU</c>…).
    /// </summary>
    public UpdateKind Kind { get; set; } = UpdateKind.Auto;

    /// <summary>
    /// Pour un dossier parcouru à la planification : inclut aussi les .msu/.cab des sous-dossiers. Un dossier qui ne peut pas
    /// être parcouru est passé tel quel à DISM, qui n'explore ses sous-dossiers que si sa racine contient des paquets.
    /// </summary>
    public bool Recurse { get; set; } = true;
}

/// <summary>Type d'un paquet de mise à jour : détermine son ordre d'intégration et les images concernées.</summary>
public enum UpdateKind
{
    /// <summary>Déterminé automatiquement d'après le nom du fichier et de ses dossiers.</summary>
    Auto,

    /// <summary>Pile de maintenance (SSU), .cab ou .msu, intégrée en premier.</summary>
    ServicingStack,

    /// <summary>
    /// Mise à jour cumulative (LCU, .msu combiné pile de maintenance + cumulative). À partir de Windows 11 24H2, la plus
    /// récente est la cible et les autres sont traitées comme ses points de contrôle.
    /// </summary>
    Cumulative,

    /// <summary>Mise à jour cumulative de point de contrôle (Windows 11 24H2 et ultérieur), prérequis de la cumulative cible.</summary>
    Checkpoint,

    /// <summary>
    /// Paquet d'activation (.msu de quelques centaines de kilo-octets) qui fait passer Windows à la version suivante, ex.
    /// 24H2 vers 25H2 ; intégré après la mise à jour cumulative, dont il dépend (install.wim uniquement).
    /// </summary>
    Enablement,

    /// <summary>Mise à jour cumulative de .NET Framework (install.wim uniquement).</summary>
    DotNet,

    /// <summary>Mise à jour dynamique « Safe OS » (WinRE uniquement).</summary>
    SafeOS,

    /// <summary>Mise à jour dynamique du programme d'installation : .cab développé dans <c>sources</c> du support.</summary>
    SetupDynamicUpdate,

    /// <summary>Module linguistique du système (<c>Microsoft-Windows-Client-Language-Pack_x64_fr-fr.cab</c>), install.wim uniquement.</summary>
    LanguagePack,

    /// <summary>Fonctionnalité à la demande au format .cab (<c>…-Package~31bf3856ad364e35~amd64~~.cab</c>), install.wim uniquement.</summary>
    FeatureOnDemand,

    /// <summary>Composant facultatif ou langue de Windows PE (<c>WinPE-*.cab</c>, <c>lp.cab</c>), pour WinRE et boot.wim.</summary>
    WinPEComponent,

    /// <summary>Autre paquet, intégré après la mise à jour cumulative.</summary>
    Other,

    /// <summary>Mise à jour de l'assistant du premier démarrage (« Out of Box Experience »), install.wim uniquement.</summary>
    Oobe,

    /// <summary>
    /// Application et plateforme Sécurité Windows (KB5007651, <c>securityhealthsetup.exe</c>) : copiée dans l'image, installée au premier démarrage.
    /// </summary>
    WindowsSecurity,
}

/// <summary>Pilotes.</summary>
public sealed class DriverOptions
{
    public List<DriverSource> Sources { get; set; } = new();

    /// <summary>Packs des constructeurs, téléchargés avant la construction et ajoutés après <see cref="Sources"/>.</summary>
    public List<DriverPackReference> Packs { get; set; } = new();

    /// <summary>
    /// Matériel des ordinateurs à servir : fichiers ou dossiers (liste de NTLike, <c>pnputil</c>, <c>Get-PnpDevice</c>, <c>msinfo32</c>). Ses pilotes sont
    /// vérifiés dans l'image terminée.
    /// </summary>
    public List<string> Hardware { get; set; } = new();

    /// <summary>D'un même pilote présent plusieurs fois, n'ajoute que la version la plus récente.</summary>
    public bool SkipDuplicates { get; set; }

    /// <summary>Autorise les pilotes non signés (<c>/ForceUnsigned</c>, images x64 uniquement).</summary>
    public bool ForceUnsigned { get; set; }

    /// <summary>Ignore les .inf qui ne déclarent pas l'architecture de l'image cible.</summary>
    public bool SkipArchitectureMismatch { get; set; } = true;

    /// <summary>Pilotes tiers à supprimer : motifs sur le nom publié (<c>oem*.inf</c>) ou le nom de fichier d'origine.</summary>
    public List<string> RemoveDrivers { get; set; } = new();

    /// <summary>Pilotes fournis avec Windows à supprimer : motifs sur le nom du .inf (ex. <c>prn*.inf</c>).</summary>
    public List<string> RemoveInboxDrivers { get; set; } = new();

    /// <summary>Images dans lesquelles les pilotes de <see cref="RemoveDrivers"/> sont supprimés (par défaut install.wim).</summary>
    public ImageTargets RemoveDriverTargets { get; set; } = ImageTargets.Install;
}

/// <summary>Source de pilotes à intégrer.</summary>
public sealed class DriverSource
{
    /// <summary>Dossier (parcouru récursivement si <see cref="Recurse"/>) ou fichier .inf.</summary>
    public string Path { get; set; } = string.Empty;

    public bool Recurse { get; set; } = true;

    public ImageTargets Targets { get; set; } = ImageTargets.Install;

    public bool Enabled { get; set; } = true;

    /// <summary>Libellé libre (ex. « Dell Latitude 5450 »).</summary>
    public string? Label { get; set; }

    /// <summary>N'ajoute que les pilotes d'un périphérique de <see cref="DriverOptions.Hardware"/>, pour chaque image à part.</summary>
    public bool OnlyForHardware { get; set; }
}

/// <summary>Pack de pilotes d'un modèle, trouvé dans le catalogue de son constructeur ou à une adresse donnée.</summary>
public sealed class DriverPackReference
{
    /// <summary><c>Dell</c>, <c>HP</c>, <c>Lenovo</c>, ou un autre nom avec <see cref="Address"/> ; null = cherché chez tous.</summary>
    public string? Manufacturer { get; set; }

    /// <summary>Modèle (<c>Latitude 5450</c>).</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>
    /// Identifiants annoncés par le firmware : SKU du système (Dell), produit de la carte mère (HP), type de machine (Lenovo). Ils passent
    /// avant le nom.
    /// </summary>
    public List<string> Identifiers { get; set; } = new();

    /// <summary>
    /// Version de Windows du pack (<c>11 24H2</c>, <c>10</c>, <c>PE 11</c>) ; null = celle de l'image, sinon la plus proche avant, et
    /// Windows PE pour les images de démarrage.
    /// </summary>
    public string? OsVersion { get; set; }

    public ImageTargets Targets { get; set; } = ImageTargets.Install;

    public bool Enabled { get; set; } = true;

    /// <summary>Adresse d'un pack hors catalogue (.cab, .zip, ou .exe d'un constructeur connu).</summary>
    public string? Address { get; set; }

    /// <summary>Empreinte SHA-256 du fichier de <see cref="Address"/> ; obligatoire pour une adresse http ou un .exe.</summary>
    public string? Sha256 { get; set; }

    /// <summary>Cherche un pack plus récent à chaque construction ; sinon celui déjà téléchargé ressert sans réseau.</summary>
    public bool Latest { get; set; }

    /// <summary>N'ajoute que les pilotes d'un périphérique de <see cref="DriverOptions.Hardware"/> ; sans effet pour les pilotes copiés par FOG.</summary>
    public bool OnlyForHardware { get; set; }
}
