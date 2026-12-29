namespace Ntlike.Core.SecureBoot;

/// <summary>Codes de Secure Boot : 001 et suivants au plan, 101 et suivants au contrôle d'un preset.</summary>
public static class SecureBootIssues
{
    /// <summary>Information : support à deux chargeurs, dont l'ISO n'emploie qu'un.</summary>
    public const string BothLoaders = "NTL-SB-001";
}
