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
}
