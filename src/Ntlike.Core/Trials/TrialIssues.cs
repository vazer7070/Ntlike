namespace Ntlike.Core.Trials;

/// <summary>Codes des problèmes d'un essai (<c>NTL-VM-…</c>).</summary>
public static class TrialIssues
{
    /// <summary>Image absente, ou d'une nature que l'essai ne sait pas démarrer.</summary>
    public const string Image = "NTL-VM-001";

    /// <summary>L'installation attendra quelqu'un devant l'écran.</summary>
    public const string Unanswered = "NTL-VM-002";

    /// <summary>Rien ne permet d'entrer dans la machine, ni compte ni PowerShell Direct : elle est contrôlée éteinte.</summary>
    public const string NoAccount = "NTL-VM-003";

    /// <summary>Le preset compte sur un réseau que la machine n'a pas.</summary>
    public const string Isolated = "NTL-VM-004";

    /// <summary>Windows 11 refuse cette machine.</summary>
    public const string Requirements = "NTL-VM-005";

    /// <summary>Scénario impossible avec cette image.</summary>
    public const string Scenario = "NTL-VM-006";

    /// <summary>Maintenance sans mise à jour ni capacité, ou dont la source manque.</summary>
    public const string Maintenance = "NTL-VM-007";

    /// <summary>Valeur hors des limites d'Hyper-V.</summary>
    public const string Hardware = "NTL-VM-008";

    /// <summary>La règle du disque ne choisira pas celui de la machine.</summary>
    public const string Disk = "NTL-VM-009";

    /// <summary>Programme de machine virtuelle qui ne convient pas à cette image.</summary>
    public const string Engine = "NTL-VM-010";

    /// <summary>Démarrage par le réseau sans commutateur.</summary>
    public const string Network = "NTL-VM-011";

    /// <summary>Édition absente de l'image, ou choisie sans que le preset la dise.</summary>
    public const string Edition = "NTL-VM-012";

    /// <summary>Le volume de l'espace de travail n'a pas la place de la machine.</summary>
    public const string Space = "NTL-VM-013";
}
