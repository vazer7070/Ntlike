using Ntlike.Core.Linux.Boot;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Files;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Registration;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Linux.Security;
using Ntlike.Core.Linux.Services;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.Linux.Software;

namespace Ntlike.Core.Linux;

/// <summary>Section <c>linux</c> d'un preset : une propriété par module.</summary>
public sealed class LinuxOptions
{
    /// <summary>Systèmes de l'image à modifier et à garder.</summary>
    public LinuxImageOptions Image { get; set; } = new();

    /// <summary>Dépôts de paquets et leurs clés.</summary>
    public LinuxRepositoryOptions Repositories { get; set; } = new();

    /// <summary>Abonnement à l'éditeur : Ubuntu Pro, Red Hat, SUSE.</summary>
    public LinuxRegistrationOptions Registration { get; set; } = new();

    /// <summary>Paquets retirés, ajoutés, mis à jour, retenus.</summary>
    public LinuxPackageOptions Packages { get; set; } = new();

    /// <summary>Snaps retirés et ajoutés.</summary>
    public LinuxSnapOptions Snaps { get; set; } = new();

    /// <summary>Applications Flatpak retirées et ajoutées.</summary>
    public LinuxFlatpakOptions Flatpaks { get; set; } = new();

    /// <summary>Noyaux, modules, pilotes et microprogrammes.</summary>
    public LinuxKernelOptions Kernel { get; set; } = new();

    /// <summary>Nom, langue, clavier, heure, comptes.</summary>
    public LinuxIdentityOptions Identity { get; set; } = new();

    /// <summary>Réglages du catalogue et valeurs libres.</summary>
    public LinuxSettingOptions Settings { get; set; } = new();

    /// <summary>Unités systemd.</summary>
    public LinuxServiceOptions Services { get; set; } = new();

    /// <summary>Interfaces, Wi-Fi, DNS, proxy.</summary>
    public LinuxNetworkOptions Network { get; set; } = new();

    /// <summary>Pare-feu, SSH, certificats.</summary>
    public LinuxSecurityOptions Security { get; set; } = new();

    /// <summary>Mot de passe et images du démarrage.</summary>
    public LinuxBootOptions Boot { get; set; } = new();

    /// <summary>Environnement de bureau.</summary>
    public LinuxDesktopOptions Desktop { get; set; } = new();

    /// <summary>Fichiers ajoutés, retirés, modifiés.</summary>
    public LinuxFileOptions Files { get; set; } = new();

    /// <summary>Jonction à un domaine.</summary>
    public LinuxDomainOptions Domain { get; set; } = new();

    /// <summary>Imprimantes ajoutées.</summary>
    public List<LinuxPrinterOptions> Printers { get; set; } = new();

    /// <summary>Partages réseau montés, ou en signet du gestionnaire de fichiers.</summary>
    public List<LinuxShareOptions> Shares { get; set; } = new();

    /// <summary>Logiciels hors dépôts.</summary>
    public LinuxSoftwareOptions Software { get; set; } = new();

    /// <summary>Scripts de l'utilisateur.</summary>
    public LinuxScriptOptions Scripts { get; set; } = new();

    /// <summary>Déroulement du premier démarrage.</summary>
    public LinuxFirstBootOptions FirstBoot { get; set; } = new();

    /// <summary>Installation sans question : réponses de l'installeur.</summary>
    public LinuxInstallOptions Install { get; set; } = new();

    /// <summary>Contenu du support et menu de démarrage.</summary>
    public LinuxMediaOptions Media { get; set; } = new();

    /// <summary>ISO, disques et archives produits.</summary>
    public LinuxOutputOptions Output { get; set; } = new();
}
