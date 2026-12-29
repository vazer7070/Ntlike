namespace Ntlike.Core.SecureBoot;

/// <summary>Codes de Secure Boot : 001 et suivants au plan, 101 et suivants au contrôle d'un preset.</summary>
public static class SecureBootIssues
{
    /// <summary>Information : support à deux chargeurs, dont l'ISO n'emploie qu'un.</summary>
    public const string BothLoaders = "NTL-SB-001";

    /// <summary>Avertissement : la révocation du PCA 2011 ne se défait pas.</summary>
    public const string Revocation = "NTL-SB-002";

    /// <summary>Avertissement : le SVN minimal ne se défait pas.</summary>
    public const string MinimumVersion = "NTL-SB-003";

    /// <summary>Avertissement : le preset révoque 2011 et fait une ISO signée en 2011.</summary>
    public const string RevokedMedia = "NTL-SB-101";

    /// <summary>Avertissement : le preset révoque 2011 et fait un kit réseau signé en 2011.</summary>
    public const string RevokedKit = "NTL-SB-102";

    /// <summary>Avertissement : le fichier annoncé par le DHCP n'est pas signé.</summary>
    public const string UnsignedPxe = "NTL-SB-103";

    /// <summary>Avertissement : étape demandée sans celle qui la précède.</summary>
    public const string MissingStep = "NTL-SB-104";
}
