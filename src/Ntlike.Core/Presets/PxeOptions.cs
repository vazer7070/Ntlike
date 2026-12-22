namespace Ntlike.Core.Presets;

/// <summary>Serveur DHCP dont la configuration de démarrage réseau est générée.</summary>
[Flags]
public enum DhcpServerKinds
{
    None = 0,

    /// <summary>Rôle DHCP de Windows Server (script PowerShell : classes et stratégies par architecture).</summary>
    Windows = 1,

    /// <summary>ISC dhcpd.</summary>
    Isc = 2,

    /// <summary>Kea DHCPv4.</summary>
    Kea = 4,

    /// <summary>dnsmasq en proxyDHCP : le serveur DHCP existant n'est pas modifié.</summary>
    DnsmasqProxy = 8,
}

/// <summary>Démarrage réseau (PXE) : configuration du serveur DHCP pour chaque type de poste.</summary>
public sealed class PxeOptions
{
    /// <summary>Génère les configurations dans <c>{output}\PXE</c>.</summary>
    public bool Enabled { get; set; }

    public DhcpServerKinds DhcpServers { get; set; } = DhcpServerKinds.Windows | DhcpServerKinds.DnsmasqProxy;

    /// <summary>Adresse IP du serveur TFTP ; null = serveur FOG, résolu par son nom.</summary>
    public string? ServerAddress { get; set; }

    /// <summary>Étendue DHCP concernée (ex. <c>192.168.1.0</c>) ; null = toutes (Windows), à compléter (autres).</summary>
    public string? Subnet { get; set; }

    /// <summary>Masque de l'étendue.</summary>
    public string SubnetMask { get; set; } = "255.255.255.0";

    /// <summary>Fichier de démarrage des postes BIOS.</summary>
    public string BiosBootFile { get; set; } = "undionly.kkpxe";

    /// <summary>Fichier de démarrage des postes UEFI x64 ; null = valeur du serveur FOG (Secure Boot compris).</summary>
    public string? UefiX64BootFile { get; set; }

    /// <summary>Fichier de démarrage des postes UEFI 32 bits ; null = non proposé.</summary>
    public string? UefiX86BootFile { get; set; }

    /// <summary>Fichier de démarrage des postes UEFI ARM64 ; null = valeur du serveur FOG.</summary>
    public string? UefiArm64BootFile { get; set; }
}
