using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Software;

/// <summary>Nature d'un logiciel hors dépôts.</summary>
public enum LinuxSoftwareKind
{
    /// <summary>Paquet <c>.deb</c>, <c>.rpm</c>… ou des dépôts, avec ses dépendances.</summary>
    Package,

    /// <summary>Programme d'installation (<c>.run</c>, <c>.sh</c>, <c>.bin</c>) et ses arguments.</summary>
    Installer,

    /// <summary>Archive décompressée dans un dossier.</summary>
    Archive,

    /// <summary>Fichier AppImage, avec son entrée de menu.</summary>
    AppImage,

    /// <summary>Snap.</summary>
    Snap,

    /// <summary>Application Flatpak.</summary>
    Flatpak,
}

/// <summary>Logiciels hors dépôts (<c>linux.software</c>).</summary>
public sealed class LinuxSoftwareOptions
{
    public List<LinuxSoftwareItem> Items { get; set; } = new();
}

/// <summary>Logiciel.</summary>
public sealed class LinuxSoftwareItem
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Entrée du catalogue de NTLike dont vient ce logiciel ; null = ajouté à la main.</summary>
    public string? CatalogId { get; set; }

    public LinuxSoftwareKind Kind { get; set; } = LinuxSoftwareKind.Package;

    /// <summary>Fichier de l'ordinateur ou adresse https ; nom d'un paquet des dépôts, identifiant d'un snap ou d'un Flatpak.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Empreinte SHA-256 attendue ; null = aucune vérification.</summary>
    public string? Sha256 { get; set; }

    /// <summary>Copie aussi le dossier qui contient le fichier : installateur en plusieurs fichiers.</summary>
    public bool CopyWholeFolder { get; set; }

    /// <summary>Arguments du programme d'installation ou du gestionnaire de paquets ; commande lancée dans le dossier pour une archive.</summary>
    public string? Arguments { get; set; }

    /// <summary>Arguments secrets : remplacent <c>{secret}</c> dans <see cref="Arguments"/>, ou s'ajoutent à la fin.</summary>
    public SecretValue? SecretArguments { get; set; }

    /// <summary>Dossier de destination d'une archive ou d'une AppImage (<c>/opt/outil</c>).</summary>
    public string? Destination { get; set; }

    /// <summary>Moment de l'installation.</summary>
    public LinuxMoment Moment { get; set; } = LinuxMoment.Image;

    /// <summary>Télécharge pendant la construction ; le poste n'a plus besoin du réseau.</summary>
    public bool Embed { get; set; } = true;

    /// <summary>Conditions évaluées sur le poste, à la fin de l'installation ou au premier démarrage.</summary>
    public DeploymentConditions? Conditions { get; set; }

    /// <summary>Commande qui réussit si le logiciel est déjà présent (<c>command -v outil</c>).</summary>
    public string? Detection { get; set; }

    /// <summary>Redémarrage après l'installation, au premier démarrage seulement.</summary>
    public RestartBehavior RestartAfter { get; set; } = RestartBehavior.AtEnd;

    public List<int> SuccessExitCodes { get; set; } = new() { 0 };

    /// <summary>Délai maximal en minutes ; 0 = illimité.</summary>
    public int TimeoutMinutes { get; set; } = 30;

    /// <summary>Un échec n'interrompt pas la suite.</summary>
    public bool ContinueOnError { get; set; } = true;

    /// <summary>Installation par un snapin FOG, si le preset en demande (<c>deployment.fog</c>).</summary>
    public SoftwareSnapin Snapin { get; set; } = SoftwareSnapin.WithImage;

    public bool Enabled { get; set; } = true;
}
