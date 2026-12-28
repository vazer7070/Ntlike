using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Classes d'objets de l'API FOG (<c>/{classe}</c>), pour les accès génériques de <see cref="FogApiClient"/>.</summary>
public static class FogClasses
{
    public const string Architecture = "architecture";
    public const string Bundle = "bundle";
    public const string BundleItem = "bundleitem";
    public const string Group = "group";
    public const string GroupAssociation = "groupassociation";
    public const string HardwareManufacturer = "hardwaremanufacturer";
    public const string HardwareModel = "hardwaremodel";
    public const string HardwareModelRule = "hardwaremodelrule";
    public const string History = "history";
    public const string Host = "host";
    public const string Image = "image";
    public const string ImageAssociation = "imageassociation";
    public const string Inventory = "inventory";
    public const string Module = "module";
    public const string MulticastSession = "multicastsession";
    public const string MacAssociation = "macaddressassociation";
    public const string Plugin = "plugin";
    public const string PowerManagement = "powermanagement";
    public const string Printer = "printer";
    public const string PxeMenu = "pxemenuoptions";
    public const string RegistrationProfile = "regprofile";
    public const string ScheduledTask = "scheduledtask";
    public const string Setting = "setting";
    public const string Snapin = "snapin";
    public const string SnapinAssociation = "snapinassociation";
    public const string SnapinGroupAssociation = "snapingroupassociation";
    public const string Software = "software";
    public const string StorageGroup = "storagegroup";
    public const string StorageNode = "storagenode";
    public const string Task = "task";
    public const string TaskLog = "tasklog";
}

/// <summary>Réglage du serveur (<c>/setting</c>).</summary>
public sealed class FogSetting : FogEntity
{
    /// <summary>Nom (ex. <c>FOG_PXE_MENU_TIMEOUT</c>).</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Valeur ; null pour un mot de passe, que FOG ne renvoie jamais.</summary>
    [JsonPropertyName("value")]
    public string? Value { get; set; }

    [JsonPropertyName("category")]
    public string? Category { get; set; }
}

/// <summary>Profil d'inscription des postes inconnus (<c>/regprofile</c>).</summary>
public sealed class FogRegistrationProfile : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Identifiant du profil (minuscules, chiffres et tirets).</summary>
    [JsonPropertyName("slug")]
    public string? Slug { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Modèle de nom : chaque <c>*</c> est un chiffre du numéro.</summary>
    [JsonPropertyName("mask")]
    public string? Mask { get; set; }

    [JsonPropertyName("nextNumber")]
    public int? NextNumber { get; set; }

    [JsonPropertyName("imageID")]
    public int? ImageId { get; set; }

    /// <summary>Enregistre sur l'hôte la clé de produit lue dans le firmware.</summary>
    [JsonPropertyName("productKey")]
    public bool? ProductKey { get; set; }

    /// <summary>Déploie l'image aussitôt après l'inscription.</summary>
    [JsonPropertyName("deploy")]
    public bool? Deploy { get; set; }

    [JsonPropertyName("enabled")]
    public bool? Enabled { get; set; }

    /// <summary>FOG crée et tient à jour l'entrée de menu du profil.</summary>
    [JsonPropertyName("manageMenu")]
    public bool? ManageMenu { get; set; }

    /// <summary>Entrée de menu du profil (lecture seule).</summary>
    [JsonPropertyName("menuID")]
    public int? MenuId { get; set; }
}

/// <summary>Appartenance d'un hôte à un groupe (<c>/groupassociation</c>).</summary>
public sealed class FogGroupMembership : FogEntity
{
    [JsonPropertyName("hostID")]
    public int? HostId { get; set; }

    [JsonPropertyName("groupID")]
    public int? GroupId { get; set; }
}

/// <summary>Adresse MAC d'un hôte (<c>/macaddressassociation</c>).</summary>
public sealed class FogMacAssociation : FogEntity
{
    [JsonPropertyName("hostID")]
    public int? HostId { get; set; }

    [JsonPropertyName("mac")]
    public string? Mac { get; set; }

    [JsonPropertyName("primary")]
    public JsonElement? Primary { get; set; }

    [JsonPropertyName("pending")]
    public JsonElement? Pending { get; set; }

    [JsonPropertyName("imageIgnore")]
    public JsonElement? ImageIgnore { get; set; }

    [JsonPropertyName("clientIgnore")]
    public JsonElement? ClientIgnore { get; set; }

    /// <summary>Adresse principale de l'hôte.</summary>
    [JsonIgnore]
    public bool IsPrimary => IsSet(Primary);

    /// <summary>FOS ne reconnaît plus l'hôte à cette adresse.</summary>
    [JsonIgnore]
    public bool IgnoresImaging => IsSet(ImageIgnore);

    /// <summary>L'agent FOG n'est plus reconnu à cette adresse.</summary>
    [JsonIgnore]
    public bool IgnoresClient => IsSet(ClientIgnore);

    /// <summary>FOG écrit « 1 », 1 ou true selon la route.</summary>
    internal static bool IsSet(JsonElement? value) => value is { } v && v.ToString() is "1" or "True" or "true";
}

/// <summary>Tâche planifiée (<c>/scheduledtask</c>).</summary>
public sealed class FogScheduledTask : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary><c>Delayed</c> (une fois) ou <c>Cron</c> (répétée) dans une liste, <c>S</c> ou <c>C</c> dans une fiche.</summary>
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("taskTypeID")]
    public int? TaskTypeId { get; set; }

    [JsonPropertyName("taskTypeName")]
    public string? TaskTypeName { get; set; }

    [JsonPropertyName("minute")]
    public string? Minute { get; set; }

    [JsonPropertyName("hour")]
    public string? Hour { get; set; }

    [JsonPropertyName("dayOfMonth")]
    public string? DayOfMonth { get; set; }

    [JsonPropertyName("month")]
    public string? Month { get; set; }

    [JsonPropertyName("dayOfWeek")]
    public string? DayOfWeek { get; set; }

    [JsonPropertyName("isGroupTask")]
    public bool? IsGroupTask { get; set; }

    /// <summary>Hôte, ou groupe quand <see cref="IsGroupTask"/> est vrai.</summary>
    [JsonPropertyName("hostID")]
    public int? TargetId { get; set; }

    /// <summary>Date d'une tâche unique, en secondes Unix.</summary>
    [JsonPropertyName("scheduleTime")]
    public long? ScheduleTime { get; set; }

    [JsonPropertyName("isActive")]
    public bool? IsActive { get; set; }

    [JsonPropertyName("imageID")]
    public int? ImageId { get; set; }

    [JsonPropertyName("shutdown")]
    public bool? Shutdown { get; set; }

    /// <summary>La tâche se répète (cron).</summary>
    [JsonIgnore]
    public bool IsRecurring => Type is not null && Type.StartsWith("C", StringComparison.OrdinalIgnoreCase);

    /// <summary>Planification : expression cron ou date locale.</summary>
    [JsonIgnore]
    public string Schedule => IsRecurring
        ? string.Join(' ', Minute, Hour, DayOfMonth, Month, DayOfWeek)
        : ScheduleTime is > 0 ? Utilities.FrenchFormat.DateAndTime(DateTimeOffset.FromUnixTimeSeconds(ScheduleTime.Value)) : string.Empty;
}

/// <summary>Session multicast (<c>/multicastsession</c>).</summary>
public sealed class FogMulticastSession : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Nombre de postes attendus.</summary>
    [JsonPropertyName("clients")]
    public int? Clients { get; set; }

    [JsonPropertyName("percent")]
    public int? Percent { get; set; }

    [JsonPropertyName("starttime")]
    public DateTimeOffset? StartTime { get; set; }

    [JsonPropertyName("completetime")]
    public DateTimeOffset? CompleteTime { get; set; }

    [JsonPropertyName("stateID")]
    public int? StateId { get; set; }

    [JsonPropertyName("storagegroupID")]
    public int? StorageGroupId { get; set; }
}

/// <summary>Événement du journal de FOG (<c>/history</c>).</summary>
public sealed class FogHistoryEntry : FogEntity
{
    [JsonPropertyName("createdTime")]
    public DateTimeOffset? CreatedTime { get; set; }

    [JsonPropertyName("createdBy")]
    public string? CreatedBy { get; set; }

    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("subjectType")]
    public string? SubjectType { get; set; }

    [JsonPropertyName("subjectID")]
    public int? SubjectId { get; set; }

    [JsonPropertyName("subjectLabel")]
    public string? SubjectLabel { get; set; }

    [JsonPropertyName("summary")]
    public string? Summary { get; set; }

    [JsonPropertyName("info")]
    public string? Info { get; set; }
}

/// <summary>Changement d'état d'une tâche (<c>/tasklog</c>).</summary>
public sealed class FogTaskLogEntry : FogEntity
{
    [JsonPropertyName("taskID")]
    public int? TaskId { get; set; }

    [JsonPropertyName("stateID")]
    public int? StateId { get; set; }

    [JsonPropertyName("createdTime")]
    public DateTimeOffset? CreatedTime { get; set; }

    [JsonPropertyName("createdBy")]
    public string? CreatedBy { get; set; }

    [JsonPropertyName("hostID")]
    public int? HostId { get; set; }

    [JsonPropertyName("hostName")]
    public string? HostName { get; set; }

    [JsonPropertyName("taskTypeName")]
    public string? TaskTypeName { get; set; }

    [JsonPropertyName("imageName")]
    public string? ImageName { get; set; }

    [JsonPropertyName("statename")]
    public string? StateName { get; set; }

    [JsonPropertyName("summary")]
    public string? Summary { get; set; }
}

/// <summary>Logiciel géré par le client FOG (<c>/software</c>).</summary>
public sealed class FogSoftware : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Gestionnaire de paquets (ex. <c>winget</c>, <c>choco</c>, <c>snapin</c>).</summary>
    [JsonPropertyName("backend")]
    public string? Backend { get; set; }

    /// <summary>Identifiant du paquet.</summary>
    [JsonPropertyName("package")]
    public string? Package { get; set; }

    [JsonPropertyName("version")]
    public string? Version { get; set; }

    /// <summary>État voulu (<c>present</c> ou <c>absent</c>).</summary>
    [JsonPropertyName("state")]
    public string? State { get; set; }

    [JsonPropertyName("source")]
    public string? Source { get; set; }

    [JsonPropertyName("args")]
    public string? Args { get; set; }

    [JsonPropertyName("timeout")]
    public int? Timeout { get; set; }

    [JsonPropertyName("returnCodes")]
    public string? ReturnCodes { get; set; }

    [JsonPropertyName("isEnabled")]
    public bool? IsEnabled { get; set; }

    [JsonPropertyName("installSnapin")]
    public int? InstallSnapinId { get; set; }

    [JsonPropertyName("uninstallSnapin")]
    public int? UninstallSnapinId { get; set; }

    [JsonPropertyName("detectType")]
    public string? DetectType { get; set; }

    [JsonPropertyName("detectValue")]
    public string? DetectValue { get; set; }
}

/// <summary>Lot de snapins et de logiciels (<c>/bundle</c>).</summary>
public sealed class FogBundle : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }
}

/// <summary>Élément d'un lot (<c>/bundleitem</c>).</summary>
public sealed class FogBundleItem : FogEntity
{
    [JsonPropertyName("bundleID")]
    public int? BundleId { get; set; }

    /// <summary>Classe de l'élément (<c>snapin</c>, <c>software</c> ou <c>printer</c>).</summary>
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("itemID")]
    public int? ItemId { get; set; }

    [JsonPropertyName("sequence")]
    public int? Sequence { get; set; }

    [JsonPropertyName("state")]
    public string? State { get; set; }
}

/// <summary>Modèle de matériel (<c>/hardwaremodel</c>).</summary>
public sealed class FogHardwareModel : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("firmwarePolicy")]
    public string? FirmwarePolicy { get; set; }
}

/// <summary>Règle qui rattache un poste à un modèle (<c>/hardwaremodelrule</c>).</summary>
public sealed class FogHardwareModelRule : FogEntity
{
    [JsonPropertyName("modelID")]
    public int? ModelId { get; set; }

    [JsonPropertyName("manufacturerID")]
    public int? ManufacturerId { get; set; }

    [JsonPropertyName("source")]
    public string? Source { get; set; }

    [JsonPropertyName("mode")]
    public string? Mode { get; set; }

    [JsonPropertyName("pattern")]
    public string? Pattern { get; set; }
}

/// <summary>Constructeur de matériel (<c>/hardwaremanufacturer</c>).</summary>
public sealed class FogHardwareManufacturer : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }
}

/// <summary>Groupe à créer ou à modifier (<c>/group</c>) : seuls les champs renseignés sont envoyés.</summary>
public sealed class FogGroupDefinition
{
    /// <summary>Longueur maximale du nom d'un groupe FOG.</summary>
    public const int MaxNameLength = 50;

    /// <summary>Nom, unique ; obligatoire à la création.</summary>
    public string? Name { get; init; }

    public string? Description { get; init; }

    /// <summary>Image donnée à tous les hôtes du groupe.</summary>
    public int? ImageId { get; init; }

    /// <summary>Arguments du noyau de FOG pour les hôtes du groupe.</summary>
    public string? KernelArgs { get; init; }

    public string? Kernel { get; init; }

    public string? Init { get; init; }

    internal System.Text.Json.Nodes.JsonObject ToJson()
    {
        var json = new System.Text.Json.Nodes.JsonObject();
        FogRequestJson.Add(json, "name", Name);
        FogRequestJson.Add(json, "description", Description);
        FogRequestJson.Add(json, "imageID", ImageId);
        FogRequestJson.Add(json, "kernelArgs", KernelArgs);
        FogRequestJson.Add(json, "kernel", Kernel);
        FogRequestJson.Add(json, "init", Init);
        return json;
    }
}

/// <summary>Modification d'un snapin (<c>PUT /snapin/{id}</c>) : seuls les champs renseignés sont envoyés.</summary>
public sealed class FogSnapinUpdate
{
    public string? Name { get; init; }

    public string? Description { get; init; }

    /// <summary>Nom du fichier sur le nœud de stockage ; à changer avec <see cref="Hash"/> et <see cref="Size"/>.</summary>
    public string? File { get; init; }

    /// <summary>SHA-512 du fichier, en hexadécimal ; le client FOG le vérifie.</summary>
    public string? Hash { get; init; }

    public long? Size { get; init; }

    public string? Args { get; init; }

    public string? RunWith { get; init; }

    public string? RunWithArgs { get; init; }

    public bool? IsPack { get; init; }

    public int? TimeoutSeconds { get; init; }

    /// <summary>Redémarre le poste après l'exécution.</summary>
    public bool? Reboot { get; init; }

    /// <summary>Éteint le poste après l'exécution.</summary>
    public bool? Shutdown { get; init; }

    public bool? IsEnabled { get; init; }

    public bool? ToReplicate { get; init; }

    public string? OperatingSystem { get; init; }

    public string? ReturnCodes { get; init; }

    internal System.Text.Json.Nodes.JsonObject ToJson()
    {
        var json = new System.Text.Json.Nodes.JsonObject();
        FogRequestJson.Add(json, "name", Name);
        FogRequestJson.Add(json, "description", Description);
        FogRequestJson.Add(json, "file", File);
        FogRequestJson.Add(json, "hash", Hash);
        if (Size is { } size)
        {
            json["size"] = size;
        }

        FogRequestJson.Add(json, "args", Args);
        FogRequestJson.Add(json, "runWith", RunWith);
        FogRequestJson.Add(json, "runWithArgs", RunWithArgs);
        FogRequestJson.Add(json, "packtype", IsPack is { } pack ? pack ? 1 : 0 : null);
        FogRequestJson.Add(json, "timeout", TimeoutSeconds);
        FogRequestJson.Add(json, "reboot", Reboot is { } reboot ? reboot ? "1" : "0" : null);
        FogRequestJson.Add(json, "shutdown", Shutdown is { } shutdown ? shutdown ? "1" : "0" : null);
        FogRequestJson.Add(json, "isEnabled", IsEnabled);
        FogRequestJson.Add(json, "toReplicate", ToReplicate);
        FogRequestJson.Add(json, "os", OperatingSystem);
        FogRequestJson.Add(json, "returnCodes", ReturnCodes);
        return json;
    }
}
