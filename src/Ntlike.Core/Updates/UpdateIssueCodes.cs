namespace Ntlike.Core.Updates;

/// <summary>
/// Codes des problèmes signalés pendant la planification des mises à jour (plage NTL-UPD-0xx ; la validation du preset
/// utilise NTL-UPD-1xx).
/// </summary>
public static class UpdateIssueCodes
{
    /// <summary>Paquet sans chemin (erreur).</summary>
    public const string PathEmpty = "NTL-UPD-001";

    /// <summary>Fichier ou dossier introuvable, ou chemin <c>{media}</c> sans support (erreur).</summary>
    public const string NotFound = "NTL-UPD-002";

    /// <summary>Extension non prise en charge : .msu ou .cab attendu (erreur pour un fichier vérifié, avertissement sinon).</summary>
    public const string UnsupportedExtension = "NTL-UPD-003";

    /// <summary>Dossier sans aucun .msu ni .cab (avertissement).</summary>
    public const string EmptyFolder = "NTL-UPD-004";

    /// <summary>Paquet non applicable à une image ciblée, donc ignoré pour elle (information ou avertissement).</summary>
    public const string NotApplicable = "NTL-UPD-005";

    /// <summary>Architecture du paquet différente de celle de l'image : paquet ignoré (avertissement).</summary>
    public const string ArchitectureMismatch = "NTL-UPD-006";

    /// <summary>Type du paquet non reconnu : traité comme « autre » (avertissement).</summary>
    public const string UnknownKind = "NTL-UPD-007";

    /// <summary>Plusieurs mises à jour cumulatives pour une build antérieure à Windows 11 24H2 (avertissement).</summary>
    public const string MultipleCumulative = "NTL-UPD-008";

    /// <summary>Dossier non parcouru (entrées non lisibles) : ajouté tel quel à DISM (information).</summary>
    public const string FolderAddedAsIs = "NTL-UPD-009";

    /// <summary>Mise à jour dynamique du programme d'installation sans support (avertissement).</summary>
    public const string SetupUpdateWithoutMedia = "NTL-UPD-010";

    /// <summary><c>/ResetBase</c> : mises à jour intégrées non désinstallables (avertissement).</summary>
    public const string ResetBase = "NTL-UPD-011";

    /// <summary>Nettoyage du magasin avancé avant l'activation des fonctionnalités (information).</summary>
    public const string EarlyCleanup = "NTL-UPD-012";

    /// <summary>Mises à jour .NET reportées après l'activation de NetFx3 (information).</summary>
    public const string DotNetDeferred = "NTL-UPD-013";

    /// <summary>WinRE : la mise à jour cumulative n'est ajoutée que pour sa pile de maintenance (information).</summary>
    public const string WinRECumulative = "NTL-UPD-014";

    /// <summary>Capacités ajoutées avant la mise à jour cumulative (information).</summary>
    public const string CapabilitiesBeforeCumulative = "NTL-UPD-015";

    /// <summary>Mise à jour cumulative cible ambiguë (numéros KB absents ou identiques) (avertissement).</summary>
    public const string AmbiguousTarget = "NTL-UPD-016";

    /// <summary>Mise à jour cumulative et points de contrôle copiés dans un dossier dédié (information).</summary>
    public const string CheckpointStaging = "NTL-UPD-017";

    /// <summary>Mise à jour cumulative appliquée de nouveau après l'activation de .NET Framework 3.5 (information).</summary>
    public const string CumulativeReapplied = "NTL-UPD-018";

    /// <summary>
    /// Mise à jour dynamique du programme d'installation développée dans le support alors que boot.wim #2, dont setup.exe et
    /// setuphost.exe doivent être les mêmes, n'est pas traité (avertissement).
    /// </summary>
    public const string SetupUpdateWithoutBootImage = "NTL-UPD-019";

    /// <summary>Mises à jour en ligne : aucun type choisi (avertissement, contrôle du preset).</summary>
    public const string OnlineWithoutKinds = "NTL-UPD-020";

    /// <summary>Mises à jour en ligne : type qui ne se cherche pas (avertissement, contrôle du preset).</summary>
    public const string OnlineUnsupportedKind = "NTL-UPD-021";

    /// <summary>Mises à jour en ligne : dossier incorrect (erreur, contrôle du preset).</summary>
    public const string OnlineInvalidFolder = "NTL-UPD-022";

    /// <summary>Mises à jour qui seront cherchées ou téléchargées au lancement (information).</summary>
    public const string OnlineToDownload = "NTL-UPD-023";

    /// <summary>Catalogue ou téléchargement en échec : dernière réponse ou derniers fichiers téléchargés utilisés (avertissement).</summary>
    public const string OnlineLastFilesUsed = "NTL-UPD-024";

    /// <summary>Catalogue ou téléchargement en échec, sans fichier déjà téléchargé (erreur).</summary>
    public const string OnlineUnavailable = "NTL-UPD-025";

    /// <summary>Version de Windows inconnue : rien n'est cherché, ou l'édition reçoit les mises à jour des autres (avertissement).</summary>
    public const string OnlineUnknownVersion = "NTL-UPD-026";

    /// <summary>Les éditions n'ont pas toutes les mêmes mises à jour : une recherche par version, et celle de boot.wim (information).</summary>
    public const string OnlineSeveralVersions = "NTL-UPD-027";

    /// <summary>Type non cherché, son image n'étant pas traitée (information).</summary>
    public const string OnlineKindSkipped = "NTL-UPD-028";

    /// <summary>Aucune mise à jour de ce type dans le catalogue (avertissement pour la cumulative, information sinon).</summary>
    public const string OnlineNotFound = "NTL-UPD-029";

    /// <summary>Mises à jour déjà contenues dans l'image ou déjà indiquées dans le preset (information).</summary>
    public const string OnlineAlreadyThere = "NTL-UPD-030";

    /// <summary>Présence de la mise à jour non confirmée dans cette image (information).</summary>
    public const string OnlineUnverified = "NTL-UPD-031";

    /// <summary>Un paquet est réservé à une édition que la construction ne traite pas (avertissement).</summary>
    public const string UnknownEdition = "NTL-UPD-032";

    /// <summary>Support terminé : mises à jour qui n'existent plus, ou qui ne s'intègrent pas à une image (avertissement).</summary>
    public const string SupportEnded = "NTL-UPD-033";

    /// <summary>Langue, capacité ou .NET 3.5 ajoutés à une image à jour sans sa mise à jour cumulative (information).</summary>
    public const string CumulativeNeeded = "NTL-UPD-034";

    /// <summary>Un fichier de Microsoft Defender indiqué dans le preset est introuvable (erreur).</summary>
    public const string DefenderKit = "NTL-UPD-035";

    /// <summary>Un composant ne s'installe pas dans cette image, et pourquoi (avertissement).</summary>
    public const string ComponentUnavailable = "NTL-UPD-036";

    /// <summary>L'édition repart d'une image déjà mise à jour (information).</summary>
    public const string ServicedImageUsed = "NTL-UPD-037";

    /// <summary>L'image mise à jour ne peut pas être gardée, et pourquoi (information).</summary>
    public const string ServicedImageUnavailable = "NTL-UPD-038";

    /// <summary>L'image de départ dépasse déjà le build choisi (avertissement).</summary>
    public const string OnlineBuildPassed = "NTL-UPD-039";

    /// <summary>Build choisi illisible (erreur, contrôle du preset).</summary>
    public const string OnlineInvalidBuild = "NTL-UPD-040";
}
