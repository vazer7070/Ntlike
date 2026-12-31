namespace Ntlike.Core.Languages;

/// <summary>Codes des langues dans le plan ; ceux de la validation du preset (<c>NTL-LANG-1xx</c>) sont dans <c>docs/presets.md</c>.</summary>
public static class LanguageIssueCodes
{
    /// <summary>Erreur : aucune source ne contient ces langues.</summary>
    public const string LanguageNotFound = "NTL-LANG-001";

    /// <summary>Information : composants de langue absents des sources.</summary>
    public const string FeatureNotFound = "NTL-LANG-002";

    /// <summary>Avertissement : aucune source pour les langues.</summary>
    public const string NoSource = "NTL-LANG-003";

    /// <summary>Avertissement : source introuvable ou illisible.</summary>
    public const string SourceUnusable = "NTL-LANG-004";

    /// <summary>Avertissement : la source est celle d'une autre version de Windows.</summary>
    public const string SourceVersion = "NTL-LANG-005";

    /// <summary>Information : langue de base ajoutée avec un module d'interface.</summary>
    public const string BaseAdded = "NTL-LANG-006";

    /// <summary>Avertissement : la langue par défaut n'est ni dans l'image, ni ajoutée.</summary>
    public const string DefaultMissing = "NTL-LANG-007";

    /// <summary>Avertissement : la langue par défaut est retirée.</summary>
    public const string DefaultRemoved = "NTL-LANG-008";

    /// <summary>Avertissement : cette édition n'accepte pas d'autre langue.</summary>
    public const string SingleLanguageEdition = "NTL-LANG-009";

    /// <summary>Avertissement : langue sans interface pour cette image (module d'interface sur Windows Server, langue retirée du catalogue).</summary>
    public const string NotAvailable = "NTL-LANG-010";

    /// <summary>Avertissement : langue de Windows PE absente des sources (WinRE, boot.wim).</summary>
    public const string WinPELanguageNotFound = "NTL-LANG-011";

    /// <summary>Avertissement : une édition par langue demande les éditions de l'image, inconnues ici.</summary>
    public const string LayoutUnknownEditions = "NTL-LANG-012";

    /// <summary>Information : éditions ajoutées, une par langue.</summary>
    public const string LayoutEditions = "NTL-LANG-013";

    /// <summary>Information : fichiers à télécharger au début de la construction.</summary>
    public const string ToDownload = "NTL-LANG-014";

    /// <summary>Avertissement : téléchargement impossible, ou refusé.</summary>
    public const string DownloadFailed = "NTL-LANG-015";

    /// <summary>Avertissement : Microsoft ne publie pas l'adresse de ce support.</summary>
    public const string NoPublicMedia = "NTL-LANG-016";

    /// <summary>Information : .NET Framework 3.5 installé au premier démarrage.</summary>
    public const string NetFx3AtFirstStart = "NTL-LANG-017";

    /// <summary>Avertissement : capacité prévue pour un autre type d'installation (Server Core).</summary>
    public const string CapabilityForOtherSystem = "NTL-LANG-018";

    /// <summary>Avertissement : textes du programme d'installation absents des sources.</summary>
    public const string SetupTextsNotFound = "NTL-LANG-019";
}
