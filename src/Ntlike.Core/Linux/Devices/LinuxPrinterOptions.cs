using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Devices;

/// <summary>Imprimante ajoutée (<c>linux.printers</c>).</summary>
public sealed class LinuxPrinterOptions
{
    /// <summary>Nom de la file, sans espace (<c>Accueil</c>).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Adresse : <c>ipp://</c>, <c>ipps://</c>, <c>socket://</c>, <c>lpd://</c>, <c>smb://</c>, <c>usb://</c>, <c>dnssd://</c>, <c>\\serveur\imprimante</c>,
    /// ou seulement le nom ou l'adresse IP de l'imprimante.
    /// </summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>Pilote : fichier <c>.ppd</c> de l'ordinateur ; null = <see cref="Model"/>.</summary>
    public string? PpdFile { get; set; }

    /// <summary>
    /// Pilote : modèle que le système connaît, par son nom (<c>HP LaserJet 4250</c>) ou son identifiant dans <c>lpinfo -m</c>, ou <c>raw</c> ;
    /// null = automatique (IPP Everywhere), demandé à l'imprimante au premier démarrage.
    /// </summary>
    public string? Model { get; set; }

    /// <summary>Paquets du pilote, pris dans les dépôts (<c>printer-driver-brlaser</c>).</summary>
    public List<string> Packages { get; set; } = new();

    /// <summary>Emplacement (<c>Hall, étage 2</c>).</summary>
    public string? Location { get; set; }

    /// <summary>Nom affiché ; null = le nom.</summary>
    public string? Description { get; set; }

    /// <summary>Papier par défaut (<c>A4</c>) ; null = celui du pilote.</summary>
    public string? PaperSize { get; set; }

    /// <summary>Recto-verso par défaut.</summary>
    public LinuxPrinterSides TwoSided { get; set; }

    /// <summary>Couleur (<c>true</c>) ou noir et blanc (<c>false</c>) par défaut ; null = celle du pilote.</summary>
    public bool? Color { get; set; }

    /// <summary>Autres options du pilote ou de CUPS : <c>InputSlot=Tray2</c>, <c>printer-error-policy=abort-job</c>.</summary>
    public List<string> Options { get; set; } = new();

    /// <summary>Imprimante par défaut du poste.</summary>
    public bool IsDefault { get; set; }

    /// <summary>Partagée sur le réseau par le poste.</summary>
    public bool Shared { get; set; }

    /// <summary>Utilisateurs et groupes (<c>@groupe</c>) qui peuvent imprimer ; vide = tous.</summary>
    public List<string> Allow { get; set; } = new();

    /// <summary>Utilisateurs et groupes (<c>@groupe</c>) qui ne peuvent pas imprimer ; sans effet avec <see cref="Allow"/>.</summary>
    public List<string> Deny { get; set; } = new();

    /// <summary>Identité présentée à l'imprimante ou à son serveur.</summary>
    public LinuxPrinterSignIn SignIn { get; set; }

    /// <summary>Compte (<c>EXEMPLE\impression</c>), avec <see cref="LinuxPrinterSignIn.Account"/>.</summary>
    public string? Account { get; set; }

    /// <summary>Son mot de passe.</summary>
    public SecretValue? Password { get; set; }
}

/// <summary>Faces imprimées par défaut.</summary>
public enum LinuxPrinterSides
{
    /// <summary>Celles du pilote.</summary>
    Unchanged,

    /// <summary>Recto.</summary>
    OneSided,

    /// <summary>Recto-verso, reliure du grand côté.</summary>
    LongEdge,

    /// <summary>Recto-verso, reliure du petit côté.</summary>
    ShortEdge,
}

/// <summary>Identité présentée à une imprimante.</summary>
public enum LinuxPrinterSignIn
{
    /// <summary>Aucune.</summary>
    None,

    /// <summary>Le même compte pour tous ; son mot de passe reste dans un fichier lisible par root seul.</summary>
    Account,

    /// <summary>Demandée à chacun quand il imprime.</summary>
    Ask,

    /// <summary>Le ticket Kerberos de l'utilisateur, sur un poste du domaine.</summary>
    Kerberos,
}
