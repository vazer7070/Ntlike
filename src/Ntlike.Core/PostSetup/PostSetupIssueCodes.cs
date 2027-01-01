namespace Ntlike.Core.PostSetup;

/// <summary>Codes des problèmes signalés par le module Post-installation (<c>NTL-POST-NNN</c>).</summary>
public static class PostSetupIssueCodes
{
    /// <summary>Erreur : fichier source local introuvable (entrées lisibles).</summary>
    public const string SourceNotFound = "NTL-POST-001";

    /// <summary>Erreur : adresse source qui n'est ni https ni http. Avertissement : adresse http sans empreinte.</summary>
    public const string SourceNotHttps = "NTL-POST-002";

    /// <summary>Erreur : source obligatoire (Msi, Exe, Msix, PowerShell) absente.</summary>
    public const string SourceRequired = "NTL-POST-003";

    /// <summary>Erreur : identifiant de paquet obligatoire (Winget, Chocolatey) absent.</summary>
    public const string PackageIdRequired = "NTL-POST-004";

    /// <summary>Avertissement : source ignorée pour un paquet winget ou Chocolatey.</summary>
    public const string SourceIgnored = "NTL-POST-005";

    /// <summary>Avertissement : extension de fichier inattendue pour le type de logiciel.</summary>
    public const string UnexpectedExtension = "NTL-POST-006";

    /// <summary>Avertissement : programme d'installation .exe sans arguments silencieux.</summary>
    public const string ExeWithoutArguments = "NTL-POST-007";

    /// <summary>Information : arguments MSI redondants (déjà ajoutés par NTLike).</summary>
    public const string RedundantMsiArguments = "NTL-POST-008";

    /// <summary>Avertissement : élément dépendant du réseau alors que l'attente du réseau est désactivée.</summary>
    public const string NetworkWithoutWait = "NTL-POST-009";

    /// <summary>Information : winget en SYSTEM n'est pas pris en charge par Microsoft (méthode de terrain et report).</summary>
    public const string WingetAsSystem = "NTL-POST-010";

    /// <summary>Erreur : type Command sans source ni ligne de commande.</summary>
    public const string CommandWithoutCommandLine = "NTL-POST-011";

    /// <summary>Erreur : script sans chemin ni contenu.</summary>
    public const string ScriptWithoutContent = "NTL-POST-012";

    /// <summary>Erreur : fichier de script introuvable (entrées lisibles).</summary>
    public const string ScriptNotFound = "NTL-POST-013";

    /// <summary>Avertissement : chemin et contenu renseignés tous les deux (le contenu l'emporte).</summary>
    public const string ScriptPathAndContent = "NTL-POST-014";

    /// <summary>Avertissement : script .ps1 non ASCII sans BOM (lu en ANSI par Windows PowerShell 5.1).</summary>
    public const string ScriptWithoutBom = "NTL-POST-015";

    /// <summary>Information : script .cmd en ligne non ASCII écrit en UTF-8 précédé de <c>chcp 65001</c>.</summary>
    public const string CmdUtf8 = "NTL-POST-016";

    /// <summary>Erreur : empreinte SHA-256 mal formée.</summary>
    public const string InvalidSha256 = "NTL-POST-017";

    /// <summary>Avertissement : copie du dossier entier impossible pour une URL (option ignorée).</summary>
    public const string CopyWholeFolderWithUrl = "NTL-POST-018";

    /// <summary>Avertissement : dossier des journaux invalide (valeur par défaut utilisée).</summary>
    public const string InvalidLogDirectory = "NTL-POST-019";

    /// <summary>Information : FirstLogon.ps1 lancé par une valeur RunOnce de la machine (aucun fichier de réponses sûr).</summary>
    public const string RunOnceFallback = "NTL-POST-020";

    /// <summary>Avertissement : secret dans un extrait ou un script exécuté pour chaque utilisateur (lisible par tous).</summary>
    public const string SecretForEveryUser = "NTL-POST-021";

    /// <summary>Avertissement : winget ou Chocolatey dans le contexte de l'utilisateur.</summary>
    public const string PackageManagerInUserContext = "NTL-POST-022";

    /// <summary>Information : paquet MSIX installé pour l'utilisateur courant seulement (phase d'ouverture de session).</summary>
    public const string MsixPerUser = "NTL-POST-023";

    /// <summary>Avertissement : liste de codes de succès vide (0 utilisé).</summary>
    public const string EmptySuccessExitCodes = "NTL-POST-024";

    /// <summary>Information : élément sans nom (nom par défaut utilisé).</summary>
    public const string MissingName = "NTL-POST-025";

    /// <summary>Avertissement : arguments ignorés pour ce type.</summary>
    public const string ArgumentsIgnored = "NTL-POST-026";

    /// <summary>Avertissement : version ignorée pour ce type.</summary>
    public const string VersionIgnored = "NTL-POST-027";

    /// <summary>Erreur : identifiant de paquet invalide.</summary>
    public const string InvalidPackageId = "NTL-POST-028";

    /// <summary>Avertissement : identifiant winget de la source msstore (non utilisable en SYSTEM).</summary>
    public const string MsStoreId = "NTL-POST-029";

    /// <summary>Erreur : version de paquet invalide.</summary>
    public const string InvalidVersion = "NTL-POST-030";

    /// <summary>Avertissement : délai illimité (un programme bloqué bloque la post-installation).</summary>
    public const string UnlimitedTimeout = "NTL-POST-031";

    /// <summary>Information : suppression des fichiers de réponses reportée après la première ouverture de session.</summary>
    public const string AnswerFileCleanupDeferred = "NTL-POST-032";

    /// <summary>Information : SetupComplete.cmd n'est pas exécuté avec une clé du canal OEM (éditions clientes hors Enterprise).</summary>
    public const string OemKeySkipsSetupComplete = "NTL-POST-033";

    /// <summary>Avertissement : extrait contribué vide (ignoré).</summary>
    public const string EmptyHook = "NTL-POST-034";

    /// <summary>Erreur : adresse d'installation de Chocolatey inutilisable. Avertissement : adresse http.</summary>
    public const string ChocolateyBootstrapNotHttps = "NTL-POST-035";

    /// <summary>Avertissement : winget indisponible sur cette build (Windows Server 2022, Windows 10 antérieur à 1809).</summary>
    public const string WingetUnsupportedBuild = "NTL-POST-036";

    /// <summary>Avertissement : installation pour la machine dans la phase de chaque utilisateur (sans élévation).</summary>
    public const string ElevationRequiredForEveryUser = "NTL-POST-037";

    /// <summary>Erreur : identifiants dans l'URL source.</summary>
    public const string UrlWithCredentials = "NTL-POST-038";

    /// <summary>Avertissement : extension du script incohérente avec son type.</summary>
    public const string ScriptKindMismatch = "NTL-POST-039";

    /// <summary>Information : phase FirstLogon exécutée avec les droits du premier utilisateur.</summary>
    public const string FirstLogonContext = "NTL-POST-040";

    /// <summary>Erreur : CopyWholeFolder désignerait la racine d'un lecteur ou d'un partage.</summary>
    public const string CopyWholeFolderRoot = "NTL-POST-041";

    /// <summary>
    /// Avertissement : un script ou un logiciel de la phase SetupComplete semble lancer sysprep.exe sous le compte SYSTEM (non
    /// pris en charge par Microsoft sur Windows 11 24H2/25H2 et Windows Server 2025).
    /// </summary>
    public const string SysprepAsSystem = "NTL-POST-042";

    /// <summary>
    /// Avertissement : fichier .reg dont les clés ne vont pas avec la phase (HKEY_CURRENT_USER sous SYSTEM, HKEY_LOCAL_MACHINE sans
    /// élévation).
    /// </summary>
    public const string RegistryHiveContext = "NTL-POST-043";

    /// <summary>Erreur : dossier de travail qui n'est pas un chemin Windows.</summary>
    public const string InvalidWorkingDirectory = "NTL-POST-044";

    /// <summary>Erreur : détection sans son critère (code de produit, chemin, clé ou script).</summary>
    public const string InvalidDetection = "NTL-POST-045";

    /// <summary>Avertissement : fichier .reg sans en-tête, que reg.exe refusera.</summary>
    public const string InvalidRegFile = "NTL-POST-046";

    /// <summary>Avertissement : arguments secrets d'un gestionnaire de paquets, qui peut écrire sa ligne de commande dans son journal.</summary>
    public const string SecretInPackageManagerLog = "NTL-POST-047";

    /// <summary>Avertissement : options winget sans effet pour un paquet récupéré à la construction.</summary>
    public const string EmbeddedWingetArguments = "NTL-POST-048";

    /// <summary>Avertissement : commandes de première session du fichier de réponses qu'un redémarrage de la post-installation peut couper.</summary>
    public const string FirstLogonCommandsCut = "NTL-POST-049";

    /// <summary>Avertissement : lancement avant l'OOBE d'éléments qui ont besoin du réseau.</summary>
    public const string BeforeOobeNetwork = "NTL-POST-050";

    /// <summary>Avertissement : lancement à la première session ; un poste où personne n'ouvre de session n'est pas configuré.</summary>
    public const string WaitsForLogon = "NTL-POST-051";

    /// <summary>Avertissement : Windows antérieur à 8.1 et à Server 2012 R2, sans PowerShell 4.0 ; rien de la post-installation ne s'exécutera.</summary>
    public const string PowerShellTooOld = "NTL-POST-052";

    /// <summary>Avertissement : paquet MSI pour un seul utilisateur, installé avant qu'une session soit ouverte.</summary>
    public const string PerUserBeforeSession = "NTL-POST-053";
}
