using Ntlike.Core.Dism;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment;

/// <summary>
/// Arborescence des artefacts de déploiement produits à la fin du plan, sous le dossier de sortie de l'espace de travail
/// (<c>{output}</c>) : <c>FOG\…</c>, <c>PXE\…</c>, <c>WDS\…</c> et <c>NetworkKit\…</c>. Les interfaces (CLI, GUI) s'en servent pour
/// retrouver les fichiers générés (scripts à lancer, définitions JSON à envoyer à l'API FOG…).
/// </summary>
public static class DeploymentLayout
{
    /// <summary>Dossier des artefacts FOG.</summary>
    public const string FogFolder = "FOG";

    /// <summary>Dossier des artefacts WDS.</summary>
    public const string WdsFolder = "WDS";

    /// <summary>Dossier du kit de déploiement réseau.</summary>
    public const string NetworkKitFolder = "NetworkKit";

    /// <summary>Dossier des configurations DHCP du démarrage réseau.</summary>
    public const string PxeFolder = "PXE";

    /// <summary>Script de configuration du rôle DHCP de Windows Server.</summary>
    public const string PxeWindowsScriptFileName = "Set-NtlikePxeDhcp.ps1";

    /// <summary>Configuration dnsmasq en proxyDHCP.</summary>
    public const string PxeDnsmasqFileName = "dnsmasq-proxy.conf";

    /// <summary>Script qui fait démarrer iPXE par WDS.</summary>
    public const string PxeWdsScriptFileName = "Set-NtlikeWdsBoot.ps1";

    /// <summary>Script lu par iPXE quand WDS le démarre.</summary>
    public const string PxeAutoexecFileName = "autoexec.ipxe";

    /// <summary>Programmes iPXE que <see cref="PxeWdsScriptFileName"/> donne à WDS, sous <see cref="PxeFolder"/>.</summary>
    public const string PxeProgramsFolder = "ipxe";

    /// <summary>Script de préparation de la machine de référence (kit de capture FOG).</summary>
    public const string CaptureScriptFileName = "prepare-capture.ps1";

    /// <summary>Script des postes déployés, copié dans l'image capturée : il efface les mots de passe du fichier de réponses.</summary>
    public const string CloneScriptFileName = "clone-cleanup.ps1";

    /// <summary>Fichier de réponses passé à <c>sysprep /unattend:</c> (kit de capture FOG).</summary>
    public const string SysprepAnswerFileName = "unattend-sysprep.xml";

    /// <summary>Définition JSON de l'image FOG (<c>POST /fog/api/v1/image</c>).</summary>
    public const string FogImageDefinitionFileName = "fog-image.json";

    /// <summary>Certificat de l'autorité de FOG, dans le kit de capture.</summary>
    public const string FogAuthorityFileName = "fog-ca.crt";

    /// <summary>Script iPXE (<c>params</c>) de l'entrée de menu FOG démarrant le kit par wimboot.</summary>
    public const string IpxeScriptFileName = "ntlike-winpe.ipxe";

    /// <summary>Définition JSON de l'entrée de menu (<c>POST /fog/api/v1/pxemenuoptions</c>).</summary>
    public const string PxeMenuEntryFileName = "pxemenuoptions.json";

    /// <summary>Manifeste JSON des paquets de snapins (champs du formulaire <c>snapin/createwithfile</c>).</summary>
    public const string SnapinManifestFileName = "snapins.json";

    /// <summary>Script d'import de l'image d'installation dans WDS.</summary>
    public const string WdsInstallImageScriptFileName = "Import-NtlikeInstallImage.ps1";

    /// <summary>Script d'import de l'image de démarrage dans WDS.</summary>
    public const string WdsBootImageScriptFileName = "Import-NtlikeBootImage.ps1";

    /// <summary>Script de configuration du fichier de réponses du client WDS.</summary>
    public const string WdsClientUnattendScriptFileName = "Set-NtlikeWdsClientUnattend.ps1";

    /// <summary>Fichier de réponses du client WDS (copié dans <c>RemoteInstall\WdsClientUnattend</c>).</summary>
    public const string WdsClientUnattendFileName = "NTLike-WdsClient.xml";

    /// <summary>Script de démarrage du WinPE du kit (<c>X:\Windows\System32\startnet.cmd</c>).</summary>
    public const string StartnetFileName = "startnet.cmd";

    /// <summary>Script de déploiement exécuté depuis le partage (<c>Scripts\deploy.cmd</c>).</summary>
    public const string DeployScriptFileName = "deploy.cmd";

    /// <summary>Fichier README.md présent dans chaque dossier d'artefacts.</summary>
    public const string ReadmeFileName = "README.md";

    /// <summary><c>{output}\FOG</c>.</summary>
    public static string FogDirectory(WorkspaceLayout layout) => Under(layout, FogFolder);

    /// <summary><c>{output}\FOG\CaptureKit</c>.</summary>
    public static string FogCaptureKitDirectory(WorkspaceLayout layout) => WinPath.Combine(FogDirectory(layout), "CaptureKit");

    /// <summary><c>{output}\FOG\Ipxe</c>.</summary>
    public static string FogIpxeDirectory(WorkspaceLayout layout) => WinPath.Combine(FogDirectory(layout), "Ipxe");

    /// <summary><c>{output}\FOG\Snapins</c> (un dossier et un .zip par snapin, plus <see cref="SnapinManifestFileName"/>).</summary>
    public static string FogSnapinsDirectory(WorkspaceLayout layout) => WinPath.Combine(FogDirectory(layout), "Snapins");

    /// <summary><c>{output}\FOG\Drivers</c> : pilotes par modèle et scripts du serveur FOG.</summary>
    public static string FogDriversDirectory(WorkspaceLayout layout) => WinPath.Combine(FogDirectory(layout), "Drivers");

    /// <summary><c>{output}\FOG\HostName</c> : nom des postes Linux écrit au déploiement.</summary>
    public static string FogHostNameDirectory(WorkspaceLayout layout) => WinPath.Combine(FogDirectory(layout), "HostName");

    /// <summary><c>{output}\FOG\WindowsHost</c> : nom et adresse de l'hôte FOG, donnés à Windows au déploiement.</summary>
    public static string FogWindowsHostDirectory(WorkspaceLayout layout) => WinPath.Combine(FogDirectory(layout), "WindowsHost");

    /// <summary><c>{output}\FOG\Registration</c> : extension d'inscription et son installateur.</summary>
    public static string FogRegistrationDirectory(WorkspaceLayout layout) => WinPath.Combine(FogDirectory(layout), "Registration");

    /// <summary><c>{output}\FOG\Images</c> : images FOG faites sans FOS, un dossier par image.</summary>
    public static string FogImagesDirectory(WorkspaceLayout layout) => WinPath.Combine(FogDirectory(layout), "Images");

    /// <summary><c>{output}\PXE</c>.</summary>
    public static string PxeDirectory(WorkspaceLayout layout) => Under(layout, PxeFolder);

    /// <summary><c>{output}\WDS</c>.</summary>
    public static string WdsDirectory(WorkspaceLayout layout) => Under(layout, WdsFolder);

    /// <summary><c>{output}\NetworkKit</c>.</summary>
    public static string NetworkKitDirectory(WorkspaceLayout layout) => Under(layout, NetworkKitFolder);

    /// <summary><c>{output}\NetworkKit\Share</c> : arborescence à copier sur le partage de déploiement.</summary>
    public static string NetworkKitShareDirectory(WorkspaceLayout layout) => WinPath.Combine(NetworkKitDirectory(layout), "Share");

    /// <summary><c>{output}\NetworkKit\Media</c> : support WinPE du kit (boot, efi, sources\boot.wim).</summary>
    public static string NetworkKitMediaDirectory(WorkspaceLayout layout) => WinPath.Combine(NetworkKitDirectory(layout), "Media");

    /// <summary><c>{output}\NetworkKit\Media\sources\boot.wim</c> : image WinPE du kit.</summary>
    public static string NetworkKitBootImage(WorkspaceLayout layout) => WinPath.Combine(NetworkKitMediaDirectory(layout), "sources", "boot.wim");

    /// <summary><c>{output}\NetworkKit\WinPE</c> : copie des fichiers ajoutés au WinPE (startnet.cmd).</summary>
    public static string NetworkKitWinPEFilesDirectory(WorkspaceLayout layout) => WinPath.Combine(NetworkKitDirectory(layout), "WinPE");

    /// <summary><c>{output}\NetworkKit\NTLike-WinPE.iso</c> (créé si oscdimg est disponible).</summary>
    public static string NetworkKitIso(WorkspaceLayout layout) => WinPath.Combine(NetworkKitDirectory(layout), "NTLike-WinPE.iso");

    /// <summary>Fichier image relatif au partage (<see cref="NetworkDeployOptions.ImageFileName"/>, <c>Images\install.wim</c> par défaut).</summary>
    public static string ShareImageRelativePath(NetworkDeployOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return string.IsNullOrWhiteSpace(options.ImageFileName)
            ? @"Images\install.wim"
            : WinPath.Normalize(options.ImageFileName.Trim()).TrimStart('\\');
    }

    /// <summary>
    /// Image d'installation produite par le plan (install.wim, install.esd ou premier fichier .swm), d'après
    /// <see cref="ImagePlanner.DescribeFinalInstallImage"/> : même résultat avant et après la finalisation.
    /// </summary>
    public static string ProducedInstallImage(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ImagePlanner.DescribeFinalInstallImage(context).Path;
    }

    private static string Under(WorkspaceLayout layout, string folder)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return WinPath.Combine(layout.OutputDirectory, folder);
    }
}
