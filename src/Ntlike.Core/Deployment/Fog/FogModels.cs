using System.Text.Json;
using System.Text.Json.Serialization;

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
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("ip")]
    public string? Ip { get; set; }

    /// <summary>Image associée (0 ou null = aucune).</summary>
    [JsonPropertyName("imageID")]
    public int? ImageId { get; set; }

    [JsonPropertyName("imagename")]
    public string? ImageName { get; set; }

    [JsonPropertyName("building")]
    public string? Building { get; set; }

    [JsonPropertyName("kernelArgs")]
    public string? KernelArgs { get; set; }

    [JsonPropertyName("kernel")]
    public string? Kernel { get; set; }

    [JsonPropertyName("kernelDevice")]
    public string? KernelDevice { get; set; }

    [JsonPropertyName("init")]
    public string? Init { get; set; }

    /// <summary>Jonction AD : chaîne d'un caractère <c>"1"</c>, <c>"0"</c> ou vide (reste une chaîne en v1).</summary>
    [JsonPropertyName("useAD")]
    public string? UseAd { get; set; }

    [JsonPropertyName("ADDomain")]
    public string? AdDomain { get; set; }

    [JsonPropertyName("ADOU")]
    public string? AdOu { get; set; }

    [JsonPropertyName("ADUser")]
    public string? AdUser { get; set; }

    /// <summary>Hôte en attente d'approbation.</summary>
    [JsonPropertyName("pending")]
    public bool? Pending { get; set; }

    [JsonPropertyName("enforce")]
    public bool? Enforce { get; set; }

    [JsonPropertyName("printerLevel")]
    public int? PrinterLevel { get; set; }

    [JsonPropertyName("biosexit")]
    public string? BiosExit { get; set; }

    [JsonPropertyName("efiexit")]
    public string? EfiExit { get; set; }

    [JsonPropertyName("hardwareModelID")]
    public int? HardwareModelId { get; set; }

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
    [JsonPropertyName("hostID")]
    public int? HostId { get; set; }

    [JsonPropertyName("mac")]
    public string? Mac { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("pending")]
    public bool? Pending { get; set; }

    [JsonPropertyName("primary")]
    public bool? Primary { get; set; }

    [JsonPropertyName("clientIgnore")]
    public bool? ClientIgnore { get; set; }

    [JsonPropertyName("imageIgnore")]
    public bool? ImageIgnore { get; set; }
}

/// <summary>Image FOG (<c>/image</c>) telle que renvoyée par le serveur.</summary>
public sealed class FogImage : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Dossier sous la racine des images du nœud de stockage.</summary>
    [JsonPropertyName("path")]
    public string? Path { get; set; }

    [JsonPropertyName("imageTypeID")]
    public int? ImageTypeId { get; set; }

    [JsonPropertyName("imagePartitionTypeID")]
    public int? ImagePartitionTypeId { get; set; }

    [JsonPropertyName("osID")]
    public int? OsId { get; set; }

    /// <summary>Format (<c>"0"</c> à <c>"6"</c>, voir <see cref="FogImageFormats"/>).</summary>
    [JsonPropertyName("format")]
    public string? Format { get; set; }

    [JsonPropertyName("compress")]
    public int? Compress { get; set; }

    [JsonPropertyName("protected")]
    public bool? Protected { get; set; }

    [JsonPropertyName("isEnabled")]
    public bool? IsEnabled { get; set; }

    [JsonPropertyName("toReplicate")]
    public bool? ToReplicate { get; set; }

    [JsonPropertyName("allowRemotePull")]
    public bool? AllowRemotePull { get; set; }

    [JsonPropertyName("archiveKeep")]
    public int? ArchiveKeep { get; set; }

    [JsonPropertyName("archID")]
    public int? ArchId { get; set; }

    [JsonPropertyName("sectorsize")]
    public int? SectorSize { get; set; }
}

/// <summary>Groupe d'hôtes (<c>/group</c>).</summary>
public sealed class FogGroup : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("order")]
    public int? Order { get; set; }

    [JsonPropertyName("expectedHosts")]
    public int? ExpectedHosts { get; set; }

    [JsonPropertyName("kernel")]
    public string? Kernel { get; set; }

    [JsonPropertyName("kernelArgs")]
    public string? KernelArgs { get; set; }

    [JsonPropertyName("kernelDevice")]
    public string? KernelDevice { get; set; }

    [JsonPropertyName("init")]
    public string? Init { get; set; }

    [JsonPropertyName("autoSpeedSplit")]
    public bool? AutoSpeedSplit { get; set; }

    /// <summary>Nombre de membres (lecture seule).</summary>
    [JsonPropertyName("hostcount")]
    public int? HostCount { get; set; }
}

/// <summary>Snapin (<c>/snapin</c>).</summary>
public sealed class FogSnapin : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Nom du fichier sur le nœud de stockage.</summary>
    [JsonPropertyName("file")]
    public string? File { get; set; }

    [JsonPropertyName("args")]
    public string? Args { get; set; }

    [JsonPropertyName("reboot")]
    public string? Reboot { get; set; }

    [JsonPropertyName("shutdown")]
    public string? Shutdown { get; set; }

    [JsonPropertyName("runWith")]
    public string? RunWith { get; set; }

    [JsonPropertyName("runWithArgs")]
    public string? RunWithArgs { get; set; }

    [JsonPropertyName("protected")]
    public bool? Protected { get; set; }

    [JsonPropertyName("isEnabled")]
    public bool? IsEnabled { get; set; }

    [JsonPropertyName("toReplicate")]
    public bool? ToReplicate { get; set; }

    [JsonPropertyName("hide")]
    public bool? Hide { get; set; }

    [JsonPropertyName("beforeSoftware")]
    public bool? BeforeSoftware { get; set; }

    [JsonPropertyName("os")]
    public string? Os { get; set; }

    /// <summary>Délai en secondes (0 = aucun).</summary>
    [JsonPropertyName("timeout")]
    public int? Timeout { get; set; }

    [JsonPropertyName("returnCodes")]
    public string? ReturnCodes { get; set; }

    /// <summary>0 = snapin normal, 1 = paquet (zip).</summary>
    [JsonPropertyName("packtype")]
    public int? PackType { get; set; }

    /// <summary>Empreinte SHA-512 calculée par le serveur (le client refuse un snapin sans empreinte).</summary>
    [JsonPropertyName("hash")]
    public string? Hash { get; set; }

    [JsonPropertyName("size")]
    public long? Size { get; set; }

    [JsonPropertyName("rerunLimit")]
    public int? RerunLimit { get; set; }
}

/// <summary>Groupe de stockage (<c>/storagegroup</c>).</summary>
public sealed class FogStorageGroup : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("trustedcidrs")]
    public string? TrustedCidrs { get; set; }
}

/// <summary>Nœud de stockage (<c>/storagenode</c>). Le mot de passe et la clé ne sont jamais renvoyés.</summary>
public sealed class FogStorageNode : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("isMaster")]
    public bool? IsMaster { get; set; }

    [JsonPropertyName("storagegroupID")]
    public int? StorageGroupId { get; set; }

    [JsonPropertyName("isEnabled")]
    public bool? IsEnabled { get; set; }

    [JsonPropertyName("isGraphEnabled")]
    public bool? IsGraphEnabled { get; set; }

    /// <summary>Racine des images.</summary>
    [JsonPropertyName("path")]
    public string? Path { get; set; }

    [JsonPropertyName("ftppath")]
    public string? FtpPath { get; set; }

    [JsonPropertyName("snapinpath")]
    public string? SnapinPath { get; set; }

    [JsonPropertyName("sslpath")]
    public string? SslPath { get; set; }

    /// <summary>Adresse (nom ou IP) du nœud.</summary>
    [JsonPropertyName("ip")]
    public string? Ip { get; set; }

    [JsonPropertyName("maxClients")]
    public int? MaxClients { get; set; }

    [JsonPropertyName("user")]
    public string? User { get; set; }

    [JsonPropertyName("interface")]
    public string? Interface { get; set; }

    [JsonPropertyName("bandwidth")]
    public int? Bandwidth { get; set; }

    [JsonPropertyName("webroot")]
    public string? WebRoot { get; set; }

    [JsonPropertyName("sshport")]
    public int? SshPort { get; set; }

    [JsonPropertyName("ftpport")]
    public int? FtpPort { get; set; }

    [JsonPropertyName("imagingBudget")]
    public int? ImagingBudget { get; set; }

    [JsonPropertyName("serveHttps")]
    public bool? ServeHttps { get; set; }

    [JsonPropertyName("pullHttps")]
    public bool? PullHttps { get; set; }

    [JsonPropertyName("acceptUpload")]
    public bool? AcceptUpload { get; set; }
}

/// <summary>Système d'exploitation FOG (<c>/os</c>).</summary>
public sealed class FogOperatingSystem : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Famille : <c>windows</c>, <c>linux</c>, <c>macos</c> ou <c>other</c>.</summary>
    [JsonPropertyName("family")]
    public string? Family { get; set; }
}

/// <summary>Type d'image (<c>/imagetype</c>).</summary>
public sealed class FogImageType : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Valeur (<c>n</c>, <c>mps</c>, <c>mpa</c>, <c>dd</c>).</summary>
    [JsonPropertyName("type")]
    public string? Type { get; set; }
}

/// <summary>Type de partition d'image (<c>/imagepartitiontype</c>).</summary>
public sealed class FogImagePartitionType : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Valeur (<c>all</c>, <c>mbr</c>, <c>1</c> à <c>10</c>).</summary>
    [JsonPropertyName("type")]
    public string? Type { get; set; }
}

/// <summary>Tâche FOG (<c>/task</c>) : état et progression.</summary>
public sealed class FogTask : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("hostID")]
    public int? HostId { get; set; }

    /// <summary>État (voir <see cref="FogTaskStates"/>).</summary>
    [JsonPropertyName("stateID")]
    public int? StateId { get; set; }

    /// <summary>Type (voir <see cref="FogTaskTypes"/>).</summary>
    [JsonPropertyName("typeID")]
    public int? TypeId { get; set; }

    [JsonPropertyName("imageID")]
    public int? ImageId { get; set; }

    [JsonPropertyName("createdTime")]
    public DateTimeOffset? CreatedTime { get; set; }

    [JsonPropertyName("createdBy")]
    public string? CreatedBy { get; set; }

    [JsonPropertyName("checkInTime")]
    public DateTimeOffset? CheckInTime { get; set; }

    [JsonPropertyName("scheduledStartTime")]
    public DateTimeOffset? ScheduledStartTime { get; set; }

    [JsonPropertyName("stateChangedTime")]
    public DateTimeOffset? StateChangedTime { get; set; }

    [JsonPropertyName("isForced")]
    public bool? IsForced { get; set; }

    /// <summary>Progression en pourcentage (entier).</summary>
    [JsonPropertyName("pct")]
    public int? Pct { get; set; }

    /// <summary>Progression telle qu'affichée par FOG (texte).</summary>
    [JsonPropertyName("percent")]
    public string? Percent { get; set; }

    [JsonPropertyName("bpm")]
    public string? Bpm { get; set; }

    [JsonPropertyName("timeElapsed")]
    public string? TimeElapsed { get; set; }

    [JsonPropertyName("timeRemaining")]
    public string? TimeRemaining { get; set; }

    [JsonPropertyName("dataCopied")]
    public string? DataCopied { get; set; }

    [JsonPropertyName("dataTotal")]
    public string? DataTotal { get; set; }

    [JsonPropertyName("storagegroupID")]
    public int? StorageGroupId { get; set; }

    [JsonPropertyName("storagenodeID")]
    public int? StorageNodeId { get; set; }

    [JsonPropertyName("shutdown")]
    public string? Shutdown { get; set; }

    [JsonPropertyName("passreset")]
    public string? PassReset { get; set; }

    [JsonPropertyName("isDebug")]
    public bool? IsDebug { get; set; }

    [JsonPropertyName("wol")]
    public bool? Wol { get; set; }

    [JsonPropertyName("mac")]
    public string? Mac { get; set; }

    [JsonPropertyName("multicastSessionID")]
    public int? MulticastSessionId { get; set; }
}

/// <summary>Type de tâche (<c>/tasktype</c>).</summary>
public sealed class FogTaskType : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("kernel")]
    public string? Kernel { get; set; }

    [JsonPropertyName("kernelArgs")]
    public string? KernelArgs { get; set; }

    /// <summary><c>fog</c> ou <c>user</c>.</summary>
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("isAdvanced")]
    public bool? IsAdvanced { get; set; }

    /// <summary><c>both</c>, <c>host</c> ou <c>group</c>.</summary>
    [JsonPropertyName("access")]
    public string? Access { get; set; }

    [JsonPropertyName("initrd")]
    public string? Initrd { get; set; }
}

/// <summary>État de tâche (<c>/taskstate</c>).</summary>
public sealed class FogTaskState : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("order")]
    public int? Order { get; set; }

    [JsonPropertyName("icon")]
    public string? Icon { get; set; }
}

/// <summary>Entrée du menu iPXE de FOG (<c>/pxemenuoptions</c>).</summary>
public sealed class FogPxeMenuEntry : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Script iPXE de l'entrée (ignoré si <see cref="WinpeId"/> est renseigné).</summary>
    [JsonPropertyName("params")]
    public string? Params { get; set; }

    [JsonPropertyName("default")]
    public bool? Default { get; set; }

    /// <summary>Visibilité (voir <see cref="FogPxeMenuVisibility"/>).</summary>
    [JsonPropertyName("regMenu")]
    public int? RegMenu { get; set; }

    [JsonPropertyName("args")]
    public string? Args { get; set; }

    [JsonPropertyName("hotkey")]
    public bool? Hotkey { get; set; }

    [JsonPropertyName("keysequence")]
    public string? KeySequence { get; set; }

    [JsonPropertyName("order")]
    public int? Order { get; set; }

    /// <summary>Média WinPE téléversé dans FOG (Imaging → Boot → WinPE Boot Media).</summary>
    [JsonPropertyName("winpeID")]
    public int? WinpeId { get; set; }
}

/// <summary>Informations publiques du serveur (<c>/system/info</c>, sans authentification).</summary>
public sealed class FogSystemInfo
{
    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>Pagination d'une liste v1.</summary>
public sealed class FogPageInfo
{
    [JsonPropertyName("start")]
    public int? Start { get; set; }

    [JsonPropertyName("length")]
    public int? Length { get; set; }

    [JsonPropertyName("returned")]
    public int? Returned { get; set; }
}

/// <summary>Liens de pagination d'une liste v1.</summary>
public sealed class FogPageLinks
{
    [JsonPropertyName("next")]
    public string? Next { get; set; }

    [JsonPropertyName("prev")]
    public string? Prev { get; set; }
}

/// <summary>Page de résultats d'une liste v1 (<c>{"data":[…],"page":{…},"links":{…}}</c>).</summary>
public sealed class FogPage<T>
{
    [JsonPropertyName("data")]
    public List<T> Data { get; set; } = new();

    [JsonPropertyName("page")]
    public FogPageInfo? Page { get; set; }

    [JsonPropertyName("links")]
    public FogPageLinks? Links { get; set; }
}

/// <summary>Référence d'une tâche créée (<c>{"tasks":[{"id":N,"url":"…"}]}</c>).</summary>
public sealed class FogTaskReference
{
    [JsonPropertyName("id")]
    public int? Id { get; set; }

    [JsonPropertyName("url")]
    public string? Url { get; set; }
}

/// <summary>Réponse d'une création de tâche.</summary>
public sealed class FogTaskCreation
{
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

    public int? Start { get; set; }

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
