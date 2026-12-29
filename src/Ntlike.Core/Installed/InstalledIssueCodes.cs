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

    /// <summary>Retraits à refaire après une mise à jour, sans aucun retrait.</summary>
    public const string NothingToRemoveAgain = "NTL-HOST-101";

    /// <summary>Mise à niveau sur place sans support.</summary>
    public const string UpgradeWithoutMedia = "NTL-HOST-102";

    /// <summary>Support sur un lecteur local, lu par des ordinateurs qui ne l'ont pas.</summary>
    public const string UpgradeLocalMedia = "NTL-HOST-103";

    /// <summary>Arguments de Setup incompatibles avec une mise à niveau.</summary>
    public const string UpgradeArguments = "NTL-HOST-104";

    /// <summary>Snapin de mise à niveau demandé sans FOG.</summary>
    public const string UpgradeWithoutFog = "NTL-HOST-105";
}
