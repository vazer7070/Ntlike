namespace Ntlike.Core.Compose;

/// <summary>Codes des compositions : <c>NTL-CMP-0xx</c> erreurs, <c>NTL-CMP-1xx</c> avertissements.</summary>
public static class ComposeIssueCodes
{
    public const string InvalidName = "NTL-CMP-001";
    public const string InvalidSystem = "NTL-CMP-002";
    public const string InvalidEdition = "NTL-CMP-003";
    public const string InvalidLanguage = "NTL-CMP-004";
    public const string InvalidBuild = "NTL-CMP-005";

    /// <summary>Aucun support publié ne répond à la demande, ou le catalogue Microsoft Update n'a pas la mise à jour choisie.</summary>
    public const string NotPublished = "NTL-CMP-006";

    /// <summary>Catalogue ou dépôt injoignable : impossible de dire s'il y a du nouveau.</summary>
    public const string Unreachable = "NTL-CMP-007";

    /// <summary>Preset absent, illisible ou d'un autre système.</summary>
    public const string InvalidPreset = "NTL-CMP-008";

    /// <summary>Image de départ absente ou illisible.</summary>
    public const string InvalidSource = "NTL-CMP-009";

    /// <summary>Cet ordinateur ne peut pas construire l'image.</summary>
    public const string CannotBuildHere = "NTL-CMP-010";

    /// <summary>L'essai demandé ne peut pas se faire sur cet ordinateur.</summary>
    public const string CannotTry = "NTL-CMP-011";

    /// <summary>Emplacement du résultat inutilisable.</summary>
    public const string InvalidOutput = "NTL-CMP-012";

    /// <summary>La langue n'est pas publiée : elle est ajoutée à un support d'une autre langue.</summary>
    public const string LanguageAdded = "NTL-CMP-101";

    /// <summary>L'image gardée n'a pas pu être lue.</summary>
    public const string KeptImageUnread = "NTL-CMP-102";

    /// <summary>L'image sera publiée sans essai.</summary>
    public const string PublishedUntried = "NTL-CMP-103";

    /// <summary>Place libre insuffisante.</summary>
    public const string LowDiskSpace = "NTL-CMP-104";

    /// <summary>Le plan d'une image Linux demande son fichier.</summary>
    public const string PlanAfterDownload = "NTL-CMP-105";

    /// <summary>Une autre composition gardée écrit au même emplacement.</summary>
    public const string SharedOutput = "NTL-CMP-106";

    /// <summary>Le preset fige un build : il vaut pour la composition, ou elle garde le sien.</summary>
    public const string PresetBuild = "NTL-CMP-107";
}
