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

    /// <summary>Services de déploiement Windows : iPXE devient leur programme de démarrage (script PowerShell).</summary>
    Wds = 16,
}

/// <summary>Démarrage réseau (PXE) : configuration du serveur DHCP pour chaque type de poste.</summary>
public sealed class PxeOptions
{
    /// <summary>Génère les configurations dans <c>{output}\PXE</c>.</summary>
    public bool Enabled { get; set; }

    public DhcpServerKinds DhcpServers { get; set; } = DhcpServerKinds.Windows | DhcpServerKinds.DnsmasqProxy;

    /// <summary>Adresse IPv4 ou nom du serveur TFTP ; null = serveur FOG. Un nom est résolu pendant la construction.</summary>
    public string? ServerAddress { get; set; }

    /// <summary>
    /// Étendue DHCP concernée (ex. <c>192.168.1.0</c>) ; null = toutes. Pour dnsmasq en proxyDHCP : réseau des postes, null = celui
    /// du serveur.
    /// </summary>
    public string? Subnet { get; set; }

    /// <summary>Masque de l'étendue.</summary>
    public string SubnetMask { get; set; } = "255.255.255.0";

    /// <summary>
    /// Première adresse distribuée ; avec <see cref="Subnet"/> et <see cref="RangeEnd"/>, ISC dhcpd et Kea reçoivent une
    /// configuration complète, sinon un extrait à inclure dans la leur.
    /// </summary>
    public string? RangeStart { get; set; }

    /// <summary>Dernière adresse distribuée.</summary>
    public string? RangeEnd { get; set; }

    /// <summary>Passerelle de la configuration complète.</summary>
    public string? Gateway { get; set; }

    /// <summary>Serveurs DNS de la configuration complète.</summary>
    public List<string> DnsServers { get; set; } = new();

    /// <summary>Fichier de démarrage des postes BIOS ; vide = non proposé.</summary>
    public string BiosBootFile { get; set; } = "undionly.kkpxe";

    /// <summary>Fichier de démarrage des postes UEFI x64 ; null = valeur du serveur FOG (Secure Boot compris).</summary>
    public string? UefiX64BootFile { get; set; }

    /// <summary>Fichier de démarrage des postes UEFI 32 bits ; null = non proposé.</summary>
    public string? UefiX86BootFile { get; set; }

    /// <summary>Fichier de démarrage des postes UEFI ARM64 ; null = valeur du serveur FOG.</summary>
    public string? UefiArm64BootFile { get; set; }

    /// <summary>Seconde étape : script reçu par iPXE une fois chargé (fichier TFTP ou adresse http) ; vide = non proposé.</summary>
    public string IpxeBootFile { get; set; } = "default.ipxe";

    /// <summary>
    /// Adresse web qui publie les mêmes fichiers que le serveur TFTP, pour le démarrage HTTP des postes UEFI (option 60
    /// <c>HTTPClient</c>) ; null = non proposé.
    /// </summary>
    public string? HttpBootUrl { get; set; }

    /// <summary>iPXE servi par WDS, avec <see cref="DhcpServerKinds.Wds"/>.</summary>
    public PxeWdsOptions Wds { get; set; } = new();

    /// <summary>Installation par le réseau de l'image Linux produite.</summary>
    public LinuxNetworkOptions Linux { get; set; } = new();
}
