namespace Ntlike.Core.Presets;

/// <summary>Ce qu'un essai fait subir à la machine virtuelle.</summary>
public enum TrialScenario
{
    /// <summary>Installation, premier démarrage, contrôles.</summary>
    Normal,

    /// <summary>Un second disque porte déjà des données : il doit rester intact.</summary>
    TwoDisks,

    /// <summary>Courant coupé pendant le premier démarrage.</summary>
    PowerCut,

    /// <summary>L'image est installée une seconde fois sur la même machine.</summary>
    Reinstall,

    /// <summary>Une mise à jour et une capacité sont ajoutées au système installé.</summary>
    Maintenance,
}

/// <summary>Certificats Secure Boot de la machine virtuelle.</summary>
public enum TrialSecureBoot
{
    /// <summary>Ceux que demande l'image : Windows, ou l'autorité UEFI de Microsoft pour Linux.</summary>
    Auto,

    Windows,

    /// <summary>Autorité UEFI de Microsoft, qui signe les chargeurs de Linux.</summary>
    MicrosoftUefiCa,

    Off,
}

/// <summary>Essai de l'image construite dans une machine virtuelle (<c>ntlike trial</c>). Rien de ceci ne change l'image.</summary>
public sealed class TrialOptions
{
    /// <summary>Scénarios, chacun dans sa machine. Vide = normal.</summary>
    public List<TrialScenario> Scenarios { get; set; } = new();

    /// <summary>Mémoire de la machine, en Mo.</summary>
    public int MemoryMb { get; set; } = 4096;

    public int Processors { get; set; } = 2;

    /// <summary>Taille du disque où l'image s'installe, en Go. Un disque virtuel déjà fait garde la sienne.</summary>
    public int DiskSizeGb { get; set; } = 80;

    public TrialSecureBoot SecureBoot { get; set; }

    /// <summary>Puce TPM 2.0 virtuelle.</summary>
    public bool Tpm { get; set; } = true;

    /// <summary>Commutateur Hyper-V qui relie la machine au réseau. Null = réseau isolé.</summary>
    public string? Switch { get; set; }

    /// <summary>Durée au-delà de laquelle un scénario est arrêté, en minutes.</summary>
    public int TimeoutMinutes { get; set; } = 180;

    /// <summary>Garde la machine à la fin.</summary>
    public bool KeepMachine { get; set; }

    /// <summary>Contrôles sans effet sur le résultat : nom ou partie, <c>*</c> et <c>?</c> acceptés.</summary>
    public List<string> IgnoredChecks { get; set; } = new();

    /// <summary>Maintenance : mise à jour ajoutée au système installé (.msu ou .cab).</summary>
    public string? Update { get; set; }

    /// <summary>Maintenance : capacité ajoutée au système installé (<c>OpenSSH.Server~~~~0.0.1.0</c>).</summary>
    public string? Capability { get; set; }

    /// <summary>Maintenance : ISO des langues et fonctionnalités à la demande. Null = Windows Update, qui exige un réseau.</summary>
    public string? CapabilitySource { get; set; }
}
