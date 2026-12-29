namespace Ntlike.Core.Drivers;

/// <summary>
/// Codes des problèmes signalés pendant la planification des pilotes (plage NTL-DRV-0xx ; la validation du preset utilise
/// NTL-DRV-1xx).
/// </summary>
public static class DriverIssueCodes
{
    /// <summary>Source de pilotes sans chemin (erreur).</summary>
    public const string PathEmpty = "NTL-DRV-001";

    /// <summary>Fichier ou dossier introuvable, ou chemin <c>{media}</c> sans support (erreur).</summary>
    public const string NotFound = "NTL-DRV-002";

    /// <summary>Dossier sans aucun fichier .inf (avertissement).</summary>
    public const string NoInf = "NTL-DRV-003";

    /// <summary>Pilotes ignorés car ils ne déclarent pas l'architecture de l'image (avertissement).</summary>
    public const string ArchitectureSkipped = "NTL-DRV-004";

    /// <summary>Source non inspectée à la planification (entrées non lisibles) : passée telle quelle à DISM (information).</summary>
    public const string NotInspected = "NTL-DRV-005";

    /// <summary><c>/ForceUnsigned</c> ignoré : l'option ne concerne que les images x64 (avertissement).</summary>
    public const string ForceUnsignedIgnored = "NTL-DRV-006";

    /// <summary>Fichier .inf illisible ou sans section reconnue : conservé et laissé à DISM (avertissement).</summary>
    public const string InfUnreadable = "NTL-DRV-007";

    /// <summary>Aucun pilote de la source ne s'applique à l'image : source ignorée pour elle (avertissement).</summary>
    public const string AllSkipped = "NTL-DRV-008";

    /// <summary>Fichier qui n'est pas un .inf (erreur).</summary>
    public const string NotAnInf = "NTL-DRV-009";

    /// <summary>Motif qui retire tous les pilotes tiers (avertissement).</summary>
    public const string RemovePatternTooBroad = "NTL-DRV-010";

    /// <summary>Pack de constructeur non obtenu (erreur).</summary>
    public const string PackUnavailable = "NTL-DRV-025";

    /// <summary>Pas de pack pour la version de l'image : le plus proche est utilisé (avertissement).</summary>
    public const string PackClosestVersion = "NTL-DRV-026";

    /// <summary>Le constructeur ne propose aucun pack Windows PE (avertissement).</summary>
    public const string PackWithoutWinPE = "NTL-DRV-027";

    /// <summary>Packs téléchargés au lancement (information).</summary>
    public const string PackToDownload = "NTL-DRV-028";

    /// <summary>Recherche impossible : pack déjà téléchargé ou dernière copie du catalogue (avertissement).</summary>
    public const string PackLastCopyUsed = "NTL-DRV-029";

    /// <summary>Plusieurs modèles correspondent au nom (erreur).</summary>
    public const string PackAmbiguous = "NTL-DRV-030";

    /// <summary>Modèle introuvable : le pack du seul modèle au nom approchant est utilisé (avertissement).</summary>
    public const string PackOfAnotherModel = "NTL-DRV-031";

    /// <summary>Pilotes sans signature valide (avertissement).</summary>
    public const string SignatureInvalid = "NTL-DRV-032";

    /// <summary>Pilotes laissés de côté, inutiles au matériel importé (information).</summary>
    public const string NotNeeded = "NTL-DRV-033";

    /// <summary>Liste de matériel introuvable ou non reconnue, alors qu'un filtre en dépend : tous les pilotes sont ajoutés (avertissement).</summary>
    public const string HardwareUnreadable = "NTL-DRV-034";

    /// <summary>Aucun pilote de la source ne sert au matériel importé (avertissement).</summary>
    public const string NoneNeeded = "NTL-DRV-035";

    /// <summary>Exemplaires en trop d'un même pilote laissés de côté (information).</summary>
    public const string DuplicatesSkipped = "NTL-DRV-036";

    /// <summary>Liste de matériel introuvable ou non reconnue, dont seule la vérification dépend (avertissement).</summary>
    public const string HardwareIgnored = "NTL-DRV-037";

    /// <summary>Le kit réseau écrit le matériel des postes sur le partage : le compte doit pouvoir y écrire (information).</summary>
    public const string HardwareFolder = "NTL-DRV-038";
}
