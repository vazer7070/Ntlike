namespace Ntlike.Core.Linux.Security;

/// <summary>Pare-feu, SSH, certificats et contrôle d'accès (<c>linux.security</c>).</summary>
public sealed class LinuxSecurityOptions
{
    public LinuxFirewallOptions Firewall { get; set; } = new();

    public LinuxSshOptions Ssh { get; set; } = new();

    /// <summary>Autorités de certification ajoutées : fichiers de l'ordinateur.</summary>
    public List<string> Authorities { get; set; } = new();

    /// <summary>SELinux ou AppArmor.</summary>
    public LinuxAccessControl AccessControl { get; set; } = LinuxAccessControl.Unchanged;
}

/// <summary>État de SELinux ou d'AppArmor.</summary>
public enum LinuxAccessControl
{
    Unchanged,

    Enforcing,

    /// <summary>Signale sans bloquer.</summary>
    Permissive,

    Disabled,
}

/// <summary>Pare-feu.</summary>
public sealed class LinuxFirewallOptions
{
    /// <summary>Actif (<c>true</c>) ou arrêté (<c>false</c>) ; null = inchangé.</summary>
    public bool? Enabled { get; set; }

    /// <summary>Refuse ce qui arrive sans règle.</summary>
    public bool BlockIncoming { get; set; } = true;

    /// <summary>Refuse ce qui sort sans règle, sauf l'attribution d'adresse et les réponses aux connexions acceptées.</summary>
    public bool BlockOutgoing { get; set; }

    public List<LinuxFirewallRule> Rules { get; set; } = new();
}

/// <summary>Sens d'une règle du pare-feu, vu du poste.</summary>
public enum LinuxFirewallDirection
{
    /// <summary>Ce qui arrive.</summary>
    Incoming,

    /// <summary>Ce qui sort.</summary>
    Outgoing,
}

/// <summary>Règle du pare-feu.</summary>
public sealed class LinuxFirewallRule
{
    public LinuxFirewallDirection Direction { get; set; }

    /// <summary>Port, plage (<c>6000-6010</c>) ou service (<c>ssh</c>) ; vide avec une adresse ou un protocole sans port = tous.</summary>
    public string Port { get; set; } = string.Empty;

    /// <summary>Protocole : <c>tcp</c>, <c>udp</c>, <c>sctp</c>, ou, sans port, <c>icmp</c> (ping), <c>igmp</c>, <c>gre</c>, <c>esp</c>, <c>ah</c> ; null = tcp et udp.</summary>
    public string? Protocol { get; set; }

    /// <summary>Adresse ou réseau d'origine (<c>192.168.1.0/24</c>) ; null = tous.</summary>
    public string? Source { get; set; }

    /// <summary>Adresse ou réseau de destination (<c>192.168.1.0/24</c>) ; null = tous.</summary>
    public string? Destination { get; set; }

    /// <summary>Refuse au lieu d'autoriser.</summary>
    public bool Block { get; set; }
}

/// <summary>Serveur SSH.</summary>
public sealed class LinuxSshOptions
{
    /// <summary>Installé et démarré (<c>true</c>), ou arrêté (<c>false</c>) ; null = inchangé.</summary>
    public bool? Enabled { get; set; }

    public int? Port { get; set; }

    /// <summary>Accepte les mots de passe ; null = inchangé.</summary>
    public bool? PasswordAuthentication { get; set; }

    /// <summary>Accepte root ; null = inchangé.</summary>
    public bool? RootLogin { get; set; }

    /// <summary>Utilisateurs et groupes (<c>@groupe</c>) acceptés ; vide = tous.</summary>
    public List<string> Allow { get; set; } = new();
}
