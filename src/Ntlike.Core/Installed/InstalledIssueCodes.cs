namespace Ntlike.Core.Installed;

/// <summary>Codes du domaine <c>HOST</c> : Windows installé.</summary>
public static class InstalledIssueCodes
{
    /// <summary>Parties du preset sans effet sur un Windows installé.</summary>
    public const string Ignored = "NTL-HOST-001";

    /// <summary>Preset Linux.</summary>
    public const string NotWindows = "NTL-HOST-002";

    /// <summary>Le preset ne demande rien à un Windows installé.</summary>
    public const string NothingToDo = "NTL-HOST-003";

    /// <summary>Retrait sans retour possible sur un Windows en service.</summary>
    public const string Irreversible = "NTL-HOST-004";

    /// <summary>Partie qu'un Windows éteint ne peut pas recevoir.</summary>
    public const string OnlineOnly = "NTL-HOST-005";

    /// <summary>Pas de point de restauration.</summary>
    public const string NoRestorePoint = "NTL-HOST-006";

    /// <summary>Image d'origine des réparations introuvable.</summary>
    public const string NoSource = "NTL-HOST-007";

    /// <summary>Parties du preset qu'une mise à niveau sur place ne lit pas.</summary>
    public const string UpgradeIgnores = "NTL-HOST-008";

    /// <summary>Support de mise à niveau introuvable.</summary>
    public const string NoMedia = "NTL-HOST-009";

    /// <summary>Contrôle fait avant une mise à niveau.</summary>
    public const string UpgradeCheck = "NTL-HOST-010";

    /// <summary>Changement d'édition, avec les deux éditions.</summary>
    public const string EditionChange = "NTL-HOST-011";

    /// <summary>Changement d'édition sans clé connue pour l'édition voulue.</summary>
    public const string EditionKeyMissing = "NTL-HOST-012";

    /// <summary>Changement d'édition à faire à la main : la clé serait sur une ligne de commande.</summary>
    public const string EditionByHand = "NTL-HOST-013";

    /// <summary>L'édition vient d'une clé KMS publique, qui n'active pas Windows.</summary>
    public const string EditionPublicKey = "NTL-HOST-014";

    /// <summary>La clé est celle d'une autre édition que celle du preset ou de Windows.</summary>
    public const string EditionOtherKey = "NTL-HOST-015";

    /// <summary>Langues que Windows Update donnera.</summary>
    public const string LanguagesFromUpdate = "NTL-HOST-016";

    /// <summary>Langues qu'aucune source permise ne donne.</summary>
    public const string LanguagesNotFound = "NTL-HOST-017";

    /// <summary>Les comptes existants gardent leur langue.</summary>
    public const string LanguageOfAccounts = "NTL-HOST-018";

    /// <summary>WinRE demandé, sans mise à jour ni pilote pour lui.</summary>
    public const string NothingForRecovery = "NTL-HOST-020";

    /// <summary>Retraits à refaire après une mise à jour, sans aucun retrait.</summary>
    public const string NothingToRemoveAgain = "NTL-HOST-101";

    /// <summary>Arguments de Setup incompatibles avec une mise à niveau.</summary>
    public const string UpgradeArguments = "NTL-HOST-104";
}
