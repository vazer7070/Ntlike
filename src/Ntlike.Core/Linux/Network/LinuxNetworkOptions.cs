using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Network;

/// <summary>Service qui configure le réseau.</summary>
public enum LinuxNetworkRenderer
{
    /// <summary>Celui de l'image.</summary>
    Automatic,

    NetworkManager,

    Networkd,
}

/// <summary>Protection d'un réseau Wi-Fi.</summary>
public enum LinuxWifiSecurity
{
    Open,

    /// <summary>WPA2 personnel.</summary>
    Wpa2,

    /// <summary>WPA3 personnel.</summary>
    Wpa3,

    /// <summary>WPA entreprise, par identifiant et mot de passe (PEAP).</summary>
    Enterprise,

    /// <summary>WPA entreprise, par certificat (EAP-TLS).</summary>
    EnterpriseCertificate,
}

/// <summary>Réseau (<c>linux.network</c>).</summary>
public sealed class LinuxNetworkOptions
{
    public LinuxNetworkRenderer Renderer { get; set; } = LinuxNetworkRenderer.Automatic;

    /// <summary>Cartes réseau configurées ; vide = adresse automatique, comme dans l'image.</summary>
    public List<LinuxInterface> Interfaces { get; set; } = new();

    /// <summary>Réseaux Wi-Fi connus.</summary>
    public List<LinuxWifi> Wifi { get; set; } = new();

    /// <summary>Connexions importées : fichiers <c>.nmconnection</c>, netplan <c>.yaml</c>, WireGuard <c>.conf</c>, OpenVPN <c>.ovpn</c>.</summary>
    public List<string> Connections { get; set; } = new();

    /// <summary>Serveurs DNS de tout le système.</summary>
    public List<string> DnsServers { get; set; } = new();

    /// <summary>Domaines de recherche.</summary>
    public List<string> SearchDomains { get; set; } = new();

    /// <summary>Lignes ajoutées à <c>/etc/hosts</c>.</summary>
    public List<string> Hosts { get; set; } = new();

    public LinuxProxy Proxy { get; set; } = new();

    /// <summary>Désactive IPv6.</summary>
    public bool DisableIpv6 { get; set; }
}

/// <summary>Carte réseau.</summary>
public sealed class LinuxInterface
{
    /// <summary>Nom (<c>enp1s0</c>), motif (<c>en*</c>) ou adresse MAC.</summary>
    public string Match { get; set; } = string.Empty;

    /// <summary>Adresse obtenue automatiquement.</summary>
    public bool Dhcp { get; set; } = true;

    /// <summary>Adresses fixes, avec leur préfixe (<c>192.168.1.10/24</c>).</summary>
    public List<string> Addresses { get; set; } = new();

    /// <summary>Passerelles, IPv4 et IPv6.</summary>
    public List<string> Gateways { get; set; } = new();

    public List<string> DnsServers { get; set; } = new();

    public List<string> SearchDomains { get; set; } = new();

    public int? Mtu { get; set; }

    /// <summary>Numéro du réseau virtuel (VLAN).</summary>
    public int? Vlan { get; set; }

    /// <summary>Réveil par le réseau.</summary>
    public bool WakeOnLan { get; set; }
}

/// <summary>Réseau Wi-Fi.</summary>
public sealed class LinuxWifi
{
    public string Ssid { get; set; } = string.Empty;

    public LinuxWifiSecurity Security { get; set; } = LinuxWifiSecurity.Wpa2;

    /// <summary>Clé du réseau, ou mot de passe de l'identifiant.</summary>
    public SecretValue? Key { get; set; }

    /// <summary>Identifiant d'un réseau d'entreprise.</summary>
    public string? Identity { get; set; }

    /// <summary>Autorité qui signe le serveur d'authentification : fichier de l'ordinateur.</summary>
    public string? AuthorityFile { get; set; }

    /// <summary>Certificat et clé du poste (<c>.p12</c>) ; le mot de passe est dans <see cref="Key"/>.</summary>
    public string? CertificateFile { get; set; }

    /// <summary>Le réseau n'annonce pas son nom.</summary>
    public bool Hidden { get; set; }

    public bool AutoConnect { get; set; } = true;
}

/// <summary>Serveur mandataire.</summary>
public sealed class LinuxProxy
{
    /// <summary>Adresse pour http et https (<c>http://proxy:3128</c>).</summary>
    public string? Url { get; set; }

    /// <summary>Adresse d'un script de configuration automatique, pour le bureau.</summary>
    public string? AutoConfigUrl { get; set; }

    /// <summary>Adresses jointes directement.</summary>
    public List<string> Exceptions { get; set; } = new();
}
