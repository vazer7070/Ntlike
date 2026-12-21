using Ntlike.Core.Security;

namespace Ntlike.Core.Presets;

/// <summary>Intégrations de déploiement : FOG Project, Windows Deployment Services et kit de déploiement réseau (WinPE).</summary>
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

    /// <summary>
    /// URL de l'interface web FOG (ex. <c>https://fog.local/fog</c>). L'API utilisée est <c>&lt;URL&gt;/api/v1/</c> ;
    /// sans schéma, <c>https://</c> est supposé.
    /// </summary>
    public string ServerUrl { get; set; } = "http://fog-server/fog";

    /// <summary>
    /// Jeton d'API : jeton porteur FOG 1.8 (<c>fog_…</c>, Administration → API → API Tokens, recommandé) ou jeton global
    /// historique (en-tête <c>fog-api-token</c>, FOG Configuration → FOG Settings → API System), utilisé avec <see cref="UserToken"/>.
    /// </summary>
    public SecretValue? ApiToken { get; set; }

    /// <summary>Jeton d'API historique de l'utilisateur FOG (en-tête <c>fog-user-token</c>), avec le jeton global <see cref="ApiToken"/>.</summary>
    public SecretValue? UserToken { get; set; }

    /// <summary>
    /// Désactive la vérification du certificat TLS du serveur (déconseillé, consigné en avertissement).
    /// Sans effet lorsque <see cref="CaFingerprint"/> est renseigné (l'épinglage est alors appliqué).
    /// </summary>
    public bool IgnoreCertificateErrors { get; set; }

    /// <summary>
    /// Autorise l'envoi des identifiants d'API en HTTP (en clair). Refusé par défaut : FOG 1.8 refuse lui-même les identifiants
    /// en HTTP (<c>auth.tls_required</c>) sauf configuration explicite du serveur.
    /// </summary>
    public bool AllowInsecureHttp { get; set; }

    /// <summary>Méthode d'authentification à l'API ; <see cref="FogAuthMode.Auto"/> la déduit des valeurs renseignées.</summary>
    public FogAuthMode AuthMode { get; set; } = FogAuthMode.Auto;

    /// <summary>Identifiant du client OAuth 2 (flux <c>client_credentials</c>, Administration → API).</summary>
    public string? OAuthClientId { get; set; }

    /// <summary>Secret du client OAuth 2.</summary>
    public SecretValue? OAuthClientSecret { get; set; }

    /// <summary>Portées OAuth demandées, séparées par des espaces (ex. <c>host.view host.task</c>) ; null = portées du client.</summary>
    public string? OAuthScope { get; set; }

    /// <summary>
    /// Empreinte SHA-256 de l'autorité de certification racine de FOG (FOG Configuration → Certificates, ligne Root),
    /// en hexadécimal (séparateurs <c>:</c> acceptés). Sert à épingler le certificat du serveur et à l'installation de l'agent.
    /// </summary>
    public string? CaFingerprint { get; set; }

    /// <summary>
    /// Certificat de l'autorité de FOG (PEM ou DER, ex. <c>ca.cert.pem</c> publié par le serveur), copié dans l'image et passé à
    /// l'agent (propriété <c>CA</c>) : l'installation n'a alors pas besoin de joindre le serveur.
    /// </summary>
    public string? CaCertificatePath { get; set; }

    // ----- Client FOG -----

    /// <summary>Installe le client FOG (agent FOG ou client historique FOGService, voir <see cref="ClientKind"/>) dans l'image déployée.</summary>
    public bool InstallClient { get; set; } = true;

    /// <summary>Client à installer : agent FOG (recommandé par FOG 1.8) ou client historique FOGService.</summary>
    public FogClientKind ClientKind { get; set; } = FogClientKind.Agent;

    /// <summary>
    /// MSI local du client (ex. <c>fog-agent-&lt;version&gt;-x64.msi</c> ou <c>FOGService.msi</c>), copié dans l'image ;
    /// null = téléchargé depuis <see cref="ClientDownloadUrl"/> au moment de l'installation (aucune URL n'est devinée).
    /// </summary>
    public string? ClientMsiPath { get; set; }

    /// <summary>URL HTTPS du MSI du client, téléchargé pendant la post-installation lorsque <see cref="ClientMsiPath"/> est null.</summary>
    public string? ClientDownloadUrl { get; set; }

    /// <summary>Empreinte SHA-256 attendue du MSI (vérifiée avant installation ; obligatoire pour une URL HTTP).</summary>
    public string? ClientMsiSha256 { get; set; }

    /// <summary>
    /// Jeton d'inscription de l'agent FOG (propriété <c>TOKEN</c>) : approuve automatiquement le poste. Il est intégré au
    /// script de post-installation (marqué sensible, supprimé à la fin) : préférez un jeton à durée et usages limités.
    /// </summary>
    public SecretValue? AgentEnrollmentToken { get; set; }

    /// <summary>Adresse (IP ou nom) du serveur que le client contacte ; null = hôte de <see cref="ServerUrl"/>.</summary>
    public string? ClientServerAddress { get; set; }

    public bool ClientHttps { get; set; }

    public bool ClientTray { get; set; }

    /// <summary>
    /// Image installée : le client est installé à la toute fin de la post-installation (après les logiciels et la jonction).
    /// Kit de capture : le service est désactivé avant sysprep et réactivé depuis SetupComplete (évite un renommage ou une
    /// jonction prématurés avec l'identité de la machine de référence).
    /// </summary>
    public bool DelayClientUntilSetupComplete { get; set; } = true;

    // ----- Définition d'image FOG -----

    /// <summary>Nom de l'image FOG (40 caractères au plus, unique) ; null = nom du preset.</summary>
    public string? ImageName { get; set; }

    /// <summary>Dossier de l'image sur le nœud de stockage ; null = dérivé du nom de l'image.</summary>
    public string? ImagePath { get; set; }

    /// <summary>Système d'exploitation FOG (<c>osID</c>, ex. 10 = Windows 11) ; null = déduit de la build.</summary>
    public int? OsId { get; set; }

    /// <summary>Type d'image FOG (<c>imageTypeID</c>) ; null = 1 (disque unique redimensionnable).</summary>
    public int? ImageTypeId { get; set; }

    /// <summary>Type de partition FOG (<c>imagePartitionTypeID</c>) ; null = 1 (tout le disque).</summary>
    public int? PartitionTypeId { get; set; }

    /// <summary>Groupe de stockage de l'image ; null = choix du serveur.</summary>
    public int? StorageGroupId { get; set; }

    // ----- Artefacts générés -----

    /// <summary>Kit de capture : unattend de sysprep, script de préparation (client, tâche de capture via l'API, sysprep).</summary>
    public bool GenerateCaptureKit { get; set; } = true;

    /// <summary>Entrée de menu iPXE (wimboot) pour démarrer le kit de déploiement réseau depuis FOG.</summary>
    public bool GenerateIpxeMenu { get; set; }

    /// <summary>
    /// URL du dossier qui héberge les fichiers du kit (<c>BCD</c>, <c>boot.sdi</c>, <c>boot.wim</c>) pour wimboot ;
    /// null = <c>${boot-url}/ntlike</c> (dossier <c>ntlike</c> sous la racine web de FOG). Variables iPXE acceptées.
    /// </summary>
    public string? IpxeFilesBaseUrl { get; set; }

    /// <summary>Nom de l'entrée du menu iPXE de FOG (unique, différent des étiquettes réservées de FOG).</summary>
    public string IpxeMenuEntryName { get; set; } = "ntlike.winpe";

    /// <summary>Libellé affiché dans le menu iPXE (ASCII conseillé : la console iPXE n'affiche pas toujours les accents).</summary>
    public string IpxeMenuDescription { get; set; } = "NTLike WinPE";

    /// <summary>Paquets de snapins FOG (zip) à partir des logiciels de post-installation.</summary>
    public bool GenerateSnapins { get; set; }
}

/// <summary>Client FOG installé sur les postes.</summary>
public enum FogClientKind
{
    /// <summary>Agent FOG (service <c>fog-agent</c>), recommandé par FOG 1.8 ; remplace et désinstalle le client historique.</summary>
    Agent,

    /// <summary>Client historique FOG Client 0.13 (service <c>FOGService</c>).</summary>
    Legacy,
}

/// <summary>Méthode d'authentification à l'API REST de FOG.</summary>
public enum FogAuthMode
{
    /// <summary>Déduite des valeurs : client OAuth si <see cref="FogOptions.OAuthClientId"/>, sinon jeton porteur, sinon paire historique.</summary>
    Auto,

    /// <summary>Jeton porteur <c>Authorization: Bearer fog_…</c> (<see cref="FogOptions.ApiToken"/>).</summary>
    BearerToken,

    /// <summary>OAuth 2 <c>client_credentials</c> (<see cref="FogOptions.OAuthClientId"/>, <see cref="FogOptions.OAuthClientSecret"/>).</summary>
    OAuthClientCredentials,

    /// <summary>En-têtes historiques <c>fog-api-token</c> et <c>fog-user-token</c> (<see cref="FogOptions.ApiToken"/>, <see cref="FogOptions.UserToken"/>).</summary>
    LegacyTokens,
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

    /// <summary>Dossier local du serveur WDS où les images sont copiées avant l'import (les chemins sont résolus sur le serveur).</summary>
    public string StagingPath { get; set; } = @"C:\NTLikeStaging";

    /// <summary>Image de démarrage à importer ; null = WinPE du kit de déploiement réseau (recommandé).</summary>
    public string? BootImagePath { get; set; }

    /// <summary>Associe aussi le fichier de réponses client WDS aux clients BIOS x64 (sinon UEFI x64 uniquement).</summary>
    public bool IncludeBiosClients { get; set; }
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

    /// <summary>
    /// Intègre le mot de passe du partage dans startnet.cmd au lieu de le demander au démarrage. L'image WinPE est
    /// téléchargeable par toute machine du réseau (PXE, HTTP) : n'utilisez qu'un compte dédié en lecture seule.
    /// </summary>
    public bool EmbedSharePassword { get; set; }

    /// <summary>Demande une confirmation (taper OUI) avant d'effacer le disque.</summary>
    public bool ConfirmBeforeWipe { get; set; } = true;

    /// <summary>Choisit la disposition d'après le micrologiciel détecté (UEFI → GPT, BIOS → MBR) au lieu d'arrêter en cas de discordance.</summary>
    public bool AutoDetectFirmware { get; set; }

    /// <summary>
    /// Fichiers de démarrage signés par l'AC « Windows UEFI CA 2023 » (<c>bcdboot /bootex</c>), uniquement si l'image contient
    /// <c>Windows\Boot\EFI_EX</c> et si la base db du micrologiciel contient cette AC (vérifiée par PowerShell dans WinPE).
    /// </summary>
    public bool UseBootEx { get; set; }

    /// <summary>Disposition du clavier dans WinPE (<c>wpeutil SetKeyboardLayout</c>, ex. <c>040c:0000040c</c>) ; null = celle du fichier de réponses.</summary>
    public string? KeyboardLayout { get; set; }

    /// <summary>Composants facultatifs WinPE de l'ADK à ajouter (ex. <c>WinPE-WMI</c>) ; aucun n'est nécessaire aux scripts du kit.</summary>
    public List<string> WinPEOptionalComponents { get; set; } = new();

    /// <summary>Origine de l'image WinPE du kit.</summary>
    public NetworkKitImageSource KitImageSource { get; set; } = NetworkKitImageSource.Auto;

    /// <summary>Copie l'image d'installation produite dans l'arborescence du partage générée (<c>NetworkKit\Share\Images</c>).</summary>
    public bool StageImage { get; set; } = true;

    /// <summary>Copie l'arborescence du partage générée vers <see cref="SharePath"/> à la fin de la construction.</summary>
    public bool PublishToShare { get; set; }

    /// <summary>Délai d'attente du réseau dans WinPE, en secondes.</summary>
    public int NetworkTimeoutSeconds { get; set; } = 120;
}

/// <summary>Origine de l'image WinPE du kit de déploiement réseau.</summary>
public enum NetworkKitImageSource
{
    /// <summary>ADK (module WinPE) s'il est installé, sinon boot.wim du support (index 1), sinon scripts et instructions seulement.</summary>
    Auto,

    /// <summary>WinPE de l'ADK (recommandé, notamment pour WDS).</summary>
    Adk,

    /// <summary>Index 1 (Windows PE) du boot.wim du support Windows.</summary>
    MediaBootImage,

    /// <summary>Aucune image construite : scripts et instructions de construction manuelle.</summary>
    None,
}
