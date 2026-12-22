namespace Ntlike.Core.Linux.Hosts;

/// <summary>État du système Linux qui construit.</summary>
public enum LinuxHostState
{
    Ready,

    /// <summary>WSL n'est pas installé, ou seulement la version livrée dans Windows.</summary>
    WslMissing,

    /// <summary>Windows trop ancien pour WSL 2.</summary>
    WindowsTooOld,

    /// <summary>Composant « Plateforme de machine virtuelle » désactivé.</summary>
    PlatformOff,

    /// <summary>Virtualisation désactivée dans le microprogramme, ou absente de la machine virtuelle.</summary>
    VirtualizationOff,

    RestartPending,

    ForbiddenByPolicy,

    /// <summary>NTLike tourne sous le compte SYSTEM, que WSL refuse.</summary>
    SystemAccount,

    DistributionMissing,

    /// <summary>Distribution importée en WSL 1 ou qui ne démarre plus.</summary>
    DistributionBroken,

    /// <summary>Programmes de la distribution à mettre à jour.</summary>
    DistributionOutdated,

    /// <summary>Programmes absents.</summary>
    ToolsMissing,

    /// <summary>Droits d'administrateur (root) absents.</summary>
    RightsMissing,

    /// <summary>« Cet ordinateur » choisi ailleurs que sous Linux, ou WSL ailleurs que sous Windows.</summary>
    WrongSystem,

    SshNotConfigured,

    SshUnreachable,

    /// <summary>Clé de la machine jamais acceptée.</summary>
    SshKeyUnknown,

    /// <summary>Clé différente de celle enregistrée.</summary>
    SshKeyChanged,

    /// <summary>Compte, mot de passe ou clé privée refusés.</summary>
    SshRefused,

    Failed,
}

/// <summary>Ce qui remet le système Linux en état.</summary>
public enum LinuxHostAction
{
    None,

    /// <summary>Installer ce qui manque : WSL, distribution, programmes.</summary>
    Install,

    /// <summary>Refaire la distribution.</summary>
    Repair,

    Restart,

    /// <summary>Compléter les réglages (machine, compte, clé, autre système).</summary>
    Configure,

    /// <summary>Accepter la clé SSH présentée.</summary>
    TrustKey,
}

/// <summary>État du système Linux : une phrase, une action et ce qui a pu être lu.</summary>
public sealed record LinuxHostStatus(LinuxHostKind Kind, string Name, LinuxHostState State)
{
    public bool IsReady => State == LinuxHostState.Ready;

    /// <summary>Phrase courte.</summary>
    public string Message { get; init; } = LinuxHostStates.Message(State);

    public LinuxHostAction Action { get; init; } = LinuxHostStates.Action(State);

    /// <summary>Code ou texte technique, pour chercher plus loin.</summary>
    public string? Detail { get; init; }

    /// <summary>Système lu (« Ubuntu 26.04.1 LTS »).</summary>
    public string? System { get; init; }

    public string? Kernel { get; init; }

    public string? Architecture { get; init; }

    /// <summary>Version du paquet WSL.</summary>
    public string? WslVersion { get; init; }

    /// <summary>Place libre du dossier de travail ; pour WSL, celle du disque Windows si elle est plus petite.</summary>
    public long? FreeSpace { get; init; }

    public long? CacheSize { get; init; }

    /// <summary>Dossiers laissés par des constructions tuées.</summary>
    public long? LeftoverSize { get; init; }

    public IReadOnlyList<string> MissingPrograms { get; init; } = [];

    /// <summary>NTLike peut installer les programmes absents (apt).</summary>
    public bool CanInstallTools { get; init; }

    /// <summary>Empreinte SSH présentée, quand elle est à accepter.</summary>
    public string? HostKey { get; init; }
}

/// <summary>Phrase et action de chaque état.</summary>
public static class LinuxHostStates
{
    public static string Message(LinuxHostState state) => state switch
    {
        LinuxHostState.Ready => "Prêt",
        LinuxHostState.WslMissing => "WSL n'est pas installé.",
        LinuxHostState.WindowsTooOld => "Windows trop ancien pour WSL 2 (build 19041 au moins).",
        LinuxHostState.PlatformOff => "Le composant « Plateforme de machine virtuelle » est désactivé.",
        LinuxHostState.VirtualizationOff => "La virtualisation est désactivée dans le BIOS ou la machine virtuelle.",
        LinuxHostState.RestartPending => "Redémarrez Windows pour terminer l'installation de WSL.",
        LinuxHostState.ForbiddenByPolicy => "WSL est interdit par une stratégie de l'entreprise.",
        LinuxHostState.SystemAccount => "WSL ne fonctionne pas sous le compte SYSTEM.",
        LinuxHostState.DistributionMissing => "La distribution NTLike n'est pas installée.",
        LinuxHostState.DistributionBroken => "La distribution NTLike ne démarre pas.",
        LinuxHostState.DistributionOutdated => "Les programmes de la distribution sont à mettre à jour.",
        LinuxHostState.ToolsMissing => "Des programmes manquent.",
        LinuxHostState.RightsMissing => "Droits d'administrateur (root) requis.",
        LinuxHostState.WrongSystem => "Système indisponible sur cet ordinateur.",
        LinuxHostState.SshNotConfigured => "Aucune machine SSH n'est indiquée.",
        LinuxHostState.SshUnreachable => "La machine SSH ne répond pas.",
        LinuxHostState.SshKeyUnknown => "Clé SSH de la machine à accepter.",
        LinuxHostState.SshKeyChanged => "La clé SSH de la machine a changé.",
        LinuxHostState.SshRefused => "La machine SSH refuse ce compte.",
        _ => "Le système Linux ne répond pas.",
    };

    public static LinuxHostAction Action(LinuxHostState state) => state switch
    {
        LinuxHostState.WslMissing or LinuxHostState.PlatformOff or LinuxHostState.DistributionMissing
            or LinuxHostState.DistributionOutdated or LinuxHostState.ToolsMissing => LinuxHostAction.Install,
        LinuxHostState.DistributionBroken => LinuxHostAction.Repair,
        LinuxHostState.RestartPending => LinuxHostAction.Restart,
        LinuxHostState.SshKeyUnknown or LinuxHostState.SshKeyChanged => LinuxHostAction.TrustKey,
        LinuxHostState.WindowsTooOld or LinuxHostState.VirtualizationOff or LinuxHostState.ForbiddenByPolicy or LinuxHostState.SystemAccount
            or LinuxHostState.WrongSystem or LinuxHostState.SshNotConfigured or LinuxHostState.SshUnreachable or LinuxHostState.SshRefused
            or LinuxHostState.RightsMissing => LinuxHostAction.Configure,
        _ => LinuxHostAction.None,
    };
}
