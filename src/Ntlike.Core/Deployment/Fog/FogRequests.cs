using System.Text;
using System.Text.Json.Nodes;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Enregistrement d'un hôte (<c>POST /host</c>). La première adresse MAC devient l'adresse principale.</summary>
public sealed class FogHostRegistration
{
    /// <summary>Nom (15 caractères au plus, voir <see cref="FogHostNames"/>), unique.</summary>
    public required string Name { get; init; }

    /// <summary>Adresses MAC (au moins une) ; normalisées en <c>aa:bb:cc:dd:ee:ff</c> avant l'envoi.</summary>
    public required IReadOnlyList<string> Macs { get; init; }

    /// <summary>Description.</summary>
    public string? Description { get; init; }

    /// <summary>Image associée.</summary>
    public int? ImageId { get; init; }

    /// <summary>Impose le renommage et la jonction même si un utilisateur est connecté.</summary>
    public bool? Enforce { get; init; }

    /// <summary>Active la jonction AD par le client FOG (<c>useAD</c> = <c>"1"</c>).</summary>
    public bool? UseAd { get; init; }

    /// <summary>Domaine Active Directory à rejoindre.</summary>
    public string? AdDomain { get; init; }

    /// <summary>Unité d'organisation Active Directory.</summary>
    public string? AdOu { get; init; }

    /// <summary>Compte utilisé pour la jonction au domaine.</summary>
    public string? AdUser { get; init; }

    /// <summary>Mot de passe de jonction (envoyé en base64 UTF-8 dans <c>ADPass</c>, jamais renvoyé par le serveur).</summary>
    public SecretValue? AdPassword { get; init; }

    /// <summary>Clé de produit (écriture seule).</summary>
    public SecretValue? ProductKey { get; init; }

    /// <summary>Groupes (identifiants) auxquels ajouter l'hôte.</summary>
    public IReadOnlyList<int>? Groups { get; init; }

    /// <summary>Snapins (identifiants) à associer.</summary>
    public IReadOnlyList<int>? Snapins { get; init; }

    /// <summary>Imprimantes (identifiants) à associer.</summary>
    public IReadOnlyList<int>? Printers { get; init; }

    /// <summary>Modules du client FOG (identifiants) à activer.</summary>
    public IReadOnlyList<int>? Modules { get; init; }

    /// <summary>Autres champs de l'hôte, sous leur nom dans FOG (<c>kernelArgs</c>, <c>efiexit</c>…).</summary>
    public IReadOnlyDictionary<string, string>? OtherFields { get; init; }

    /// <summary>Vérifie les règles du serveur avant l'envoi ; renvoie les messages d'erreur (vide si valide).</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (FogHostNames.Validate(Name) is { } nameError)
        {
            errors.Add(nameError);
        }

        if (Macs is null || Macs.Count == 0)
        {
            errors.Add("Au moins une adresse MAC est requise pour enregistrer un hôte.");
        }
        else
        {
            foreach (var mac in Macs)
            {
                if (!FogMacAddress.TryNormalize(mac, out _))
                {
                    errors.Add($"Adresse MAC invalide : « {mac} ».");
                }
            }
        }

        if (UseAd == true && string.IsNullOrWhiteSpace(AdDomain))
        {
            errors.Add("La jonction AD est demandée sans domaine (ADDomain).");
        }

        return errors;
    }

    internal JsonObject ToJson(ISecretResolver secrets)
    {
        var json = new JsonObject
        {
            ["name"] = Name,
            ["macs"] = new JsonArray(Macs.Select(m => (JsonNode?)JsonValue.Create(FogMacAddress.Normalize(m))).Distinct(JsonNodeTextComparer.Instance).ToArray()),
        };
        FogRequestJson.Add(json, "description", Description);
        FogRequestJson.Add(json, "imageID", ImageId);
        FogRequestJson.Add(json, "enforce", Enforce);
        FogRequestJson.AddAd(json, UseAd, AdDomain, AdOu, AdUser, AdPassword, secrets);
        FogRequestJson.AddSecret(json, "productKey", ProductKey, "Clé de produit de l'hôte FOG", secrets, encode: false);
        FogRequestJson.AddIds(json, "groups", Groups);
        FogRequestJson.AddIds(json, "snapins", Snapins);
        FogRequestJson.AddIds(json, "printers", Printers);
        FogRequestJson.AddIds(json, "modules", Modules);
        FogRequestJson.AddFields(json, OtherFields);
        return json;
    }
}

/// <summary>
/// Mise à jour partielle d'un hôte (<c>PUT /host/{id}</c>) : seuls les champs renseignés sont envoyés.
/// Attention : <see cref="Macs"/> et <see cref="Groups"/> <b>remplacent</b> les listes existantes.
/// </summary>
public sealed class FogHostUpdate
{
    /// <summary>Nouveau nom (15 caractères au plus, voir <see cref="FogHostNames"/>).</summary>
    public string? Name { get; init; }

    /// <summary>Nouvelle description.</summary>
    public string? Description { get; init; }

    /// <summary>Nouvelle image associée.</summary>
    public int? ImageId { get; init; }

    /// <summary>Impose le renommage et la jonction même si un utilisateur est connecté.</summary>
    public bool? Enforce { get; init; }

    /// <summary>Active ou désactive la jonction AD par le client FOG.</summary>
    public bool? UseAd { get; init; }

    /// <summary>Domaine Active Directory à rejoindre.</summary>
    public string? AdDomain { get; init; }

    /// <summary>Unité d'organisation Active Directory.</summary>
    public string? AdOu { get; init; }

    /// <summary>Compte utilisé pour la jonction au domaine.</summary>
    public string? AdUser { get; init; }

    /// <summary>Mot de passe de jonction (envoyé en base64 UTF-8 dans <c>ADPass</c>, jamais renvoyé par le serveur).</summary>
    public SecretValue? AdPassword { get; init; }

    /// <summary>Clé de produit Windows de l'hôte (secret, jamais renvoyée par le serveur).</summary>
    public SecretValue? ProductKey { get; init; }

    /// <summary>Remplace toutes les adresses MAC de l'hôte.</summary>
    public IReadOnlyList<string>? Macs { get; init; }

    /// <summary>Remplace tous les groupes de l'hôte.</summary>
    public IReadOnlyList<int>? Groups { get; init; }

    /// <summary>Autres champs de l'hôte, sous leur nom dans FOG (<c>kernelArgs</c>, <c>efiexit</c>…).</summary>
    public IReadOnlyDictionary<string, string>? OtherFields { get; init; }

    internal JsonObject ToJson(ISecretResolver secrets)
    {
        if (Name is not null && FogHostNames.Validate(Name) is { } error)
        {
            throw new ArgumentException(error, nameof(Name));
        }

        var json = new JsonObject();
        FogRequestJson.Add(json, "name", Name);
        FogRequestJson.Add(json, "description", Description);
        FogRequestJson.Add(json, "imageID", ImageId);
        FogRequestJson.Add(json, "enforce", Enforce);
        FogRequestJson.AddAd(json, UseAd, AdDomain, AdOu, AdUser, AdPassword, secrets);
        FogRequestJson.AddSecret(json, "productKey", ProductKey, "Clé de produit de l'hôte FOG", secrets, encode: false);
        if (Macs is not null)
        {
            json["macs"] = new JsonArray(Macs.Select(m => (JsonNode?)JsonValue.Create(FogMacAddress.Normalize(m))).ToArray());
        }

        FogRequestJson.AddIds(json, "groups", Groups);
        FogRequestJson.AddFields(json, OtherFields);
        return json;
    }
}

/// <summary>Définition d'une image FOG (<c>POST /image</c> ou mise à jour partielle <c>PUT /image/{id}</c>).</summary>
public sealed class FogImageDefinition
{
    /// <summary>Longueur maximale du nom d'une image FOG.</summary>
    public const int MaxNameLength = 40;

    /// <summary>Nom de l'image (<see cref="MaxNameLength"/> caractères au plus), obligatoire à la création.</summary>
    public string? Name { get; init; }

    /// <summary>Description.</summary>
    public string? Description { get; init; }

    /// <summary>Dossier sous la racine des images du nœud de stockage.</summary>
    public string? Path { get; init; }

    /// <summary>Système d'exploitation (voir <see cref="FogOperatingSystems"/>).</summary>
    public int? OsId { get; init; }

    /// <summary>Type d'image (voir <see cref="FogImageTypes"/>).</summary>
    public int? ImageTypeId { get; init; }

    /// <summary>Toujours envoyé à la création (colonne obligatoire sans valeur par défaut).</summary>
    public int? ImagePartitionTypeId { get; init; }

    /// <summary>Format (voir <see cref="FogImageFormats"/>).</summary>
    public string? Format { get; init; }

    /// <summary>Niveau de compression (0 à 22).</summary>
    public int? Compress { get; init; }

    /// <summary>Image active.</summary>
    public bool? IsEnabled { get; init; }

    /// <summary>Réplication vers les autres nœuds du groupe de stockage.</summary>
    public bool? ToReplicate { get; init; }

    /// <summary>Protège l'image contre la suppression et l'écrasement par une capture.</summary>
    public bool? Protected { get; init; }

    /// <summary>Groupes de stockage (remplace la liste existante en mise à jour).</summary>
    public IReadOnlyList<int>? StorageGroups { get; init; }

    /// <summary>Octets occupés par chaque partition, tels que FOS les annonce (<c>1048576:7340032:</c>) : taille montrée par FOG.</summary>
    public string? Size { get; init; }

    /// <summary>Taille logique des secteurs du disque d'origine, en octets.</summary>
    public int? SectorSize { get; init; }

    /// <summary>Numéro de capture : l'augmenter périme les contrôles d'intégrité faits sur les fichiers précédents.</summary>
    public int? Generation { get; init; }

    /// <summary>Messages d'erreur (vide si la définition est valide pour une création).</summary>
    public IReadOnlyList<string> ValidateForCreate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Name))
        {
            errors.Add("Le nom de l'image FOG est obligatoire.");
        }
        else if (Name.Length > MaxNameLength)
        {
            errors.Add($"Le nom de l'image FOG « {Name} » dépasse {MaxNameLength} caractères.");
        }

        if (string.IsNullOrWhiteSpace(Path))
        {
            errors.Add("Le dossier de l'image FOG (path) est obligatoire.");
        }
        else if (!IsValidPath(Path))
        {
            errors.Add($"Le dossier de l'image FOG « {Path} » n'est pas valide.");
        }

        if (OsId is null or <= 0)
        {
            errors.Add("Le système d'exploitation de l'image FOG (osID) est obligatoire.");
        }

        if (ImageTypeId is null or <= 0)
        {
            errors.Add("Le type d'image FOG (imageTypeID) est obligatoire.");
        }

        if (ImagePartitionTypeId is null or <= 0)
        {
            errors.Add("Le type de partition FOG (imagePartitionTypeID) est obligatoire.");
        }

        if (Compress is < 0 or > 22)
        {
            errors.Add("Le niveau de compression FOG doit être compris entre 0 et 22.");
        }

        return errors;
    }

    /// <summary>Indique si un dossier d'image est accepté par FOG (pas de caractère de contrôle, ni <c>.</c>, <c>..</c>, <c>.chunks</c>, <c>.fog-pull</c>).</summary>
    public static bool IsValidPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl))
        {
            return false;
        }

        var trimmed = path.Trim().Trim('/');
        return trimmed.Length > 0
            && trimmed is not ("." or "..")
            && !trimmed.Split('/').Any(s => s is "." or ".." or ".chunks" or ".fog-pull" or "");
    }

    /// <summary>
    /// Définition d'image d'après le preset : nom (preset si absent, tronqué à 40 caractères), dossier dérivé du nom,
    /// système d'exploitation déduit de la build (Windows 11 à partir de 22000, Windows Server pour une image serveur),
    /// type 1, partition 1, format Zstd (<c>"5"</c>). <paramref name="knownOsId"/> évite la déduction.
    /// </summary>
    public static FogImageDefinition FromOptions(FogOptions options, string presetName, int? build = null, bool isServer = false, int? knownOsId = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var name = string.IsNullOrWhiteSpace(options.ImageName) ? presetName : options.ImageName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            name = "NTLike";
        }

        if (name.Length > MaxNameLength)
        {
            name = name[..MaxNameLength].TrimEnd();
        }

        return new FogImageDefinition
        {
            Name = name,
            Description = "Image produite par NTLike",
            Path = string.IsNullOrWhiteSpace(options.ImagePath) ? SuggestPath(name) : options.ImagePath.Trim(),
            OsId = options.OsId ?? knownOsId ?? GuessOsId(build, isServer),
            ImageTypeId = options.ImageTypeId ?? FogImageTypes.SingleDiskResizable,
            ImagePartitionTypeId = options.PartitionTypeId ?? FogImagePartitionTypes.Everything,
            Format = FogImageFormats.PartcloneZstd,
            Compress = options.ImageCompression,
            IsEnabled = true,
            ToReplicate = true,
            StorageGroups = options.StorageGroupId is { } group ? [group] : null,
        };
    }

    /// <summary>Système d'exploitation FOG d'après la build Windows : Windows Server, Windows 11 (≥ 22000) ou Windows 10.</summary>
    public static int GuessOsId(int? build, bool isServer = false)
    {
        if (isServer)
        {
            return FogOperatingSystems.WindowsServer;
        }

        return build is >= 22000 ? FogOperatingSystems.Windows11 : FogOperatingSystems.Windows10;
    }

    /// <summary>Dossier d'image dérivé d'un nom : lettres et chiffres ASCII, <c>-</c> et <c>_</c> (autres caractères remplacés par <c>-</c>).</summary>
    public static string SuggestPath(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            builder.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-');
        }

        var path = builder.ToString().Trim('-');
        while (path.Contains("--", StringComparison.Ordinal))
        {
            path = path.Replace("--", "-", StringComparison.Ordinal);
        }

        return path.Length == 0 ? "NTLike" : path;
    }

    internal JsonObject ToJson()
    {
        var json = new JsonObject();
        FogRequestJson.Add(json, "name", Name);
        FogRequestJson.Add(json, "description", Description);
        FogRequestJson.Add(json, "path", Path);
        FogRequestJson.Add(json, "osID", OsId);
        FogRequestJson.Add(json, "imageTypeID", ImageTypeId);
        FogRequestJson.Add(json, "imagePartitionTypeID", ImagePartitionTypeId);
        FogRequestJson.Add(json, "format", Format);
        FogRequestJson.Add(json, "compress", Compress);
        FogRequestJson.Add(json, "isEnabled", IsEnabled);
        FogRequestJson.Add(json, "toReplicate", ToReplicate);
        FogRequestJson.Add(json, "protected", Protected);
        FogRequestJson.Add(json, "size", Size);
        FogRequestJson.Add(json, "sectorsize", SectorSize);
        FogRequestJson.Add(json, "generation", Generation);
        FogRequestJson.AddIds(json, "storagegroups", StorageGroups);
        return json;
    }

    /// <summary>Corps JSON (indenté) de la création, sans secret.</summary>
    public string ToJsonString(bool indented = true) => ToJson().ToJsonString(new System.Text.Json.JsonSerializerOptions(FogJson.Options) { WriteIndented = indented });
}

/// <summary>Tâche à créer pour un hôte (<c>POST /host/{id}/task</c>).</summary>
public sealed class FogTaskRequest
{
    /// <summary>Type de tâche (voir <see cref="FogTaskTypes"/>), obligatoire.</summary>
    public required int TaskTypeId { get; init; }

    /// <summary>Nom de la tâche (sinon nom attribué par le serveur).</summary>
    public string? TaskName { get; init; }

    /// <summary>Éteint la machine à la fin (défaut serveur : non).</summary>
    public bool? Shutdown { get; init; }

    /// <summary>Exécute la tâche en mode débogage (console FOS).</summary>
    public bool? Debug { get; init; }

    /// <summary>Réveil par le réseau (défaut serveur : oui).</summary>
    public bool? Wol { get; init; }

    /// <summary>Déploie tous les snapins de l'hôte.</summary>
    public bool DeployAllSnapins { get; init; }

    /// <summary>Déploie un seul snapin (identifiant) ; prioritaire sur <see cref="DeployAllSnapins"/>.</summary>
    public int? DeploySnapinId { get; init; }

    /// <summary>Arrête le déploiement des snapins au premier échec (champ <c>snapinAbortOnFailure</c>).</summary>
    public bool? SnapinAbortOnFailure { get; init; }

    /// <summary>Champ <c>passreset</c> de la tâche (réinitialisation de mot de passe).</summary>
    public bool? PassReset { get; init; }

    internal JsonObject ToJson()
    {
        var json = new JsonObject { ["taskTypeID"] = TaskTypeId };
        FogRequestJson.Add(json, "taskName", TaskName);
        FogRequestJson.Add(json, "shutdown", Shutdown);
        FogRequestJson.Add(json, "debug", Debug);
        FogRequestJson.Add(json, "wol", Wol);
        if (DeploySnapinId is { } snapin)
        {
            json["deploySnapins"] = snapin;
        }
        else if (DeployAllSnapins)
        {
            json["deploySnapins"] = true;
        }

        FogRequestJson.Add(json, "snapinAbortOnFailure", SnapinAbortOnFailure);
        FogRequestJson.Add(json, "passreset", PassReset);
        return json;
    }
}

/// <summary>Gestion des hôtes déjà occupés lors d'une tâche de groupe.</summary>
public enum FogGroupTaskConflicts
{
    /// <summary>Exclut les hôtes ayant déjà une tâche active.</summary>
    Exclude,

    /// <summary>Remplace leurs tâches (nécessite le droit <c>task.task</c>).</summary>
    Replace,
}

/// <summary>Tâche à créer pour un groupe (<c>POST /group/{id}/task</c>).</summary>
public sealed class FogGroupTaskRequest
{
    /// <summary>Type de tâche : <see cref="FogTaskTypes.Deploy"/> (unicast) ou <see cref="FogTaskTypes.Multicast"/>.</summary>
    public int TaskTypeId { get; init; } = FogTaskTypes.Deploy;

    /// <summary>Nom de la tâche (sinon nom attribué par le serveur).</summary>
    public string? TaskName { get; init; }

    /// <summary>Image à déployer sur les membres (sinon celle de chaque hôte).</summary>
    public int? ImageId { get; init; }

    /// <summary>Traitement des membres ayant déjà une tâche active (exclus par défaut).</summary>
    public FogGroupTaskConflicts Conflicts { get; init; } = FogGroupTaskConflicts.Exclude;

    /// <summary>Multicast réparti par groupe de stockage (requis si les hôtes en couvrent plusieurs).</summary>
    public bool? SplitByStorageGroup { get; init; }

    /// <summary>Éteint les machines à la fin.</summary>
    public bool? Shutdown { get; init; }

    /// <summary>Réveil par le réseau des membres.</summary>
    public bool? Wol { get; init; }

    /// <summary>Déploie tous les snapins de chaque membre.</summary>
    public bool DeployAllSnapins { get; init; }

    internal JsonObject ToJson()
    {
        var json = new JsonObject { ["taskTypeID"] = TaskTypeId };
        FogRequestJson.Add(json, "taskName", TaskName);
        FogRequestJson.Add(json, "imageID", ImageId);
        json["conflicts"] = Conflicts == FogGroupTaskConflicts.Replace ? "replace" : "exclude";
        FogRequestJson.Add(json, "splitByStorageGroup", SplitByStorageGroup);
        FogRequestJson.Add(json, "shutdown", Shutdown);
        FogRequestJson.Add(json, "wol", Wol);
        if (DeployAllSnapins)
        {
            json["deploySnapins"] = true;
        }

        return json;
    }
}

/// <summary>Snapin à créer avec son fichier (<c>POST /snapin/createwithfile</c>, multipart).</summary>
public sealed class FogSnapinUpload
{
    /// <summary>Nom du snapin (champ <c>snapin</c>), unique.</summary>
    public required string Name { get; init; }

    /// <summary>Description du snapin.</summary>
    public string? Description { get; init; }

    /// <summary>Paquet zip (<c>packtype</c> = 1) ou fichier simple (0).</summary>
    public bool IsPack { get; init; }

    /// <summary>Programme lanceur (champ <c>rw</c>), ex. <c>cmd.exe</c>.</summary>
    public string? RunWith { get; init; }

    /// <summary>Arguments du lanceur (champ <c>rwa</c>), ex. <c>/c "[FOG_SNAPIN_PATH]\install.cmd"</c>.</summary>
    public string? RunWithArgs { get; init; }

    /// <summary>Arguments du fichier (champ <c>args</c>, ignoré pour un paquet).</summary>
    public string? Args { get; init; }

    /// <summary>Délai maximal en secondes (champ <c>timeout</c>).</summary>
    public int? TimeoutSeconds { get; init; }

    /// <summary>Groupe de stockage (champ <c>storagegroup</c>) ; null = plus petit identifiant.</summary>
    public int? StorageGroupId { get; init; }

    /// <summary>Action après exécution (champ <c>action</c>), voir <see cref="FogSnapinActions"/> ; null = aucune.</summary>
    public string? Action { get; init; }

    /// <summary>Exécuter avant l'installation des logiciels (champ <c>beforeSoftware</c>, sa présence vaut 1).</summary>
    public bool BeforeSoftware { get; init; }

    /// <summary>Snapin actif (champ <c>isEnabled</c>, sa présence vaut 1). FOG crée un snapin désactivé si le champ manque.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Copie vers les autres nœuds du groupe de stockage (champ <c>toReplicate</c>, sa présence vaut 1).</summary>
    public bool Replicate { get; init; } = true;

    /// <summary>Système des postes concernés (champ <c>os</c>) : <c>windows</c>, <c>linux</c> ou <c>darwin</c> ; vide = tous.</summary>
    public string? OperatingSystem { get; init; } = "windows";

    /// <summary>Table des codes de retour (champ <c>returnCodes</c>, voir <see cref="FogSnapinReturnCodes"/>) ; null = table par défaut de FOG.</summary>
    public string? ReturnCodes { get; init; }

    internal IEnumerable<KeyValuePair<string, string>> ToFields()
    {
        yield return new("snapin", Name);
        if (Description is not null)
        {
            yield return new("description", Description);
        }

        yield return new("packtype", IsPack ? "1" : "0");
        if (RunWith is not null)
        {
            yield return new("rw", RunWith);
        }

        if (RunWithArgs is not null)
        {
            yield return new("rwa", RunWithArgs);
        }

        if (Args is not null)
        {
            yield return new("args", Args);
        }

        if (TimeoutSeconds is { } timeout)
        {
            yield return new("timeout", timeout.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (StorageGroupId is { } group)
        {
            yield return new("storagegroup", group.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (Action is "reboot" or "shutdown")
        {
            yield return new("action", Action);
        }

        if (BeforeSoftware)
        {
            yield return new("beforeSoftware", "1");
        }

        if (Enabled)
        {
            yield return new("isEnabled", "1");
        }

        if (Replicate)
        {
            yield return new("toReplicate", "1");
        }

        if (!string.IsNullOrWhiteSpace(OperatingSystem))
        {
            yield return new("os", OperatingSystem);
        }

        if (!string.IsNullOrWhiteSpace(ReturnCodes))
        {
            yield return new("returnCodes", ReturnCodes);
        }
    }
}

/// <summary>Ce que fait le poste après un snapin, même en échec (champ <c>action</c>).</summary>
public static class FogSnapinActions
{
    public const string Reboot = "reboot";

    public const string Shutdown = "shutdown";
}

/// <summary>
/// Table des codes de retour d'un snapin (champ <c>returnCodes</c> de FOG 1.8) : une ligne <c>code=classe</c> par code, avec les
/// classes <c>success</c>, <c>reboot</c> (installé, redémarrer pour finir), <c>retry</c>, <c>reboot_rerun</c> et <c>failed</c>.
/// Elle remplace la table par défaut de FOG ; un code absent de la table est un échec, sauf 0.
/// </summary>
public static class FogSnapinReturnCodes
{
    /// <summary>Table qui accepte ces codes. Comme FOG par défaut, 1641 et 3010 demandent un redémarrage et 1618 (une autre installation est en cours) un nouvel essai.</summary>
    /// <param name="successCodes">Codes de retour d'une installation réussie.</param>
    public static string FromSuccessCodes(IEnumerable<int> successCodes)
    {
        ArgumentNullException.ThrowIfNull(successCodes);
        var table = new SortedDictionary<int, string> { [1618] = "retry" };
        foreach (var code in successCodes)
        {
            table[code] = code is 1641 or 3010 ? "reboot" : "success";
        }

        return string.Join('\n', table.Select(e => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{e.Key}={e.Value}")));
    }
}

/// <summary>Entrée du menu iPXE à créer ou mettre à jour (<c>/pxemenuoptions</c>).</summary>
public sealed class FogPxeMenuEntryDefinition
{
    /// <summary>Étiquettes réservées par le générateur de menu de FOG (refusées comme nom d'entrée).</summary>
    public static readonly IReadOnlyList<string> ReservedNames =
        ["MENU", "bootme", "console_set", "alt_console", "get_console", "fog.back", "fog.memtest.efi", "sbenrollfail"];

    /// <summary>Nom (100 caractères au plus), unique.</summary>
    public required string Name { get; init; }

    /// <summary>Libellé affiché dans le menu.</summary>
    public string? Description { get; init; }

    /// <summary>Script iPXE ; doit se terminer par <c>boot || goto MENU</c> (FOG ajoute des lignes après le script).</summary>
    public string? Params { get; init; }

    /// <summary>Média WinPE téléversé dans FOG : FOG écrit alors lui-même le script (<see cref="Params"/> est ignoré).</summary>
    public int? WinpeId { get; init; }

    /// <summary>Paramètres du noyau de FOG (ex. <c>mode=autoreg</c>) : l'entrée démarre alors FOG lui-même, sans script.</summary>
    public string? Args { get; init; }

    /// <summary>Visibilité (voir <see cref="FogPxeMenuVisibility"/>).</summary>
    public int RegMenu { get; init; } = FogPxeMenuVisibility.AllHosts;

    /// <summary>Ordre d'affichage.</summary>
    public int? Order { get; init; }

    /// <summary>Entrée sélectionnée par défaut.</summary>
    public bool? Default { get; init; }

    /// <summary>Messages d'erreur (vide si l'entrée est valide).</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Name))
        {
            errors.Add("Le nom de l'entrée du menu iPXE est obligatoire.");
        }
        else
        {
            if (Name.Length > 100)
            {
                errors.Add("Le nom de l'entrée du menu iPXE dépasse 100 caractères.");
            }

            if (ReservedNames.Any(r => string.Equals(r, Name, StringComparison.OrdinalIgnoreCase)))
            {
                errors.Add($"« {Name} » est une étiquette réservée du menu iPXE de FOG.");
            }

            if (Name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            {
                errors.Add("Le nom de l'entrée du menu iPXE ne doit contenir ni espace ni caractère de contrôle.");
            }
        }

        if (WinpeId is null)
        {
            if (string.IsNullOrWhiteSpace(Params))
            {
                if (string.IsNullOrWhiteSpace(Args))
                {
                    errors.Add("L'entrée du menu iPXE n'a ni script (params) ni média WinPE (winpeID).");
                }
            }
            else if (!FogIpxe.EndsWithBootOrMenu(Params))
            {
                errors.Add("Le script iPXE doit se terminer par « boot || goto MENU ».");
            }
        }

        if (RegMenu is < 0 or > 7)
        {
            errors.Add("La visibilité regMenu doit être comprise entre 0 et 7.");
        }

        return errors;
    }

    internal JsonObject ToJson()
    {
        var json = new JsonObject { ["name"] = Name };
        FogRequestJson.Add(json, "description", Description);
        if (WinpeId is { } winpe)
        {
            json["winpeID"] = winpe;
        }
        else
        {
            FogRequestJson.Add(json, "params", Params);
        }

        FogRequestJson.Add(json, "args", Args);

        json["regMenu"] = RegMenu;
        FogRequestJson.Add(json, "order", Order);
        FogRequestJson.Add(json, "default", Default);
        return json;
    }

    /// <summary>Corps JSON (indenté) de la création.</summary>
    public string ToJsonString(bool indented = true) => ToJson().ToJsonString(new System.Text.Json.JsonSerializerOptions(FogJson.Options) { WriteIndented = indented });
}

/// <summary>Scripts iPXE pour FOG (entrées <c>params</c> démarrant un WinPE par wimboot).</summary>
public static class FogIpxe
{
    /// <summary>Dernière ligne obligatoire d'un script <c>params</c> : FOG ajoute ses propres lignes après le script.</summary>
    public const string BootOrMenu = "boot || goto MENU";

    /// <summary>wimboot fourni par FOG 1.8 (<c>${boot-url}/service/ipxe/wimboot</c>).</summary>
    public const string WimbootUrl = "${boot-url}/service/ipxe/wimboot";

    /// <summary>Dossier par défaut des fichiers du kit sous la racine web de FOG.</summary>
    public const string DefaultFilesBaseUrl = "${boot-url}/ntlike";

    /// <summary>Fichiers à héberger pour wimboot (nom servi → nom passé à wimboot).</summary>
    public static readonly IReadOnlyList<(string File, string WimbootName)> HostedFiles =
        [("BCD", "BCD"), ("boot.sdi", "boot.sdi"), ("boot.wim", "boot.wim")];

    /// <summary>
    /// Script <c>params</c> démarrant un WinPE par wimboot : <c>kernel</c> wimboot de FOG, <c>initrd</c> BCD, boot.sdi et
    /// boot.wim depuis <paramref name="filesBaseUrl"/>, puis <c>boot || goto MENU</c>. Fins de ligne LF, ASCII.
    /// </summary>
    public static string WimbootScript(string? filesBaseUrl = null)
    {
        var baseUrl = string.IsNullOrWhiteSpace(filesBaseUrl) ? DefaultFilesBaseUrl : filesBaseUrl.Trim().TrimEnd('/');
        var builder = new StringBuilder();
        builder.Append("kernel ").Append(WimbootUrl).Append('\n');
        foreach (var (file, name) in HostedFiles)
        {
            builder.Append("initrd ").Append(baseUrl).Append('/').Append(file).Append(' ').Append(name).Append('\n');
        }

        builder.Append(BootOrMenu).Append('\n');
        return builder.ToString();
    }

    /// <summary>Indique si une URL de base est acceptable pour iPXE (http/https, ou commençant par une variable <c>${…}</c>), ASCII sans espace.</summary>
    public static bool IsValidBaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var text = url.Trim();
        if (text.Any(c => c > 127 || char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            return false;
        }

        if (text.StartsWith("${", StringComparison.Ordinal))
        {
            return text.IndexOf('}', StringComparison.Ordinal) > 2;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    /// <summary>Indique si la dernière ligne non vide du script est <c>boot || goto MENU</c>.</summary>
    public static bool EndsWithBootOrMenu(string script)
    {
        var last = script.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
        return string.Equals(last, BootOrMenu, StringComparison.Ordinal);
    }
}

/// <summary>Aides de construction des corps JSON (champs nuls omis, secrets résolus à la demande).</summary>
internal static class FogRequestJson
{
    public static void Add(JsonObject json, string name, string? value)
    {
        if (value is not null)
        {
            json[name] = value;
        }
    }

    public static void Add(JsonObject json, string name, int? value)
    {
        if (value is { } v)
        {
            json[name] = v;
        }
    }

    public static void Add(JsonObject json, string name, bool? value)
    {
        if (value is { } v)
        {
            json[name] = v;
        }
    }

    public static void AddIds(JsonObject json, string name, IReadOnlyList<int>? ids)
    {
        if (ids is not null)
        {
            json[name] = new JsonArray(ids.Distinct().Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());
        }
    }

    public static void AddFields(JsonObject json, IReadOnlyDictionary<string, string>? fields)
    {
        foreach (var (name, value) in fields ?? new Dictionary<string, string>())
        {
            json.TryAdd(name, JsonValue.Create(value));
        }
    }

    public static void AddAd(JsonObject json, bool? useAd, string? domain, string? ou, string? user, SecretValue? password, ISecretResolver secrets)
    {
        if (useAd is { } use)
        {
            // useAD est une colonne char(1) : elle reste une chaîne en v1.
            json["useAD"] = use ? "1" : "0";
        }

        Add(json, "ADDomain", domain);
        Add(json, "ADOU", ou);
        Add(json, "ADUser", user);
        AddSecret(json, "ADPass", password, "Mot de passe de jonction AD de l'hôte FOG", secrets, encode: true);
    }

    /// <summary>Ajoute un secret résolu ; <paramref name="encode"/> = base64 du texte UTF-8 (forme attendue pour <c>ADPass</c>).</summary>
    public static void AddSecret(JsonObject json, string name, SecretValue? secret, string purpose, ISecretResolver secrets, bool encode)
    {
        if (secret is null || secret.IsEmpty)
        {
            return;
        }

        var value = secrets.Resolve(secret, purpose);
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        json[name] = encode ? EncodeAdPassword(value) : value;
    }

    /// <summary>Encodage de <c>ADPass</c> : base64 du mot de passe en UTF-8 (évite les pièges de décodage du serveur).</summary>
    public static string EncodeAdPassword(string password) => Convert.ToBase64String(Encoding.UTF8.GetBytes(password));
}

/// <summary>Comparateur de nœuds JSON par texte (dédoublonnage des MAC).</summary>
internal sealed class JsonNodeTextComparer : IEqualityComparer<JsonNode?>
{
    public static readonly JsonNodeTextComparer Instance = new();

    public bool Equals(JsonNode? x, JsonNode? y) => string.Equals(x?.ToJsonString(), y?.ToJsonString(), StringComparison.Ordinal);

    public int GetHashCode(JsonNode? obj) => obj?.ToJsonString().GetHashCode(StringComparison.Ordinal) ?? 0;
}
