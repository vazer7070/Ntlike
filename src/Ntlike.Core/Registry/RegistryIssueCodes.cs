namespace Ntlike.Core.Registry;

/// <summary>
/// Codes des problèmes signalés par le module Registre (registre hors ligne, services, fichiers).
/// Ils sont stables : la documentation (<c>docs/dev/modules/b-registry-files.md</c>) et les tests s'y réfèrent.
/// </summary>
public static class RegistryIssueCodes
{
    /// <summary>Clé de registre invalide ou racine inconnue (erreur).</summary>
    public const string InvalidKey = "NTL-REG-001";

    /// <summary>Ruche ou racine absente d'une image : HARDWARE, HKCC, BCD, profil d'un utilisateur… (erreur).</summary>
    public const string UnsupportedHive = "NTL-REG-002";

    /// <summary>Jeu de contrôle explicite <c>ControlSet00N</c> : conservé, <c>CurrentControlSet</c> est conseillé (information).</summary>
    public const string ExplicitControlSet = "NTL-REG-003";

    /// <summary>Opérations <c>HKCU\Software\Classes</c> reportées à la première ouverture de session (information).</summary>
    public const string UserClassesDeferred = "NTL-REG-004";

    /// <summary>Opération ou donnée de valeur invalide (erreur).</summary>
    public const string InvalidOperation = "NTL-REG-005";

    /// <summary>Écriture dans une ruche gérée par Windows : SAM, SECURITY, COMPONENTS, DRIVERS, ELAM (avertissement).</summary>
    public const string ProtectedHive = "NTL-REG-006";

    /// <summary>Suppression d'une clé essentielle de la ruche (avertissement).</summary>
    public const string EssentialKeyDeleted = "NTL-REG-007";

    /// <summary>Réglage inconnu du catalogue (erreur).</summary>
    public const string UnknownTweak = "NTL-REG-010";

    /// <summary>Réglage non applicable à la build de l'image (avertissement, réglage ignoré).</summary>
    public const string TweakBuildNotApplicable = "NTL-REG-011";

    /// <summary>Édition inconnue : variante sûre appliquée ou applicabilité non vérifiée (avertissement).</summary>
    public const string TweakEditionUnknown = "NTL-REG-012";

    /// <summary>Réglage non applicable à l'édition de l'image (avertissement, réglage ignoré).</summary>
    public const string TweakEditionNotApplicable = "NTL-REG-013";

    /// <summary>Valeur protégée par UCPD : Windows peut refuser son écriture (avertissement).</summary>
    public const string TweakUcpdProtected = "NTL-REG-014";

    /// <summary>Réglages incompatibles sélectionnés ensemble (avertissement).</summary>
    public const string TweakConflict = "NTL-REG-015";

    /// <summary>Mise en garde propre à un réglage (avertissement).</summary>
    public const string TweakCaveat = "NTL-REG-016";

    /// <summary>Réglage risqué ou dangereux sélectionné (avertissement).</summary>
    public const string TweakRisky = "NTL-REG-017";

    /// <summary>Réglage sélectionné plusieurs fois (information).</summary>
    public const string TweakDuplicate = "NTL-REG-018";

    /// <summary>Identifiant de réglage vide (avertissement).</summary>
    public const string TweakEmptyId = "NTL-REG-019";

    /// <summary>Fichiers .reg illisibles au moment de la planification (aucune lecture des entrées disponible) (erreur).</summary>
    public const string RegFileInputsUnavailable = "NTL-REG-020";

    /// <summary>Fichier .reg introuvable (erreur).</summary>
    public const string RegFileNotFound = "NTL-REG-021";

    /// <summary>Erreur de syntaxe dans un fichier .reg (erreur).</summary>
    public const string RegFileSyntaxError = "NTL-REG-022";

    /// <summary>Remarque d'analyse d'un fichier .reg : échappement inconnu, valeur ignorée… (avertissement).</summary>
    public const string RegFileWarning = "NTL-REG-023";

    /// <summary>Fichier .reg sans aucune opération (avertissement).</summary>
    public const string RegFileEmpty = "NTL-REG-024";

    /// <summary>Fichier .reg REGEDIT4 décodé en Windows-1252 (information).</summary>
    public const string RegFileAnsiDecoded = "NTL-REG-025";

    /// <summary>Dossiers du menu Démarrer demandés pour une image d'avant Windows 11 (avertissement, rien n'est écrit).</summary>
    public const string StartFoldersUnsupported = "NTL-REG-026";

    /// <summary>Démasquage des paquets CBS demandé (avertissement : opération risquée).</summary>
    public const string UnhidePackagesRisky = "NTL-REG-030";

    /// <summary>Contournement des vérifications matérielles de Windows 11 écrit dans boot.wim (avertissement).</summary>
    public const string HardwareBypass = "NTL-REG-040";

    /// <summary>Contournement demandé alors que l'index 2 de boot.wim n'est pas traité (avertissement).</summary>
    public const string HardwareBypassNotApplied = "NTL-REG-041";

    /// <summary>Nom de service vide ou invalide (erreur).</summary>
    public const string InvalidServiceName = "NTL-SVC-001";

    /// <summary>Service absent du catalogue : modification appliquée telle quelle (information).</summary>
    public const string UnknownService = "NTL-SVC-002";

    /// <summary>Service sensible désactivé ou passé en manuel (avertissement).</summary>
    public const string SensitiveService = "NTL-SVC-003";

    /// <summary>Mode Boot ou System demandé pour un service (réservé aux pilotes) (avertissement).</summary>
    public const string DriverStartMode = "NTL-SVC-004";

    /// <summary>Service modifié plusieurs fois : la dernière modification l'emporte (avertissement).</summary>
    public const string DuplicateService = "NTL-SVC-005";

    /// <summary>Mode de démarrage invalide (erreur).</summary>
    public const string InvalidStartMode = "NTL-SVC-006";

    /// <summary>Source de copie vide (erreur).</summary>
    public const string FileSourceMissing = "NTL-FILE-001";

    /// <summary>Destination de copie invalide : vide, absolue hors de l'image, hors de la racine ou à travers un lien de compatibilité (erreur).</summary>
    public const string FileDestinationInvalid = "NTL-FILE-002";

    /// <summary>Destination critique de l'image (ruches, magasin de composants…) (avertissement).</summary>
    public const string FileDestinationCritical = "NTL-FILE-003";

    /// <summary>Fichier ou dossier source introuvable (erreur).</summary>
    public const string FileSourceNotFound = "NTL-FILE-004";

    /// <summary>
    /// Destination gérée par NTLike (<c>SetupComplete.cmd</c>, <c>Windows\Setup\NTLike</c>, <c>Panther\unattend.xml</c>) :
    /// le fichier copié peut être remplacé par un autre module (avertissement).
    /// </summary>
    public const string FileDestinationManaged = "NTL-FILE-005";

    /// <summary>Copie d'un dossier dans un emplacement qui contient des fichiers critiques, non vérifiable sans lecture des entrées (avertissement).</summary>
    public const string FileDestinationUnverified = "NTL-FILE-006";

    /// <summary>Fichier copié vers une destination sans extension ni séparateur final : renommé si ce dossier n'existe pas (avertissement).</summary>
    public const string FileDestinationAmbiguous = "NTL-FILE-007";

    /// <summary>Dossier <c>$OEM$</c> introuvable (erreur).</summary>
    public const string OemFolderNotFound = "NTL-FILE-010";

    /// <summary>Élément du dossier <c>$OEM$</c> non pris en charge : ignoré (avertissement).</summary>
    public const string OemFolderUnsupportedItem = "NTL-FILE-011";

    /// <summary>Dossier <c>$OEM$</c> examiné à l'exécution (information).</summary>
    public const string OemFolderRuntime = "NTL-FILE-012";

    /// <summary>Dossier <c>$OEM$</c> sans <c>$$</c> ni <c>$1</c> (avertissement).</summary>
    public const string OemFolderEmpty = "NTL-FILE-013";

    /// <summary>Disposition du menu Démarrer : extension non reconnue (erreur).</summary>
    public const string StartLayoutInvalid = "NTL-FILE-020";

    /// <summary>Disposition du menu Démarrer : format inadapté à la build (avertissement).</summary>
    public const string StartLayoutMismatch = "NTL-FILE-021";

    /// <summary>Disposition du menu Démarrer : build inconnue, format déduit de l'extension (information).</summary>
    public const string StartLayoutBuildUnknown = "NTL-FILE-022";

    /// <summary>Logo OEM : format ou dimensions inattendus (avertissement).</summary>
    public const string OemLogoFormat = "NTL-FILE-030";
}
