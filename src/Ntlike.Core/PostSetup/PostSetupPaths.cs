using Ntlike.Core.Planning;

namespace Ntlike.Core.PostSetup;

/// <summary>
/// Noms et emplacements des fichiers produits par le module Post-installation, dans l'image (chemins relatifs à la
/// racine de l'image montée) et sur le poste déployé.
/// </summary>
public static class PostSetupPaths
{
    /// <summary>Repère écrit dans le SetupComplete.cmd de NTLike (permet de le reconnaître et de le remplacer).</summary>
    public const string SetupCompleteMarker = "NTLIKE-SETUPCOMPLETE";

    public const string SetupCompleteFileName = "SetupComplete.cmd";

    /// <summary>
    /// Nom donné au SetupComplete.cmd préexistant (OEM, MDT…) avant l'écriture de celui de NTLike, qui l'exécute dans un cmd.exe
    /// distinct (pas de <c>call</c> : un <c>exit</c> sans <c>/b</c> y fermerait aussi le script de NTLike).
    /// </summary>
    public const string OemSetupCompleteFileName = "SetupComplete.oem.cmd";

    /// <summary>Sauvegarde d'un <see cref="OemSetupCompleteFileName"/> remplacé (situation anormale signalée à la construction).</summary>
    public const string OemSetupCompleteBackupFileName = "SetupComplete.oem.old.cmd";

    /// <summary>Script principal (SetupComplete, SYSTEM).</summary>
    public const string PostSetupScriptName = "PostSetup.ps1";

    /// <summary>Script de la première ouverture de session.</summary>
    public const string FirstLogonScriptName = "FirstLogon.ps1";

    /// <summary>Commandes de première session du preset, une par ligne, que <see cref="FirstLogonScriptName"/> lance (<c>Get-NtlikeCommandsPath</c>).</summary>
    public const string FirstLogonCommandsFileName = "FirstLogonCommands.txt";

    /// <summary>Script exécuté par Active Setup à la première ouverture de session de chaque utilisateur.</summary>
    public const string UserFirstLogonScriptName = "UserFirstLogon.ps1";

    /// <summary>Script de la tâche planifiée de report (<see cref="DeferredTaskFullName"/>).</summary>
    public const string DeferredScriptName = "Deferred.ps1";

    /// <summary>Sous-dossier de <c>Scripts</c> des scripts personnalisés (<c>NN-nom.ps1|.cmd</c>).</summary>
    public const string CustomScriptsFolder = "Custom";

    /// <summary>Sous-dossier de <c>Scripts</c> des extraits contenant un secret (accès SYSTEM et Administrateurs, supprimé après usage).</summary>
    public const string SecretsFolder = "Secrets";

    /// <summary>
    /// Sous-dossier de <c>Scripts</c> des arguments secrets de la première ouverture de session (accès SYSTEM et Administrateurs,
    /// supprimé par FirstLogon.ps1).
    /// </summary>
    public const string LogonSecretsFolder = "LogonSecrets";

    /// <summary>Sous-dossier de <c>Scripts</c> des extraits sensibles par utilisateur (lisibles par tous les utilisateurs).</summary>
    public const string UserHooksFolder = "UserHooks";

    /// <summary>Tâche planifiée SYSTEM qui reprend les éléments reportés.</summary>
    public const string DeferredTaskFullName = @"\NTLike\PostSetupDeferred";

    /// <summary>Fichiers d'installation d'un paquet qui installe un seul logiciel (nom court : le client FOG extrait déjà loin de la racine).</summary>
    internal const string StandaloneFilesFolder = "Files";

    /// <summary>Préfixe des fichiers d'arguments secrets des logiciels.</summary>
    internal const string SoftwareSecretPrefix = "Software-";

    /// <summary>Préfixe des fichiers d'arguments secrets des scripts.</summary>
    internal const string ScriptSecretPrefix = "Script-";

    /// <summary>Tâche planifiée SYSTEM qui reprend PostSetup.ps1 après un redémarrage intermédiaire.</summary>
    public const string PostSetupResumeTaskFullName = @"\NTLike\PostSetupResume";

    /// <summary>Tâche planifiée qui reprend FirstLogon.ps1 à l'ouverture de session suivante du même administrateur.</summary>
    public const string FirstLogonResumeTaskFullName = @"\NTLike\FirstLogonResume";

    /// <summary>Script de lancement des déclencheurs autres que SetupComplete.cmd.</summary>
    public const string LaunchScriptName = "Launch.cmd";

    /// <summary>Définition de la tâche <see cref="LaunchTaskFullName"/>, que le service crée au premier démarrage.</summary>
    public const string LaunchTaskFileName = "Launch.xml";

    /// <summary>Tâche planifiée SYSTEM qui attend la fin de l'installation, puis lance PostSetup.ps1 si rien ne l'a fait.</summary>
    public const string LaunchTaskFullName = @"\NTLike\PostSetupLaunch";

    /// <summary>Service écrit dans l'image : il crée la tâche au premier démarrage, puis s'efface.</summary>
    public const string LaunchServiceName = "NTLikeLaunch";

    /// <summary>Clé de la ruche SYSTEM dont Windows exécute les valeurs autour de l'OOBE (sous-clés PreOobe et PostOobe).</summary>
    public const string FirstBootKey = @"Setup\FirstBoot";

    /// <summary>Nom de la valeur de NTLike dans <see cref="FirstBootKey"/>.</summary>
    public const string FirstBootValueName = "NTLike";

    /// <summary>Redémarrage demandé avant l'OOBE, à faire après elle (forme <c>.cmd</c>).</summary>
    public const string OwedRestartOnTarget = PayloadConventions.RootCmdExpression + @"\State\PostSetup.restart-owed";

    /// <summary>Dossier d'état de la phase système, relatif à la racine de la charge utile.</summary>
    internal const string StateFolder = "State";

    /// <summary>Dossier d'état de la première session (<see cref="FirstLogonMarkerOnTarget"/>), relatif à la racine de l'image.</summary>
    internal const string FirstLogonStateInImage = @"ProgramData\NTLike\State";

    /// <summary>Témoin de fin de PostSetup.ps1 : aucun déclencheur ne la relance.</summary>
    public const string PostSetupMarkerOnTarget = PayloadConventions.RootCmdExpression + @"\State\PostSetup.done";

    /// <summary>Avancement de PostSetup.ps1 pendant un redémarrage intermédiaire ; absent le reste du temps.</summary>
    public const string PostSetupResumeStateOnTarget = PayloadConventions.RootCmdExpression + @"\State\PostSetup.resume.json";

    /// <summary>Place des arguments secrets dans les arguments.</summary>
    public const string SecretPlaceholder = "{secret}";

    /// <summary>Description du paquet récupéré à la construction, dans son dossier <c>Software\NN-nom</c>.</summary>
    public const string EmbeddedPackageFileName = "ntlike-package.json";

    /// <summary>Valeur RunOnce de la machine qui lance FirstLogon.ps1 ; « ! » : supprimée après l'exécution.</summary>
    public const string RunOnceValueName = "!NTLikeFirstLogon";

    /// <summary>Valeur de Winlogon où la post-installation met de côté le nombre d'ouvertures de session automatiques à rendre.</summary>
    internal const string AutoLogonValueName = "NTLikeAutoLogonCount";

    /// <summary>Ordre de la commande FirstLogonCommands contribuée (après les commandes du preset).</summary>
    public const int FirstLogonCommandOrder = 1000;

    /// <summary>Dossier des journaux par défaut, sous forme <c>.cmd</c>.</summary>
    public const string DefaultLogDirectory = @"%SystemRoot%\Logs\NTLike";

    /// <summary>Témoin d'exécution de FirstLogon.ps1 sur le poste.</summary>
    public const string FirstLogonMarkerOnTarget = @"%ProgramData%\NTLike\State\FirstLogon.done";

    /// <summary>État des éléments reportés sur le poste.</summary>
    public const string DeferredStateOnTarget = PayloadConventions.RootCmdExpression + @"\State\Deferred.json";

    /// <summary>Journaux des scripts exécutés dans le contexte de l'utilisateur.</summary>
    public const string UserLogDirectoryOnTarget = @"%LOCALAPPDATA%\NTLike";

    /// <summary><c>Windows\Setup\Scripts\SetupComplete.cmd</c>.</summary>
    public static string SetupCompleteInImage => PayloadConventions.SetupScriptsInImage + @"\" + SetupCompleteFileName;

    /// <summary><c>Windows\Setup\Scripts\SetupComplete.oem.cmd</c>.</summary>
    public static string OemSetupCompleteInImage => PayloadConventions.SetupScriptsInImage + @"\" + OemSetupCompleteFileName;

    /// <summary>Chemin dans l'image d'un script généré (ex. <c>Windows\Setup\NTLike\Scripts\PostSetup.ps1</c>).</summary>
    public static string ScriptInImage(string fileName) => PayloadConventions.InImage(PayloadConventions.ScriptsFolder, fileName);

    /// <summary>Chemin sur le poste, avec <c>%SystemRoot%</c>, d'un script généré.</summary>
    public static string ScriptOnTarget(string fileName) =>
        PayloadConventions.RootCmdExpression + @"\" + PayloadConventions.ScriptsFolder + @"\" + fileName;
}
