using Ntlike.Core.Security;

namespace Ntlike.Core.Presets;

public sealed class DeploymentOptions
{
    public FogOptions Fog { get; set; } = new();

    public WdsOptions Wds { get; set; } = new();

    public NetworkDeployOptions Network { get; set; } = new();
}

/// <summary>Intégration FOG Project (API REST, client FOG, kit de capture).</summary>
public sealed class FogOptions
{
    public bool Enabled { get; set; }

    /// <summary>URL de l'interface web FOG (ex. <c>http://fog.local/fog</c>).</summary>
    public string ServerUrl { get; set; } = "http://fog-server/fog";

    /// <summary>Jeton d'API global (FOG Configuration → FOG Settings → API System).</summary>
    public SecretValue? ApiToken { get; set; }

    /// <summary>Jeton d'API de l'utilisateur FOG.</summary>
    public SecretValue? UserToken { get; set; }

    public bool IgnoreCertificateErrors { get; set; }

    // ----- Client FOG -----

    /// <summary>Installe le client FOG (FOGService) dans l'image déployée.</summary>
    public bool InstallClient { get; set; } = true;

    /// <summary>FOGService.msi local ; null = téléchargé depuis le serveur FOG au moment de l'installation.</summary>
    public string? ClientMsiPath { get; set; }

    /// <summary>Adresse (IP ou nom) du serveur que le client contacte ; null = hôte de <see cref="ServerUrl"/>.</summary>
    public string? ClientServerAddress { get; set; }

    public bool ClientHttps { get; set; }

    public bool ClientTray { get; set; }

    /// <summary>Désactive le service avant sysprep et le réactive depuis SetupComplete (évite un renommage/jonction prématurés).</summary>
    public bool DelayClientUntilSetupComplete { get; set; } = true;

    // ----- Définition d'image FOG -----
    public string? ImageName { get; set; }

    public string? ImagePath { get; set; }

    public int? OsId { get; set; }

    public int? ImageTypeId { get; set; }

    public int? PartitionTypeId { get; set; }

    public int? StorageGroupId { get; set; }

    // ----- Artefacts générés -----

    /// <summary>Kit de capture : unattend de sysprep, script de préparation (client, tâche de capture via l'API, sysprep).</summary>
    public bool GenerateCaptureKit { get; set; } = true;

    /// <summary>Entrée de menu iPXE (wimboot) pour démarrer le kit de déploiement réseau depuis FOG.</summary>
    public bool GenerateIpxeMenu { get; set; }

    /// <summary>Paquets de snapins FOG (zip) à partir des logiciels de post-installation.</summary>
    public bool GenerateSnapins { get; set; }
}

/// <summary>Intégration Windows Deployment Services.</summary>
public sealed class WdsOptions
{
    public bool Enabled { get; set; }

    /// <summary>Serveur WDS ; null/vide = serveur local.</summary>
    public string? Server { get; set; }

    /// <summary>Exécute les commandes à distance (Invoke-Command / WinRM).</summary>
    public bool UseRemoting { get; set; }

    public string ImageGroup { get; set; } = "NTLike";

    public string? InstallImageName { get; set; }

    public string? InstallImageDescription { get; set; }

    /// <summary>Associe le fichier de réponses (specialize/oobeSystem) à l'image d'installation.</summary>
    public bool AttachUnattend { get; set; } = true;

    public bool ImportBootImage { get; set; }

    public string? BootImageName { get; set; }

    /// <summary>
    /// Configure le déploiement « mains libres » (fichier de réponses client WDS). Désactivé par défaut par Microsoft
    /// depuis les mises à jour d'avril 2026 (CVE-2026-0386) : préférez le kit de déploiement réseau.
    /// </summary>
    public bool ConfigureClientUnattend { get; set; }

    /// <summary>Réactive le mode mains libres via le registre du serveur (risque de sécurité documenté).</summary>
    public bool AllowHandsFreeOverride { get; set; }

    public string? ClientDomain { get; set; }

    public string? ClientUsername { get; set; }

    public SecretValue? ClientPassword { get; set; }

    /// <summary>Exécute l'import depuis NTLike ; sinon seul le script est généré.</summary>
    public bool RunImport { get; set; }
}

/// <summary>Kit de déploiement réseau : WinPE personnalisé qui applique l'image depuis un partage (démarré par WDS en PXE ou par FOG via iPXE/wimboot).</summary>
public sealed class NetworkDeployOptions
{
    public bool Enabled { get; set; }

    /// <summary>Partage contenant les images (ex. <c>\\serveur\NTLikeDeploy$</c>).</summary>
    public string SharePath { get; set; } = @"\\serveur\NTLikeDeploy$";

    /// <summary>Compte en lecture seule pour le partage (ex. <c>DOMAINE\svc-deploy</c>).</summary>
    public string? ShareUser { get; set; }

    public SecretValue? SharePassword { get; set; }

    public DiskLayoutKind DiskLayout { get; set; } = DiskLayoutKind.UefiGpt;

    public int DiskId { get; set; }

    /// <summary>Injecte les pilotes du dossier <c>Drivers\&lt;Modèle&gt;</c> correspondant au modèle détecté.</summary>
    public bool DriversByModel { get; set; } = true;

    public bool AutoReboot { get; set; } = true;

    /// <summary>Fichier image relatif au partage ; null = <c>Images\install.wim</c>.</summary>
    public string? ImageFileName { get; set; }

    public int ImageIndex { get; set; } = 1;
}
