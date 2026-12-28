using System.Text.Json.Serialization;
using Ntlike.Core.Imaging;
using Ntlike.Core.Security;

namespace Ntlike.Core.Presets;

/// <summary>Moment d'exécution d'une action de post-installation.</summary>
public enum PostSetupPhase
{
    /// <summary>SetupComplete.cmd : une fois, en SYSTEM, après l'installation et avant la première ouverture de session.</summary>
    SetupComplete,

    /// <summary>Première ouverture de session (FirstLogonCommands du fichier de réponses).</summary>
    FirstLogon,

    /// <summary>Une fois par utilisateur à sa première ouverture de session (Active Setup).</summary>
    EveryUserFirstLogon,
}

/// <summary>Ce qui lance la phase système de la post-installation (compte SYSTEM, avant la première ouverture de session).</summary>
public enum PostSetupLaunch
{
    /// <summary>
    /// SetupComplete.cmd et, pour les postes où Windows l'ignore (clé OEM), un second déclencheur au même moment puis un autre au
    /// démarrage : le premier qui commence fait la phase, les autres ne font rien.
    /// </summary>
    Automatic,

    /// <summary>SetupComplete.cmd seulement ; Windows l'ignore avec une clé OEM, sauf sur les éditions Entreprise et Server.</summary>
    SetupComplete,

    /// <summary>Après l'OOBE, sans SetupComplete.cmd : celui de l'image n'est ni remplacé ni exécuté par NTLike.</summary>
    AfterOobe,

    /// <summary>Pendant l'installation, avant l'OOBE (passe specialize du fichier de réponses) ; le réseau peut manquer.</summary>
    BeforeOobe,

    /// <summary>Sous le compte SYSTEM, dès qu'une personne ouvre la première session.</summary>
    FirstLogon,
}

/// <summary>Type d'installation d'un logiciel de post-installation.</summary>
public enum SoftwareKind
{
    /// <summary>Paquet Windows Installer (msiexec /i ... /qn /norestart ; un correctif .msp utilise /p).</summary>
    Msi,

    /// <summary>Programme d'installation .exe avec arguments silencieux.</summary>
    Exe,

    /// <summary>Paquet MSIX/Appx installé pour la machine.</summary>
    Msix,

    /// <summary>Paquet winget (nécessite le réseau et App Installer).</summary>
    Winget,

    /// <summary>Paquet Chocolatey (nécessite le réseau).</summary>
    Chocolatey,

    /// <summary>Script PowerShell (.ps1) exécuté par Windows PowerShell 5.1 dans un processus distinct.</summary>
    PowerShell,

    /// <summary>
    /// Ligne de commande arbitraire (cmd.exe) : fichier .cmd/.bat/.exe de <see cref="SoftwareItem.Source"/> suivi des
    /// <see cref="SoftwareItem.Arguments"/>, ou, sans source, <see cref="SoftwareItem.Arguments"/> comme commande complète.
    /// </summary>
    Command,

    /// <summary>Fichier .reg importé par <c>reg.exe import</c> (vue <see cref="SoftwareItem.RegistryView"/>).</summary>
    Registry,
}

/// <summary>Redémarrage de l'ordinateur après un élément ; la suite reprend au démarrage (ou à l'ouverture de session) suivant.</summary>
public enum RestartBehavior
{
    /// <summary>Aucun redémarrage après l'élément ; celui qu'il demande (3010, 1641) a lieu à la fin de SetupComplete.</summary>
    AtEnd,

    /// <summary>Redémarre après l'élément s'il le demande (codes 3010 et 1641).</summary>
    WhenRequested,

    /// <summary>Redémarre toujours après l'élément, sauf s'il échoue ou s'il est ignoré.</summary>
    Always,
}

/// <summary>Vue du Registre sur un Windows 64 bits.</summary>
public enum RegistryBitness
{
    /// <summary>Vue 64 bits (<c>/reg:64</c>).</summary>
    Bits64,

    /// <summary>Vue 32 bits (<c>/reg:32</c>, <c>SOFTWARE\WOW6432Node</c>).</summary>
    Bits32,
}

/// <summary>Moyen de reconnaître qu'un logiciel est installé.</summary>
public enum DetectionKind
{
    /// <summary>Code de produit MSI (<see cref="SoftwareDetection.ProductCode"/>).</summary>
    Msi,

    /// <summary>Fichier ou dossier (<see cref="SoftwareDetection.Path"/>).</summary>
    File,

    /// <summary>Clé ou valeur de Registre (<see cref="SoftwareDetection.RegistryKey"/>).</summary>
    Registry,

    /// <summary>Script PowerShell (<see cref="SoftwareDetection.Script"/>).</summary>
    Script,
}

/// <summary>
/// Détection d'un logiciel sur le poste : déjà présent, il est ignoré ; absent après son installation, l'étape échoue.
/// </summary>
public sealed class SoftwareDetection
{
    public DetectionKind Kind { get; set; } = DetectionKind.Msi;

    /// <summary>Code de produit <c>{GUID}</c>.</summary>
    public string? ProductCode { get; set; }

    /// <summary>Fichier ou dossier du poste ; les variables <c>%ProgramFiles%</c>… sont développées.</summary>
    public string? Path { get; set; }

    /// <summary>Clé (<c>HKLM\SOFTWARE\…</c>, <c>HKCU\…</c>, <c>HKCR\…</c> ou <c>HKU\…</c>).</summary>
    public string? RegistryKey { get; set; }

    /// <summary>Nom de la valeur ; null = l'existence de la clé suffit, vide = valeur par défaut.</summary>
    public string? ValueName { get; set; }

    /// <summary>Donnée attendue (comparée sans tenir compte de la casse) ; null = n'importe laquelle.</summary>
    public string? ValueData { get; set; }

    public RegistryBitness RegistryView { get; set; } = RegistryBitness.Bits64;

    /// <summary>Version minimale : du fichier, de la valeur de Registre ou du produit MSI.</summary>
    public string? MinimumVersion { get; set; }

    /// <summary>Script PowerShell : logiciel présent s'il renvoie 0 et écrit autre chose que « False ».</summary>
    public string? Script { get; set; }
}

/// <summary>Type d'ordinateur, d'après son châssis et son fabricant.</summary>
public enum ComputerKind
{
    Laptop,
    Desktop,
    VirtualMachine,
}

/// <summary>
/// Conditions évaluées sur le poste. Une liste vide n'impose rien ; une valeur d'une liste suffit ; toutes les conditions
/// renseignées doivent être remplies. Les textes acceptent <c>*</c> et <c>?</c>, sans tenir compte de la casse.
/// </summary>
public sealed class DeploymentConditions
{
    /// <summary>Architectures de Windows.</summary>
    public List<ImageArchitecture> Architectures { get; set; } = new();

    /// <summary>Éditions (EditionID : <c>Professional</c>, <c>Enterprise*</c>, <c>Server*</c>…).</summary>
    public List<string> Editions { get; set; } = new();

    /// <summary>Plus petit numéro de build accepté (ex. 22000).</summary>
    public int? MinimumBuild { get; set; }

    /// <summary>Plus grand numéro de build accepté.</summary>
    public int? MaximumBuild { get; set; }

    /// <summary>Fabricants, d'après la table DMI (<c>Dell*</c>).</summary>
    public List<string> Manufacturers { get; set; } = new();

    /// <summary>Modèles, d'après la table DMI : modèle, famille, référence ou nom du produit (<c>Latitude 5*</c>).</summary>
    public List<string> Models { get; set; } = new();

    public List<ComputerKind> ComputerKinds { get; set; } = new();

    /// <summary>Noms d'ordinateur (<c>COMPTA-*</c>).</summary>
    public List<string> ComputerNames { get; set; } = new();

    /// <summary>Aucune condition n'est renseignée.</summary>
    [JsonIgnore]
    public bool IsEmpty =>
        (Architectures ?? []).Count == 0 && (Editions ?? []).Count == 0 && MinimumBuild is null && MaximumBuild is null
        && (Manufacturers ?? []).Count == 0 && (Models ?? []).Count == 0 && (ComputerKinds ?? []).Count == 0
        && (ComputerNames ?? []).Count == 0;
}

/// <summary>Installation d'un logiciel par l'image, par un snapin FOG, ou par les deux.</summary>
public enum SoftwareSnapin
{
    /// <summary>Par l'image, et par un snapin si le preset en demande.</summary>
    WithImage,

    /// <summary>Par un snapin seulement.</summary>
    Only,

    /// <summary>Par l'image seulement.</summary>
    Never,
}

/// <summary>Logiciel à installer après le déploiement.</summary>
public sealed class SoftwareItem
{
    /// <summary>Nom affiché dans les journaux (et base du nom de dossier dans l'image).</summary>
    public string Name { get; set; } = string.Empty;

    public SoftwareKind Kind { get; set; } = SoftwareKind.Exe;

    /// <summary>Fichier local (copié dans l'image) ou URL https (téléchargée sur le poste au déploiement).</summary>
    public string? Source { get; set; }

    /// <summary>Copie tout le dossier contenant le fichier source (installateurs à plusieurs fichiers).</summary>
    public bool CopyWholeFolder { get; set; }

    /// <summary>
    /// Arguments (silencieux) ; pour Msi, ajoutés après <c>/qn /norestart</c> (propriétés MSI) ; pour Winget et Chocolatey,
    /// ajoutés tels quels à la fin de la ligne de commande du gestionnaire de paquets.
    /// </summary>
    public string? Arguments { get; set; }

    /// <summary>Identifiant winget/Chocolatey.</summary>
    public string? PackageId { get; set; }

    /// <summary>Version exacte du paquet winget/Chocolatey ; null = dernière version.</summary>
    public string? Version { get; set; }

    public PostSetupPhase Phase { get; set; } = PostSetupPhase.SetupComplete;

    /// <summary>Codes de sortie considérés comme un succès ; 3010 et 1641 demandent en plus un redémarrage.</summary>
    public List<int> SuccessExitCodes { get; set; } = new() { 0, 3010, 1641 };

    /// <summary>Délai maximal d'exécution en minutes ; 0 ou moins = illimité.</summary>
    public int TimeoutMinutes { get; set; } = 30;

    /// <summary>Un échec n'interrompt pas la suite de la post-installation (sinon les étapes suivantes sont ignorées).</summary>
    public bool ContinueOnError { get; set; } = true;

    public bool Enabled { get; set; } = true;

    /// <summary>Ordre d'exécution (croissant) ; à égalité, l'ordre de la liste.</summary>
    public int Order { get; set; }

    /// <summary>Entrée du catalogue de logiciels d'origine, le cas échéant.</summary>
    public string? CatalogId { get; set; }

    /// <summary>
    /// Empreinte SHA-256 attendue du fichier source (64 caractères hexadécimaux), vérifiée sur le poste avant l'exécution
    /// (fichier copié ou téléchargé) ; null = aucune vérification.
    /// </summary>
    public string? Sha256 { get; set; }

    /// <summary>
    /// Arguments secrets : remplacent <c>{secret}</c> dans <see cref="Arguments"/>, ou s'ajoutent à la fin. Lus dans un fichier
    /// réservé aux administrateurs, supprimé après usage ; jamais journalisés.
    /// </summary>
    public SecretValue? SecretArguments { get; set; }

    /// <summary>Dossier de travail sur le poste (<c>%ProgramFiles%\…</c>) ; un chemin relatif part du dossier du fichier ; null = dossier du fichier.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Conditions d'exécution sur le poste ; non remplies, l'élément est ignoré et journalisé.</summary>
    public DeploymentConditions? Conditions { get; set; }

    /// <summary>Redémarrage après l'élément (sans effet dans la phase de chaque utilisateur).</summary>
    public RestartBehavior RestartAfter { get; set; } = RestartBehavior.AtEnd;

    /// <summary>Vue du Registre où importer un fichier .reg.</summary>
    public RegistryBitness RegistryView { get; set; } = RegistryBitness.Bits64;

    /// <summary>Détection du logiciel, avant et après son installation ; null = aucune.</summary>
    public SoftwareDetection? Detection { get; set; }

    /// <summary>
    /// Récupère pendant la construction ce qui vient d'Internet (URL https ou paquet winget et ses dépendances) : le poste n'a plus
    /// besoin du réseau. Sans effet pour un fichier local ou Chocolatey.
    /// </summary>
    public bool Embed { get; set; }

    /// <summary>Installation par l'image, par un snapin FOG, ou par les deux.</summary>
    public SoftwareSnapin Snapin { get; set; } = SoftwareSnapin.WithImage;

    /// <summary>Copie superficielle, pour analyser le logiciel avec d'autres options.</summary>
    internal SoftwareItem Copy() => (SoftwareItem)MemberwiseClone();
}

/// <summary>Langage d'un script personnalisé.</summary>
public enum ScriptKind
{
    PowerShell,
    Cmd,

    /// <summary>Texte d'un fichier .reg, importé par <c>reg.exe import</c>.</summary>
    Registry,
}

/// <summary>Script personnalisé exécuté après l'installation.</summary>
public sealed class ScriptItem
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Fichier source (copié dans l'image). Ignoré si <see cref="Content"/> est renseigné.</summary>
    public string? Path { get; set; }

    /// <summary>Contenu en ligne du script.</summary>
    public string? Content { get; set; }

    public ScriptKind Kind { get; set; } = ScriptKind.PowerShell;

    public PostSetupPhase Phase { get; set; } = PostSetupPhase.SetupComplete;

    /// <summary>Arguments ajoutés après le chemin du script.</summary>
    public string? Arguments { get; set; }

    /// <summary>Ordre d'exécution (croissant) ; à égalité, l'ordre de la liste.</summary>
    public int Order { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>Un échec (code de sortie non nul) n'interrompt pas la suite de la post-installation.</summary>
    public bool ContinueOnError { get; set; } = true;

    /// <summary>Délai maximal d'exécution en minutes ; 0 ou moins = illimité.</summary>
    public int TimeoutMinutes { get; set; } = 60;

    /// <summary>
    /// Le script contient un secret : écrit avec <c>Sensitive = true</c>, arguments et sortie masqués dans les journaux,
    /// et supprimé du poste juste après son exécution (sauf phase <see cref="PostSetupPhase.EveryUserFirstLogon"/>).
    /// </summary>
    public bool ContainsSecret { get; set; }

    /// <summary>
    /// Arguments secrets : remplacent <c>{secret}</c> dans <see cref="Arguments"/>, ou s'ajoutent à la fin. Lus dans un fichier
    /// réservé aux administrateurs, supprimé après usage ; jamais journalisés.
    /// </summary>
    public SecretValue? SecretArguments { get; set; }

    /// <summary>Dossier de travail sur le poste (<c>%ProgramFiles%\…</c>) ; un chemin relatif part du dossier du fichier ; null = dossier du fichier.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Conditions d'exécution sur le poste ; non remplies, l'élément est ignoré et journalisé.</summary>
    public DeploymentConditions? Conditions { get; set; }

    /// <summary>Redémarrage après l'élément (sans effet dans la phase de chaque utilisateur).</summary>
    public RestartBehavior RestartAfter { get; set; } = RestartBehavior.AtEnd;

    /// <summary>Vue du Registre où importer un fichier .reg.</summary>
    public RegistryBitness RegistryView { get; set; } = RegistryBitness.Bits64;
}

/// <summary>Post-installation : logiciels, scripts, attente réseau, nettoyage et redémarrage sur le poste déployé.</summary>
public sealed class PostSetupOptions
{
    public List<SoftwareItem> Software { get; set; } = new();

    public List<ScriptItem> Scripts { get; set; } = new();

    /// <summary>Ce qui lance la phase système (<see cref="PostSetupPhase.SetupComplete"/>).</summary>
    public PostSetupLaunch Launch { get; set; }

    /// <summary>Attend une connexion réseau avant les étapes qui en ont besoin (winget, téléchargements, jonction).</summary>
    public bool WaitForNetwork { get; set; } = true;

    public int NetworkTimeoutSeconds { get; set; } = 300;

    /// <summary>Supprime les copies du fichier de réponses (qui peuvent contenir des secrets) à la fin.</summary>
    public bool CleanupAnswerFiles { get; set; } = true;

    /// <summary>Supprime les installateurs copiés dans l'image une fois l'installation terminée.</summary>
    public bool DeletePayloadWhenDone { get; set; } = true;

    /// <summary>Redémarre à la fin de SetupComplete (forcé si une jonction au domaine l'exige).</summary>
    public bool RebootWhenDone { get; set; }

    /// <summary>
    /// Nombre maximal de redémarrages demandés par <see cref="SoftwareItem.RestartAfter"/> dans une phase ; au-delà, la suite
    /// continue sans redémarrer.
    /// </summary>
    public int MaximumRestarts { get; set; } = 10;

    /// <summary>Journaux sur le poste déployé.</summary>
    public string LogDirectory { get; set; } = @"C:\Windows\Logs\NTLike";

    /// <summary>
    /// Installe les paquets winget en SYSTEM avec le module PowerShell <c>Microsoft.WinGet.Client</c> (méthode prise en charge
    /// par Microsoft en SYSTEM ; nécessite PSGallery) avant de se rabattre sur <c>winget.exe</c>.
    /// </summary>
    public bool WingetUseClientModule { get; set; }

    /// <summary>Script d'installation de Chocolatey téléchargé si choco.exe est absent du poste.</summary>
    public string ChocolateyBootstrapUrl { get; set; } = "https://community.chocolatey.org/install.ps1";

    /// <summary>Rapport de chaque ordinateur déployé.</summary>
    public ComputerReportOptions Report { get; set => field = value ?? new(); } = new();
}
