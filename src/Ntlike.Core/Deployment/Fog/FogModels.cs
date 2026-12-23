using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Base des objets lus depuis l'API FOG : les champs non modélisés sont conservés dans <see cref="Extra"/>.</summary>
public abstract class FogEntity
{
    /// <summary>Identifiant (clé primaire FOG).</summary>
    [JsonPropertyName("id")]
    public int? Id { get; set; }

    /// <summary>Champs supplémentaires renvoyés par le serveur (objets imbriqués, champs récents).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>Hôte FOG (<c>/host</c>) tel que renvoyé par le serveur. <c>ADPass</c> et <c>productKey</c> ne sont jamais renvoyés.</summary>
public sealed class FogHost : FogEntity
{
    /// <summary>Nom de l'hôte (nom NetBIOS appliqué par le client FOG).</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Description.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Dernière adresse IP connue de l'hôte.</summary>
    [JsonPropertyName("ip")]
    public string? Ip { get; set; }

    /// <summary>Image associée (0 ou null = aucune).</summary>
    [JsonPropertyName("imageID")]
    public int? ImageId { get; set; }

    /// <summary>Nom de l'image associée (lecture seule).</summary>
    [JsonPropertyName("imagename")]
    public string? ImageName { get; set; }

    /// <summary>Bâtiment (champ informatif).</summary>
    [JsonPropertyName("building")]
    public string? Building { get; set; }

    /// <summary>Arguments supplémentaires du noyau FOS pour cet hôte.</summary>
    [JsonPropertyName("kernelArgs")]
    public string? KernelArgs { get; set; }

    /// <summary>Noyau FOS spécifique à l'hôte (vide = noyau par défaut).</summary>
    [JsonPropertyName("kernel")]
    public string? Kernel { get; set; }

    /// <summary>Disque principal imposé à FOS (par exemple <c>/dev/nvme0n1</c>).</summary>
    [JsonPropertyName("kernelDevice")]
    public string? KernelDevice { get; set; }

    /// <summary>Initrd FOS spécifique à l'hôte (vide = valeur par défaut).</summary>
    [JsonPropertyName("init")]
    public string? Init { get; set; }

    /// <summary>Jonction AD : chaîne d'un caractère <c>"1"</c>, <c>"0"</c> ou vide (reste une chaîne en v1).</summary>
    [JsonPropertyName("useAD")]
    public string? UseAd { get; set; }

    /// <summary>Domaine Active Directory à rejoindre.</summary>
    [JsonPropertyName("ADDomain")]
    public string? AdDomain { get; set; }

    /// <summary>Unité d'organisation Active Directory.</summary>
    [JsonPropertyName("ADOU")]
    public string? AdOu { get; set; }

    /// <summary>Compte utilisé pour la jonction au domaine (le mot de passe n'est jamais renvoyé).</summary>
    [JsonPropertyName("ADUser")]
    public string? AdUser { get; set; }

    /// <summary>Hôte en attente d'approbation.</summary>
    [JsonPropertyName("pending")]
    public bool? Pending { get; set; }

    /// <summary>Le client FOG applique les réglages de l'hôte même si une session est ouverte.</summary>
    [JsonPropertyName("enforce")]
    public bool? Enforce { get; set; }

    /// <summary>Niveau de gestion des imprimantes par le client FOG (0 = aucune gestion).</summary>
    [JsonPropertyName("printerLevel")]
    public int? PrinterLevel { get; set; }

    /// <summary>Méthode de sortie iPXE vers le disque local en mode BIOS.</summary>
    [JsonPropertyName("biosexit")]
    public string? BiosExit { get; set; }

    /// <summary>Méthode de sortie iPXE vers le disque local en mode UEFI.</summary>
    [JsonPropertyName("efiexit")]
    public string? EfiExit { get; set; }

    /// <summary>Identifiant du modèle matériel (champ FOG <c>hardwareModelID</c>).</summary>
    [JsonPropertyName("hardwareModelID")]
    public int? HardwareModelId { get; set; }

    /// <summary>Identifiant de site (champ FOG <c>siteScopeID</c>).</summary>
    [JsonPropertyName("siteScopeID")]
    public int? SiteScopeId { get; set; }

    /// <summary>Adresse MAC principale (lecture seule).</summary>
    [JsonPropertyName("primac")]
    public string? PrimaryMac { get; set; }

    /// <summary>Adresses MAC (lecture seule ; en écriture, voir <see cref="FogHostRegistration"/>).</summary>
    [JsonPropertyName("macs")]
    [JsonConverter(typeof(FogMacListConverter))]
    public List<string>? Macs { get; set; }

    /// <summary>Indique si l'hôte a une image associée.</summary>
    [JsonIgnore]
    public bool HasImage => ImageId is > 0;
}

/// <summary>Association adresse MAC ↔ hôte (<c>/macaddressassociation</c>). Les MAC sont stockées en <c>aa:bb:cc:dd:ee:ff</c>.</summary>
public sealed class FogMacAddressAssociation : FogEntity
{
    /// <summary>Identifiant de l'hôte propriétaire.</summary>
    [JsonPropertyName("hostID")]
    public int? HostId { get; set; }

    /// <summary>Adresse MAC (<c>aa:bb:cc:dd:ee:ff</c>).</summary>
    [JsonPropertyName("mac")]
    public string? Mac { get; set; }

    /// <summary>Description.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Adresse en attente d'approbation.</summary>
    [JsonPropertyName("pending")]
    public bool? Pending { get; set; }

    /// <summary>Adresse MAC principale de l'hôte.</summary>
    [JsonPropertyName("primary")]
    public bool? Primary { get; set; }

    /// <summary>Adresse ignorée par le client FOG.</summary>
    [JsonPropertyName("clientIgnore")]
    public bool? ClientIgnore { get; set; }

    /// <summary>Adresse ignorée lors des tâches d'image.</summary>
    [JsonPropertyName("imageIgnore")]
    public bool? ImageIgnore { get; set; }
}

/// <summary>Image FOG (<c>/image</c>) telle que renvoyée par le serveur.</summary>
public sealed class FogImage : FogEntity
{
    /// <summary>Nom de l'image.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Description.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Dossier sous la racine des images du nœud de stockage.</summary>
    [JsonPropertyName("path")]
    public string? Path { get; set; }

    /// <summary>Type d'image (voir <see cref="FogImageTypes"/>).</summary>
    [JsonPropertyName("imageTypeID")]
    public int? ImageTypeId { get; set; }

    /// <summary>Type de partition (voir <see cref="FogImagePartitionTypes"/>).</summary>
    [JsonPropertyName("imagePartitionTypeID")]
    public int? ImagePartitionTypeId { get; set; }

    /// <summary>Système d'exploitation (voir <see cref="FogOperatingSystems"/>).</summary>
    [JsonPropertyName("osID")]
    public int? OsId { get; set; }

    /// <summary>Format (<c>"0"</c> à <c>"6"</c>, voir <see cref="FogImageFormats"/>).</summary>
    [JsonPropertyName("format")]
    public string? Format { get; set; }

    /// <summary>Niveau de compression utilisé à la capture.</summary>
    [JsonPropertyName("compress")]
    public int? Compress { get; set; }

    /// <summary>Image protégée contre la suppression et l'écrasement par une nouvelle capture.</summary>
    [JsonPropertyName("protected")]
    public bool? Protected { get; set; }

    /// <summary>Image active (proposée au déploiement).</summary>
    [JsonPropertyName("isEnabled")]
    public bool? IsEnabled { get; set; }

    /// <summary>Réplication de l'image vers les autres nœuds du groupe de stockage.</summary>
    [JsonPropertyName("toReplicate")]
    public bool? ToReplicate { get; set; }

    /// <summary>Récupération à distance autorisée (champ FOG <c>allowRemotePull</c>).</summary>
    [JsonPropertyName("allowRemotePull")]
    public bool? AllowRemotePull { get; set; }

    /// <summary>Nombre de versions archivées conservées (champ FOG <c>archiveKeep</c>).</summary>
    [JsonPropertyName("archiveKeep")]
    public int? ArchiveKeep { get; set; }

    /// <summary>Architecture (champ FOG <c>archID</c>).</summary>
    [JsonPropertyName("archID")]
    public int? ArchId { get; set; }

    /// <summary>Taille de secteur du disque capturé, en octets.</summary>
    [JsonPropertyName("sectorsize")]
    public int? SectorSize { get; set; }
}

/// <summary>Groupe d'hôtes (<c>/group</c>).</summary>
public sealed class FogGroup : FogEntity
{
    /// <summary>Nom du groupe.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Description.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Ordre d'affichage.</summary>
    [JsonPropertyName("order")]
    public int? Order { get; set; }

    /// <summary>Nombre d'hôtes attendus (champ FOG <c>expectedHosts</c>).</summary>
    [JsonPropertyName("expectedHosts")]
    public int? ExpectedHosts { get; set; }

    /// <summary>Noyau FOS appliqué aux membres (vide = noyau par défaut).</summary>
    [JsonPropertyName("kernel")]
    public string? Kernel { get; set; }

    /// <summary>Arguments supplémentaires du noyau FOS appliqués aux membres.</summary>
    [JsonPropertyName("kernelArgs")]
    public string? KernelArgs { get; set; }

    /// <summary>Disque principal imposé à FOS pour les membres.</summary>
    [JsonPropertyName("kernelDevice")]
    public string? KernelDevice { get; set; }

    /// <summary>Initrd FOS appliqué aux membres (vide = valeur par défaut).</summary>
    [JsonPropertyName("init")]
    public string? Init { get; set; }

    /// <summary>Répartition automatique selon le débit (champ FOG <c>autoSpeedSplit</c>).</summary>
    [JsonPropertyName("autoSpeedSplit")]
    public bool? AutoSpeedSplit { get; set; }

    /// <summary>Nombre de membres (lecture seule).</summary>
    [JsonPropertyName("hostcount")]
    public int? HostCount { get; set; }
}

/// <summary>Snapin (<c>/snapin</c>).</summary>
public sealed class FogSnapin : FogEntity
{
    /// <summary>Nom du snapin.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Description.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Nom du fichier sur le nœud de stockage.</summary>
    [JsonPropertyName("file")]
    public string? File { get; set; }

    /// <summary>Arguments passés au fichier du snapin.</summary>
    [JsonPropertyName("args")]
    public string? Args { get; set; }

    /// <summary>Redémarrage après exécution (valeur FOG brute).</summary>
    [JsonPropertyName("reboot")]
    public string? Reboot { get; set; }

    /// <summary>Extinction après exécution (valeur FOG brute).</summary>
    [JsonPropertyName("shutdown")]
    public string? Shutdown { get; set; }

    /// <summary>Programme qui exécute le fichier (par exemple <c>powershell.exe</c> ou <c>msiexec.exe</c>).</summary>
    [JsonPropertyName("runWith")]
    public string? RunWith { get; set; }

    /// <summary>Arguments du programme d'exécution.</summary>
    [JsonPropertyName("runWithArgs")]
    public string? RunWithArgs { get; set; }

    /// <summary>Snapin protégé contre la suppression.</summary>
    [JsonPropertyName("protected")]
    public bool? Protected { get; set; }

    /// <summary>Snapin actif.</summary>
    [JsonPropertyName("isEnabled")]
    public bool? IsEnabled { get; set; }

    /// <summary>Réplication du snapin vers les autres nœuds du groupe de stockage.</summary>
    [JsonPropertyName("toReplicate")]
    public bool? ToReplicate { get; set; }

    /// <summary>Arguments masqués dans les journaux du client (champ FOG <c>hide</c>).</summary>
    [JsonPropertyName("hide")]
    public bool? Hide { get; set; }

    /// <summary>Exécution avant les autres logiciels (champ FOG <c>beforeSoftware</c>).</summary>
    [JsonPropertyName("beforeSoftware")]
    public bool? BeforeSoftware { get; set; }

    /// <summary>Système des postes concernés (<c>windows</c>, <c>linux</c>, <c>darwin</c> ; vide = tous).</summary>
    [JsonPropertyName("os")]
    public string? Os { get; set; }

    /// <summary>Délai en secondes (0 = aucun).</summary>
    [JsonPropertyName("timeout")]
    public int? Timeout { get; set; }

    /// <summary>Table des codes de retour, une ligne <c>code=classe</c> par code (voir <see cref="FogSnapinReturnCodes"/>) ; vide = table par défaut de FOG.</summary>
    [JsonPropertyName("returnCodes")]
    public string? ReturnCodes { get; set; }

    /// <summary>0 = snapin normal, 1 = paquet (zip).</summary>
    [JsonPropertyName("packtype")]
    public int? PackType { get; set; }

    /// <summary>Empreinte SHA-512 calculée par le serveur (le client refuse un snapin sans empreinte).</summary>
    [JsonPropertyName("hash")]
    public string? Hash { get; set; }

    /// <summary>Taille du fichier, en octets.</summary>
    [JsonPropertyName("size")]
    public long? Size { get; set; }

    /// <summary>Nombre maximal de réexécutions (champ FOG <c>rerunLimit</c>).</summary>
    [JsonPropertyName("rerunLimit")]
    public int? RerunLimit { get; set; }
}

/// <summary>Groupe de stockage (<c>/storagegroup</c>).</summary>
public sealed class FogStorageGroup : FogEntity
{
    /// <summary>Nom du groupe de stockage.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Description.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Réseaux de confiance (notation CIDR, séparés par des virgules).</summary>
    [JsonPropertyName("trustedcidrs")]
    public string? TrustedCidrs { get; set; }
}

/// <summary>Association d'une image ou d'un snapin à un groupe de stockage.</summary>
internal sealed class FogStorageAssociation : FogEntity
{
    [JsonPropertyName("imageID")]
    public int? ImageId { get; set; }

    [JsonPropertyName("snapinID")]
    public int? SnapinId { get; set; }

    [JsonPropertyName("storagegroupID")]
    public int? StorageGroupId { get; set; }

    [JsonPropertyName("primary")]
    public bool? Primary { get; set; }
}

/// <summary>Nœud de stockage (<c>/storagenode</c>). Le mot de passe et la clé ne sont jamais renvoyés.</summary>
public sealed class FogStorageNode : FogEntity
{
    /// <summary>Nom du nœud.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Description.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Nœud maître du groupe de stockage.</summary>
    [JsonPropertyName("isMaster")]
    public bool? IsMaster { get; set; }

    /// <summary>Groupe de stockage du nœud.</summary>
    [JsonPropertyName("storagegroupID")]
    public int? StorageGroupId { get; set; }

    /// <summary>Nœud actif.</summary>
    [JsonPropertyName("isEnabled")]
    public bool? IsEnabled { get; set; }

    /// <summary>Nœud affiché dans les graphiques du tableau de bord.</summary>
    [JsonPropertyName("isGraphEnabled")]
    public bool? IsGraphEnabled { get; set; }

    /// <summary>Racine des images.</summary>
    [JsonPropertyName("path")]
    public string? Path { get; set; }

    /// <summary>Chemin FTP de la racine des images.</summary>
    [JsonPropertyName("ftppath")]
    public string? FtpPath { get; set; }

    /// <summary>Dossier des snapins.</summary>
    [JsonPropertyName("snapinpath")]
    public string? SnapinPath { get; set; }

    /// <summary>Dossier des certificats SSL.</summary>
    [JsonPropertyName("sslpath")]
    public string? SslPath { get; set; }

    /// <summary>Adresse (nom ou IP) du nœud.</summary>
    [JsonPropertyName("ip")]
    public string? Ip { get; set; }

    /// <summary>Nombre maximal de clients simultanés.</summary>
    [JsonPropertyName("maxClients")]
    public int? MaxClients { get; set; }

    /// <summary>Compte de service du nœud (le mot de passe n'est jamais renvoyé).</summary>
    [JsonPropertyName("user")]
    public string? User { get; set; }

    /// <summary>Interface réseau utilisée par le nœud.</summary>
    [JsonPropertyName("interface")]
    public string? Interface { get; set; }

    /// <summary>Limite de bande passante de réplication (champ FOG <c>bandwidth</c>).</summary>
    [JsonPropertyName("bandwidth")]
    public int? Bandwidth { get; set; }

    /// <summary>Racine web de FOG sur le nœud (par exemple <c>/fog</c>).</summary>
    [JsonPropertyName("webroot")]
    public string? WebRoot { get; set; }

    /// <summary>Port SSH.</summary>
    [JsonPropertyName("sshport")]
    public int? SshPort { get; set; }

    /// <summary>Port FTP.</summary>
    [JsonPropertyName("ftpport")]
    public int? FtpPort { get; set; }

    /// <summary>Budget d'imagerie (champ FOG <c>imagingBudget</c>).</summary>
    [JsonPropertyName("imagingBudget")]
    public int? ImagingBudget { get; set; }

    /// <summary>Le nœud sert les images en HTTPS.</summary>
    [JsonPropertyName("serveHttps")]
    public bool? ServeHttps { get; set; }

    /// <summary>Le nœud récupère les images en HTTPS.</summary>
    [JsonPropertyName("pullHttps")]
    public bool? PullHttps { get; set; }

    /// <summary>Le nœud accepte les captures.</summary>
    [JsonPropertyName("acceptUpload")]
    public bool? AcceptUpload { get; set; }

    /// <summary>Le nœud répond ; donné par sa fiche, pas par la liste.</summary>
    [JsonPropertyName("online")]
    public bool? Online { get; set; }
}

/// <summary>Système d'exploitation FOG (<c>/os</c>).</summary>
public sealed class FogOperatingSystem : FogEntity
{
    /// <summary>Nom du système d'exploitation.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Description.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Famille : <c>windows</c>, <c>linux</c>, <c>macos</c> ou <c>other</c>.</summary>
    [JsonPropertyName("family")]
    public string? Family { get; set; }
}

/// <summary>Type d'image (<c>/imagetype</c>).</summary>
public sealed class FogImageType : FogEntity
{
    /// <summary>Libellé du type d'image.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Valeur (<c>n</c>, <c>mps</c>, <c>mpa</c>, <c>dd</c>).</summary>
    [JsonPropertyName("type")]
    public string? Type { get; set; }
}

/// <summary>Type de partition d'image (<c>/imagepartitiontype</c>).</summary>
public sealed class FogImagePartitionType : FogEntity
{
    /// <summary>Libellé du type de partition.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Valeur (<c>all</c>, <c>mbr</c>, <c>1</c> à <c>10</c>).</summary>
    [JsonPropertyName("type")]
    public string? Type { get; set; }
}

/// <summary>Tâche FOG (<c>/task</c>) : état et progression.</summary>
public sealed partial class FogTask : FogEntity
{
    /// <summary>Nom de la tâche.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Identifiant de l'hôte ciblé.</summary>
    [JsonPropertyName("hostID")]
    public int? HostId { get; set; }

    /// <summary>État (voir <see cref="FogTaskStates"/>).</summary>
    [JsonPropertyName("stateID")]
    public int? StateId { get; set; }

    /// <summary>Type (voir <see cref="FogTaskTypes"/>).</summary>
    [JsonPropertyName("typeID")]
    public int? TypeId { get; set; }

    /// <summary>Identifiant de l'image utilisée.</summary>
    [JsonPropertyName("imageID")]
    public int? ImageId { get; set; }

    /// <summary>Date de création.</summary>
    [JsonPropertyName("createdTime")]
    public DateTimeOffset? CreatedTime { get; set; }

    /// <summary>Auteur de la tâche.</summary>
    [JsonPropertyName("createdBy")]
    public string? CreatedBy { get; set; }

    /// <summary>Date d'enregistrement de la machine auprès du serveur.</summary>
    [JsonPropertyName("checkInTime")]
    public DateTimeOffset? CheckInTime { get; set; }

    /// <summary>Date de démarrage planifiée.</summary>
    [JsonPropertyName("scheduledStartTime")]
    public DateTimeOffset? ScheduledStartTime { get; set; }

    /// <summary>Date du dernier changement d'état.</summary>
    [JsonPropertyName("stateChangedTime")]
    public DateTimeOffset? StateChangedTime { get; set; }

    /// <summary>Tâche forcée (démarrage sans attendre).</summary>
    [JsonPropertyName("isForced")]
    public bool? IsForced { get; set; }

    /// <summary>Progression en pourcentage (entier).</summary>
    [JsonPropertyName("pct")]
    public int? Pct { get; set; }

    /// <summary>Progression telle qu'affichée par FOG (texte).</summary>
    [JsonPropertyName("percent")]
    public string? Percent { get; set; }

    /// <summary>Débit affiché par FOG (texte).</summary>
    [JsonPropertyName("bpm")]
    public string? Bpm { get; set; }

    /// <summary>Temps écoulé (texte FOG).</summary>
    [JsonPropertyName("timeElapsed")]
    public string? TimeElapsed { get; set; }

    /// <summary>Temps restant estimé (texte FOG).</summary>
    [JsonPropertyName("timeRemaining")]
    public string? TimeRemaining { get; set; }

    /// <summary>Volume déjà copié (texte FOG).</summary>
    [JsonPropertyName("dataCopied")]
    public string? DataCopied { get; set; }

    /// <summary>Nom de l'hôte ; donné par les listes.</summary>
    [JsonIgnore]
    public string? HostName => LinkText("hostLink");

    /// <summary>Nom de l'image ; donné par les listes.</summary>
    [JsonIgnore]
    public string? ImageName => LinkText("imageLink");

    /// <summary>Texte d'un lien de FOG : <c>&lt;a href="…"&gt;(38) - SALLE1-07&lt;/a&gt;</c>.</summary>
    private string? LinkText(string name)
    {
        if (Extra is null || !Extra.TryGetValue(name, out var link) || link.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var match = LinkName().Match(link.GetString()!);
        return match.Success ? System.Net.WebUtility.HtmlDecode(match.Groups[1].Value) : null;
    }

    [GeneratedRegex(@">\(\d+\) - ([^<]*)<", RegexOptions.CultureInvariant)]
    private static partial Regex LinkName();

    /// <summary>Volume total (texte FOG).</summary>
    [JsonPropertyName("dataTotal")]
    public string? DataTotal { get; set; }

    /// <summary>Groupe de stockage utilisé.</summary>
    [JsonPropertyName("storagegroupID")]
    public int? StorageGroupId { get; set; }

    /// <summary>Nœud de stockage utilisé.</summary>
    [JsonPropertyName("storagenodeID")]
    public int? StorageNodeId { get; set; }

    /// <summary>Extinction en fin de tâche (valeur FOG brute).</summary>
    [JsonPropertyName("shutdown")]
    public string? Shutdown { get; set; }

    /// <summary>Compte ciblé par une réinitialisation de mot de passe.</summary>
    [JsonPropertyName("passreset")]
    public string? PassReset { get; set; }

    /// <summary>Tâche en mode débogage.</summary>
    [JsonPropertyName("isDebug")]
    public bool? IsDebug { get; set; }

    /// <summary>Réveil réseau (Wake-on-LAN) au démarrage de la tâche.</summary>
    [JsonPropertyName("wol")]
    public bool? Wol { get; set; }

    /// <summary>Adresse MAC ciblée.</summary>
    [JsonPropertyName("mac")]
    public string? Mac { get; set; }

    /// <summary>Session multicast associée.</summary>
    [JsonPropertyName("multicastSessionID")]
    public int? MulticastSessionId { get; set; }
}

/// <summary>Type de tâche (<c>/tasktype</c>).</summary>
public sealed class FogTaskType : FogEntity
{
    /// <summary>Nom du type de tâche.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Description.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Icône affichée dans l'interface.</summary>
    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    /// <summary>Noyau FOS utilisé par ce type de tâche.</summary>
    [JsonPropertyName("kernel")]
    public string? Kernel { get; set; }

    /// <summary>Arguments du noyau FOS pour ce type de tâche.</summary>
    [JsonPropertyName("kernelArgs")]
    public string? KernelArgs { get; set; }

    /// <summary><c>fog</c> ou <c>user</c>.</summary>
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    /// <summary>Type de tâche réservé au menu avancé.</summary>
    [JsonPropertyName("isAdvanced")]
    public bool? IsAdvanced { get; set; }

    /// <summary><c>both</c>, <c>host</c> ou <c>group</c>.</summary>
    [JsonPropertyName("access")]
    public string? Access { get; set; }

    /// <summary>Initrd FOS utilisé par ce type de tâche.</summary>
    [JsonPropertyName("initrd")]
    public string? Initrd { get; set; }
}

/// <summary>État de tâche (<c>/taskstate</c>).</summary>
public sealed class FogTaskState : FogEntity
{
    /// <summary>Nom de l'état.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Description.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Ordre d'affichage.</summary>
    [JsonPropertyName("order")]
    public int? Order { get; set; }

    /// <summary>Icône affichée dans l'interface.</summary>
    [JsonPropertyName("icon")]
    public string? Icon { get; set; }
}

/// <summary>Entrée du menu iPXE de FOG (<c>/pxemenuoptions</c>).</summary>
public sealed class FogPxeMenuEntry : FogEntity
{
    /// <summary>Nom technique de l'entrée (étiquette iPXE).</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Libellé affiché dans le menu.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Script iPXE de l'entrée (ignoré si <see cref="WinpeId"/> est renseigné).</summary>
    [JsonPropertyName("params")]
    public string? Params { get; set; }

    /// <summary>Entrée sélectionnée par défaut.</summary>
    [JsonPropertyName("default")]
    public bool? Default { get; set; }

    /// <summary>Visibilité (voir <see cref="FogPxeMenuVisibility"/>).</summary>
    [JsonPropertyName("regMenu")]
    public int? RegMenu { get; set; }

    /// <summary>Arguments supplémentaires.</summary>
    [JsonPropertyName("args")]
    public string? Args { get; set; }

    /// <summary>Raccourci clavier activé.</summary>
    [JsonPropertyName("hotkey")]
    public bool? Hotkey { get; set; }

    /// <summary>Séquence de touches du raccourci.</summary>
    [JsonPropertyName("keysequence")]
    public string? KeySequence { get; set; }

    /// <summary>Ordre d'affichage.</summary>
    [JsonPropertyName("order")]
    public int? Order { get; set; }

    /// <summary>Média WinPE téléversé dans FOG (Imaging → Boot → WinPE Boot Media).</summary>
    [JsonPropertyName("winpeID")]
    public int? WinpeId { get; set; }

    /// <summary>Sous-menu qui contient l'entrée ; null = menu principal. Seule une entrée du menu principal peut être choisie par défaut.</summary>
    [JsonPropertyName("parent")]
    public int? Parent { get; set; }
}

/// <summary>Informations publiques du serveur (<c>/system/info</c>, sans authentification).</summary>
public sealed class FogSystemInfo
{
    /// <summary>Version de FOG.</summary>
    [JsonPropertyName("version")]
    public string? Version { get; set; }

    /// <summary>Autres champs renvoyés par le serveur (non modélisés).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>Pagination d'une liste v1.</summary>
public sealed class FogPageInfo
{
    /// <summary>Index du premier élément renvoyé.</summary>
    [JsonPropertyName("start")]
    public int? Start { get; set; }

    /// <summary>Taille de page appliquée.</summary>
    [JsonPropertyName("length")]
    public int? Length { get; set; }

    /// <summary>Nombre d'éléments renvoyés.</summary>
    [JsonPropertyName("returned")]
    public int? Returned { get; set; }
}

/// <summary>Liens de pagination d'une liste v1.</summary>
public sealed class FogPageLinks
{
    /// <summary>Lien de la page suivante (absent sur la dernière page).</summary>
    [JsonPropertyName("next")]
    public string? Next { get; set; }

    /// <summary>Lien de la page précédente.</summary>
    [JsonPropertyName("prev")]
    public string? Prev { get; set; }
}

/// <summary>Page de résultats d'une liste v1 (<c>{"data":[…],"page":{…},"links":{…}}</c>).</summary>
public sealed class FogPage<T>
{
    /// <summary>Éléments de la page.</summary>
    [JsonPropertyName("data")]
    public List<T> Data { get; set; } = new();

    /// <summary>Informations de pagination.</summary>
    [JsonPropertyName("page")]
    public FogPageInfo? Page { get; set; }

    /// <summary>Liens de pagination.</summary>
    [JsonPropertyName("links")]
    public FogPageLinks? Links { get; set; }
}

/// <summary>Référence d'une tâche créée (<c>{"tasks":[{"id":N,"url":"…"}]}</c>).</summary>
public sealed class FogTaskReference
{
    /// <summary>Identifiant de la tâche créée.</summary>
    [JsonPropertyName("id")]
    public int? Id { get; set; }

    /// <summary>URL de la ressource tâche.</summary>
    [JsonPropertyName("url")]
    public string? Url { get; set; }
}

/// <summary>Réponse d'une création de tâche.</summary>
public sealed class FogTaskCreation
{
    /// <summary>Tâches créées.</summary>
    [JsonPropertyName("tasks")]
    public List<FogTaskReference> Tasks { get; set; } = new();
}

/// <summary>Critères d'une liste (<c>filter</c>, <c>start</c>, <c>length</c>, <c>sort</c>, <c>fields</c>).</summary>
public sealed class FogQuery
{
    /// <summary>
    /// Filtres <c>champ=valeur</c> (champs de la base). Opérateurs : clé <c>champ[gte]</c> (gt, gte, lt, lte, ne, like) ;
    /// une virgule signifie IN ; <c>*</c> et <c>+</c> sont des jokers.
    /// </summary>
    public Dictionary<string, string> Filter { get; } = new(StringComparer.Ordinal);

    /// <summary>Index du premier élément à renvoyer (pagination, à partir de 0).</summary>
    public int? Start { get; set; }

    /// <summary>Nombre maximal d'éléments par page.</summary>
    public int? Length { get; set; }

    /// <summary>Tri (liste séparée par des virgules, préfixe <c>-</c> pour décroissant).</summary>
    public string? Sort { get; set; }

    /// <summary>Champs à renvoyer (liste séparée par des virgules).</summary>
    public string? Fields { get; set; }

    /// <summary>Ajoute un filtre et renvoie la requête (chaînage).</summary>
    public FogQuery Where(string field, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        ArgumentNullException.ThrowIfNull(value);
        Filter[field] = value;
        return this;
    }

    /// <summary>Copie des critères avec un autre point de départ (page suivante).</summary>
    internal FogQuery CopyWithStart(int start)
    {
        var copy = new FogQuery { Start = start, Length = Length, Sort = Sort, Fields = Fields };
        foreach (var (key, value) in Filter)
        {
            copy.Filter[key] = value;
        }

        return copy;
    }

    /// <summary>Chaîne de requête (sans <c>?</c>), vide si aucun critère.</summary>
    public string ToQueryString()
    {
        var parts = new List<string>();
        if (Filter.Count > 0)
        {
            var filter = string.Join('&', Filter.Select(kv => kv.Key + "=" + kv.Value));
            parts.Add("filter=" + Uri.EscapeDataString(filter));
        }

        if (Start is { } start)
        {
            parts.Add("start=" + start.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (Length is { } length)
        {
            parts.Add("length=" + length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(Sort))
        {
            parts.Add("sort=" + Uri.EscapeDataString(Sort));
        }

        if (!string.IsNullOrWhiteSpace(Fields))
        {
            parts.Add("fields=" + Uri.EscapeDataString(Fields));
        }

        return string.Join('&', parts);
    }
}
