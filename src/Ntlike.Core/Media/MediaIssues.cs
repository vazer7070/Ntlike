namespace Ntlike.Core.Media;

/// <summary>
/// Codes des problèmes signalés par <see cref="MediaPlanner"/> : <c>NTL-MEDIA-*</c> pour la préparation de la source,
/// <c>NTL-ISO-*</c> pour la création de l'ISO. Codes stables, référencés par la documentation et les tests.
/// </summary>
public static class MediaIssues
{
    /// <summary>Erreur : le fichier ISO source est introuvable (vérifié si les entrées du plan sont lisibles).</summary>
    public const string IsoSourceNotFound = "NTL-MEDIA-001";

    /// <summary>Erreur : le dossier de support source est introuvable (vérifié si les entrées du plan sont lisibles).</summary>
    public const string MediaFolderNotFound = "NTL-MEDIA-002";

    /// <summary>Erreur : le dossier de support ne contient ni <c>sources\install.wim</c>, ni <c>install.esd</c>, ni <c>install.swm</c>.</summary>
    public const string InstallImageMissing = "NTL-MEDIA-003";

    /// <summary>Information : le dossier de support est modifié sur place (copie dans l'espace de travail désactivée).</summary>
    public const string MediaFolderInPlace = "NTL-MEDIA-004";

    /// <summary>Erreur : le dossier de support contient l'espace de travail, ou se trouve dans son dossier <c>Media</c>.</summary>
    public const string SourceOverlapsWorkspace = "NTL-MEDIA-005";

    /// <summary>Information : le dossier de support est déjà le dossier <c>Media</c> de l'espace de travail (aucune copie).</summary>
    public const string SourceIsWorkspaceMedia = "NTL-MEDIA-006";

    /// <summary>Erreur : l'ISO source se trouve dans le dossier <c>Media</c> de l'espace de travail, qui est vidé avant la copie.</summary>
    public const string IsoInsideWorkspaceMedia = "NTL-MEDIA-007";

    /// <summary>Information : une édition est déjà montée (<c>ExistingMountDirectory</c>) : le support préparé est réutilisé tel quel.</summary>
    public const string MediaReused = "NTL-MEDIA-008";

    /// <summary>Erreur : aucune source n'est indiquée.</summary>
    public const string SourceMissing = "NTL-MEDIA-009";

    /// <summary>Avertissement : le dossier de support contient plusieurs images d'installation.</summary>
    public const string SeveralInstallImages = "NTL-MEDIA-010";

    /// <summary>Avertissement : le dossier de support ne contient pas <c>sources\boot.wim</c> (support non amorçable).</summary>
    public const string BootImageMissing = "NTL-MEDIA-011";

    /// <summary>Erreur : le chemin de l'ISO ou du dossier de support source n'est pas un chemin absolu.</summary>
    public const string SourcePathNotRooted = "NTL-MEDIA-012";

    /// <summary>Avertissement : contenu ajouté au support alors que la source n'en a pas.</summary>
    public const string ContentWithoutMedia = "NTL-MEDIA-020";

    /// <summary>Erreur : chemin du support vide, absolu, hors de la racine ou invalide.</summary>
    public const string InvalidPath = "NTL-MEDIA-021";

    /// <summary>Avertissement : fichier nécessaire au démarrage ou à l'installation remplacé ou retiré.</summary>
    public const string CriticalFile = "NTL-MEDIA-022";

    /// <summary>Erreur : fichier à copier sur le support introuvable ou non indiqué.</summary>
    public const string ContentSourceNotFound = "NTL-MEDIA-023";

    /// <summary>Erreur : clé de <c>sources\PID.txt</c> qui n'a pas la forme d'une clé de produit.</summary>
    public const string InvalidProductKey = "NTL-MEDIA-024";

    /// <summary>Avertissement : la copie remplace le fichier de réponses écrit par NTLike.</summary>
    public const string AnswerFileReplaced = "NTL-MEDIA-025";

    /// <summary>Erreur (ISO demandée pour cette construction) ou avertissement (option du preset) : la source n'est pas un support complet.</summary>
    public const string IsoWithoutMedia = "NTL-ISO-001";

    /// <summary>Avertissement : l'étiquette de volume n'est pas valide ; une étiquette corrigée est utilisée.</summary>
    public const string InvalidLabel = "NTL-ISO-002";

    /// <summary>Avertissement : oscdimg.exe (ADK) est introuvable ; l'ISO est créée avec IMAPI2.</summary>
    public const string ImapiFallback = "NTL-ISO-003";

    /// <summary>Avertissement : l'étiquette est raccourcie ou adaptée pour IMAPI2 (15 caractères au plus).</summary>
    public const string ImapiLabelAdjusted = "NTL-ISO-004";

    /// <summary>Erreur : l'ISO de sortie serait créée dans le support lui-même.</summary>
    public const string OutputInsideMedia = "NTL-ISO-005";

    /// <summary>Erreur : l'ISO de sortie remplacerait l'ISO source.</summary>
    public const string OutputIsSource = "NTL-ISO-006";

    /// <summary>Erreur : le chemin de l'ISO de sortie n'est pas valide.</summary>
    public const string InvalidOutputPath = "NTL-ISO-007";

    /// <summary>Information : support ARM64, démarrage UEFI seul (pas de démarrage BIOS).</summary>
    public const string Arm64UefiOnly = "NTL-ISO-008";

    /// <summary>Information : choix automatique des fichiers de démarrage « Windows UEFI CA 2023 ».</summary>
    public const string Uefi2023Auto = "NTL-ISO-009";

    /// <summary>Avertissement : fichiers « Windows UEFI CA 2023 » imposés (appareils non mis à jour non démarrables).</summary>
    public const string Uefi2023Forced = "NTL-ISO-010";

    /// <summary>Avertissement : un fichier du support dépasse 4 Go (limite FAT32 des clés USB).</summary>
    public const string Fat32Limit = "NTL-ISO-011";

    /// <summary>Erreur (ISO demandée pour cette construction) ou avertissement (option du preset) : une édition reste montée.</summary>
    public const string IsoWithMountedImage = "NTL-ISO-012";
}
