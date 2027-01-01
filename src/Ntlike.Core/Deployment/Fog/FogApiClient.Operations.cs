using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Droit sur une classe d'objets de FOG.</summary>
public enum FogRight
{
    Create,
    Edit,

    /// <summary>Démarrer une tâche (hôtes et groupes).</summary>
    Task,

    /// <summary>Installer ou activer une extension, droit que FOG distingue de sa modification.</summary>
    Install,
}

/// <content>Accès génériques, groupes, snapins, réglages, profils d'inscription, tâches planifiées, historique.</content>
public sealed partial class FogApiClient
{
    // ----- Accès génériques -----

    /// <summary>Objet d'une classe de l'API (<see cref="FogClasses"/>) par identifiant ; null s'il est absent.</summary>
    public Task<T?> GetAsync<T>(string fogClass, int id, CancellationToken cancellationToken = default)
        where T : class =>
        GetOrNullAsync<T>(Route(fogClass, id), cancellationToken);

    /// <summary>Objet d'une classe de l'API, tel que FOG le renvoie ; null s'il est absent.</summary>
    public async Task<JsonElement?> GetAsync(string fogClass, int id, CancellationToken cancellationToken = default)
    {
        using var document = await GetOrNullAsync<JsonDocument>(Route(fogClass, id), cancellationToken).ConfigureAwait(false);
        return document?.RootElement.Clone();
    }

    /// <summary>Une page d'une classe de l'API selon les critères donnés.</summary>
    public Task<FogPage<T>> ListAsync<T>(string fogClass, FogQuery? query = null, CancellationToken cancellationToken = default) =>
        ListRouteAsync<T>(Route(fogClass), query, cancellationToken);

    /// <summary>Tous les objets d'une classe de l'API qui répondent aux critères, toutes pages réunies.</summary>
    public async Task<IReadOnlyList<T>> ListAllAsync<T>(string fogClass, FogQuery? query = null, CancellationToken cancellationToken = default) =>
        await ListAllRouteAsync<T>(Route(fogClass), query, cancellationToken).ConfigureAwait(false);

    /// <summary>Objets dont un texte contient <paramref name="term"/>.</summary>
    public Task<FogPage<T>> SearchAsync<T>(string fogClass, string term, CancellationToken cancellationToken = default)
        where T : FogEntity =>
        SearchAsync<T>(Route(fogClass), term, Texts, cancellationToken);

    /// <summary>Crée un objet ; les propriétés nulles ne sont pas envoyées.</summary>
    public Task<T> CreateAsync<T>(string fogClass, T value, CancellationToken cancellationToken = default)
        where T : FogEntity =>
        PostJsonAsync<T>(Route(fogClass), WriteBody(value), cancellationToken);

    /// <summary>Modifie un objet ; les propriétés nulles ne sont pas envoyées.</summary>
    public Task<T> UpdateAsync<T>(string fogClass, int id, T changes, CancellationToken cancellationToken = default)
        where T : FogEntity =>
        SendJsonAsync<T>(HttpMethod.Put, Route(fogClass, id), WriteBody(changes), cancellationToken);

    /// <summary>Supprime un objet.</summary>
    public Task DeleteAsync(string fogClass, int id, CancellationToken cancellationToken = default) =>
        DeleteRouteAsync(Route(fogClass, id), cancellationToken);

    /// <summary>
    /// Requête libre sur l'API de FOG : <c>{méthode} /{classe}[/{id}[/{action}]]</c>. Renvoie la réponse JSON, ou null si le
    /// serveur répond sans contenu.
    /// </summary>
    public async Task<JsonElement?> SendAsync(
        HttpMethod method,
        string fogClass,
        int? id = null,
        JsonNode? body = null,
        string? action = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(method);
        var route = id is { } number ? Route(fogClass, number) : Route(fogClass);
        if (!string.IsNullOrWhiteSpace(action))
        {
            route += "/" + Route(action);
        }

        using var response = await SendAsync(
            () =>
            {
                var request = NewRequest(method, route);
                if (body is not null)
                {
                    request.Content = JsonContent(body);
                }

                if (method == HttpMethod.Post)
                {
                    AddIdempotencyKey(request);
                }

                return request;
            },
            authenticate: true,
            cancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new FogApiException(response.StatusCode, null, "Réponse illisible", "La réponse du serveur FOG n'est pas du JSON.", innerException: ex);
        }
    }

    /// <summary>
    /// Ajoute des associations ou modifie des champs de plusieurs objets en une requête (<c>PUT /{classe}/join</c>). Rien n'est
    /// retiré : <c>{"snapins":[3]}</c> complète les snapins existants.
    /// </summary>
    public async Task JoinAsync(string fogClass, IReadOnlyCollection<int> ids, JsonObject changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(changes);
        if (ids.Count == 0)
        {
            return;
        }

        var body = (JsonObject)changes.DeepClone();
        body["ids"] = new JsonArray(ids.Distinct().Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());
        await SendAsync(HttpMethod.Put, fogClass + "/join", body: body, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Le compte de l'API a-t-il ce droit sur cette classe ? FOG contrôle le droit avant de lire la requête : un corps qui n'est pas un objet, ou un
    /// numéro que rien ne porte, est donc toujours refusé ensuite et rien n'est écrit.
    /// </summary>
    public async Task<bool> HasRightAsync(string fogClass, FogRight right, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fogClass);
        try
        {
            await (right switch
            {
                FogRight.Create => SendAsync(HttpMethod.Post, fogClass, body: new JsonArray(), cancellationToken: cancellationToken),
                FogRight.Edit => SendAsync(HttpMethod.Put, fogClass + "/join", body: new JsonArray(), cancellationToken: cancellationToken),
                FogRight.Install => SendAsync(HttpMethod.Post, fogClass, int.MaxValue, new JsonArray(), "install", cancellationToken),
                _ => SendAsync(HttpMethod.Post, fogClass, int.MaxValue, new JsonArray(), "task", cancellationToken),
            }).ConfigureAwait(false);
            return true;
        }
        catch (FogApiException ex) when (!ex.IsUnauthorized && !ex.IsRetryable)
        {
            return !ex.IsForbidden;
        }
    }

    // ----- Groupes -----

    /// <summary>Crée un groupe.</summary>
    public Task<FogGroup> CreateGroupAsync(FogGroupDefinition definition, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Name);
        return PostJsonAsync<FogGroup>("group", definition.ToJson(), cancellationToken);
    }

    /// <summary>Modifie un groupe ; une image est donnée à tous ses hôtes.</summary>
    public Task<FogGroup> UpdateGroupAsync(int id, FogGroupDefinition changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return SendJsonAsync<FogGroup>(HttpMethod.Put, "group/" + Id(id), changes.ToJson(), cancellationToken);
    }

    /// <summary>Supprime un groupe ; ses hôtes restent.</summary>
    public Task DeleteGroupAsync(int id, CancellationToken cancellationToken = default) => DeleteRouteAsync("group/" + Id(id), cancellationToken);

    /// <summary>Identifiants des hôtes d'un groupe.</summary>
    public async Task<IReadOnlyList<int>> ListGroupHostIdsAsync(int groupId, CancellationToken cancellationToken = default)
    {
        var rows = await ListAllRouteAsync<FogGroupMembership>(FogClasses.GroupAssociation, new FogQuery().Where("groupID", Id(groupId)), cancellationToken).ConfigureAwait(false);
        return rows.Where(r => r.GroupId == groupId && r.HostId is > 0).Select(r => r.HostId!.Value).Distinct().ToList();
    }

    /// <summary>Ajoute des hôtes à un groupe.</summary>
    public Task AddHostsToGroupAsync(int groupId, IReadOnlyCollection<int> hostIds, CancellationToken cancellationToken = default) =>
        JoinAsync(FogClasses.Group, [groupId], Ids("hosts", hostIds), cancellationToken);

    /// <summary>Retire des hôtes d'un groupe.</summary>
    public async Task RemoveHostsFromGroupAsync(int groupId, IReadOnlyCollection<int> hostIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hostIds);
        var rows = await ListAllRouteAsync<FogGroupMembership>(FogClasses.GroupAssociation, new FogQuery().Where("groupID", Id(groupId)), cancellationToken).ConfigureAwait(false);
        foreach (var row in rows.Where(r => r is { Id: > 0, HostId: { } host } && r.GroupId == groupId && hostIds.Contains(host)))
        {
            await DeleteRouteAsync(FogClasses.GroupAssociation + "/" + Id(row.Id!.Value), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Associe des snapins à un groupe, en plus de ceux qu'il a.</summary>
    public Task AddSnapinsToGroupAsync(int groupId, IReadOnlyCollection<int> snapinIds, CancellationToken cancellationToken = default) =>
        JoinAsync(FogClasses.Group, [groupId], Ids("snapins", snapinIds), cancellationToken);

    /// <summary>Associe des snapins à des hôtes, en plus de ceux qu'ils ont.</summary>
    public Task AddSnapinsToHostsAsync(IReadOnlyCollection<int> hostIds, IReadOnlyCollection<int> snapinIds, CancellationToken cancellationToken = default) =>
        JoinAsync(FogClasses.Host, hostIds, Ids("snapins", snapinIds), cancellationToken);

    // ----- Snapins -----

    /// <summary>Snapin par identifiant ; null si absent.</summary>
    public Task<FogSnapin?> GetSnapinAsync(int id, CancellationToken cancellationToken = default) =>
        GetOrNullAsync<FogSnapin>("snapin/" + Id(id), cancellationToken);

    /// <summary>Modifie un snapin.</summary>
    public Task<FogSnapin> UpdateSnapinAsync(int id, FogSnapinUpdate changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return SendJsonAsync<FogSnapin>(HttpMethod.Put, "snapin/" + Id(id), changes.ToJson(), cancellationToken);
    }

    /// <summary>Supprime un snapin (son fichier aussi, selon le réglage du serveur).</summary>
    public Task DeleteSnapinAsync(int id, CancellationToken cancellationToken = default) => DeleteRouteAsync("snapin/" + Id(id), cancellationToken);

    /// <summary>
    /// Envoie un fichier de snapin vers un groupe de stockage (<c>POST storagegroup/{id}/uploadsnapinfiles</c>), sans créer de
    /// snapin. FOG refuse (409) un nom déjà employé par un snapin.
    /// </summary>
    public async Task UploadSnapinFileAsync(int storageGroupId, Stream content, string fileName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        CheckSnapinFileName(fileName);
        var start = content.CanSeek ? content.Position : 0;
        var attempts = 0;
        using var response = await SendAsync(
            () =>
            {
                Rewind(content, start, attempts++);
                var form = new MultipartFormDataContent { FilePart("snapinfiles[]", fileName, content) };
                var request = NewRequest(HttpMethod.Post, $"storagegroup/{Id(storageGroupId)}/uploadsnapinfiles");
                request.Content = form;
                AddIdempotencyKey(request);
                return request;
            },
            authenticate: true,
            cancellationToken,
            content.CanSeek ? content.Length - start : 0).ConfigureAwait(false);
    }

    // ----- Réglages -----

    /// <summary>Tous les réglages du serveur, par nom.</summary>
    public async Task<IReadOnlyDictionary<string, FogSetting>> ListSettingsAsync(CancellationToken cancellationToken = default)
    {
        var settings = await ListAllRouteAsync<FogSetting>(FogClasses.Setting, new FogQuery { Length = 1000 }, cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<string, FogSetting>(StringComparer.OrdinalIgnoreCase);
        foreach (var setting in settings.Where(s => !string.IsNullOrEmpty(s.Name)))
        {
            result[setting.Name!] = setting;
        }

        return result;
    }

    /// <summary>Écrit un réglage. FOG n'en vérifie pas la valeur.</summary>
    public Task UpdateSettingAsync(int id, string value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        return SendAsync(HttpMethod.Put, FogClasses.Setting, id, new JsonObject { ["value"] = value }, cancellationToken: cancellationToken);
    }

    // ----- Profils d'inscription -----

    /// <summary>Profils d'inscription.</summary>
    public Task<IReadOnlyList<FogRegistrationProfile>> ListRegistrationProfilesAsync(CancellationToken cancellationToken = default) =>
        ListAllAsync<FogRegistrationProfile>(FogClasses.RegistrationProfile, null, cancellationToken);

    // ----- Tâches -----

    /// <summary>
    /// Lance une tâche pour un hôte ou un groupe, maintenant ou selon <paramref name="schedule"/>, après vérification des
    /// conditions préalables. FOG n'accepte une image de tâche que pour un groupe : celle qui est choisie pour un hôte devient
    /// d'abord la sienne.
    /// </summary>
    /// <exception cref="FogPreconditionException">Condition non remplie ; rien n'est créé.</exception>
    public async Task<FogTaskLaunch> LaunchTaskAsync(
        FogTaskTarget target,
        FogTaskOptions options,
        FogTaskSchedule? schedule = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ThrowIfInvalid(options.Validate(target));
        var image = UsesImage(options.TaskTypeId) ? options.ImageId : null;
        if (image is { } wanted)
        {
            await EnsureImageUsableAsync(wanted, options.TaskTypeId, cancellationToken).ConfigureAwait(false);
        }

        if (!target.IsGroup && image is { } hostImage)
        {
            await SetHostImageAsync(target.Id, hostImage, planned: schedule is not null, cancellationToken).ConfigureAwait(false);
        }
        else if (target.IsGroup || schedule is not null)
        {
            await EnsureTargetExistsAsync(target, cancellationToken).ConfigureAwait(false);
        }
        else if (options.TaskTypeId != FogTaskTypes.WakeUp)
        {
            await EnsureHostTaskPreconditionsAsync(target.Id, options.TaskTypeId, cancellationToken).ConfigureAwait(false);
        }

        if (schedule is not null)
        {
            using var response = await PostResponseAsync(FogClasses.ScheduledTask, options.ToScheduledJson(target, schedule), cancellationToken).ConfigureAwait(false);
            var planned = await ReadTaskResponseAsync<FogScheduledTask>(response, cancellationToken).ConfigureAwait(false);
            // Certaines versions ne renvoient que l'identifiant. Vérifier les autres champs quand ils sont présents.
            if (planned.Id is not > 0 || planned.IsActive == false ||
                (planned.TargetId is { } id && id != target.Id) ||
                (planned.IsGroupTask is { } group && group != target.IsGroup) ||
                (planned.TaskTypeId is { } type && type != options.TaskTypeId) ||
                (options.ImageId is { } requested && planned.ImageId is { } actual && requested != actual))
            {
                throw UnconfirmedTask(response);
            }

            return new FogTaskLaunch([], planned.Id);
        }

        var resource = target.IsGroup ? FogClasses.Group : FogClasses.Host;
        if (options.TaskTypeId == FogTaskTypes.WakeUp)
        {
            // Un réveil immédiat ne crée aucune tâche.
            await SendAsync(HttpMethod.Post, resource, target.Id, options.ToJson(target), "task", cancellationToken).ConfigureAwait(false);
            return new FogTaskLaunch([], null);
        }

        var ids = await CreateTasksAsync(Route(resource, target.Id) + "/task", options.ToJson(target), cancellationToken).ConfigureAwait(false);
        if (!target.IsGroup && image is { } expected)
        {
            foreach (var id in ids)
            {
                await EnsureTaskImageAsync(id, expected, cancellationToken).ConfigureAwait(false);
            }
        }

        return new FogTaskLaunch(ids, null);
    }

    /// <summary>Donne l'image à l'hôte s'il en a une autre. Comme FOG, refuse de la changer pendant une tâche.</summary>
    private async Task SetHostImageAsync(int hostId, int imageId, bool planned, CancellationToken cancellationToken)
    {
        var host = await RequireHostAsync(hostId, cancellationToken).ConfigureAwait(false);
        var changes = host.ImageId != imageId;
        if (changes || !planned)
        {
            await EnsureNoActiveTaskAsync(host, hostId, cancellationToken).ConfigureAwait(false);
        }

        if (!changes)
        {
            return;
        }

        var saved = await UpdateHostAsync(hostId, new FogHostUpdate { ImageId = imageId }, cancellationToken).ConfigureAwait(false);
        if (saved.Id != hostId || saved.ImageId != imageId)
        {
            throw new FogApiException(HttpStatusCode.OK, null, "Réponse inattendue",
                $"FOG n'a pas confirmé l'image n° {imageId} de l'hôte « {host.Name} ». Aucune tâche n'est créée.");
        }
    }

    /// <summary>Annule la tâche si FOG lui a donné une autre image, par exemple après un changement simultané de l'hôte.</summary>
    private async Task EnsureTaskImageAsync(int taskId, int imageId, CancellationToken cancellationToken)
    {
        FogTask? task;
        try
        {
            task = await GetTaskAsync(taskId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FogApiException or FogConnectionException)
        {
            Warn($"L'image de la tâche n° {taskId} n'a pas pu être relue : {ex.Message}");
            return;
        }

        if (task?.ImageId is not { } actual || actual == imageId)
        {
            return;
        }

        var end = "Elle est annulée.";
        try
        {
            await CancelTaskAsync(taskId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FogApiException or FogConnectionException)
        {
            end = "Annulez-la dans FOG : " + ex.Message;
        }

        throw new FogApiException(HttpStatusCode.OK, null, "Image inattendue", $"La tâche n° {taskId} emploie l'image n° {actual} au lieu de la n° {imageId}. {end}");
    }

    private async Task<IReadOnlyList<int>> CreateTasksAsync(string route, JsonNode body, CancellationToken cancellationToken)
    {
        using var response = await PostResponseAsync(route, body, cancellationToken).ConfigureAwait(false);
        var created = await ReadTaskResponseAsync<FogTaskCreation>(response, cancellationToken).ConfigureAwait(false);
        if (created.Tasks is not { Count: > 0 } tasks)
        {
            throw UnconfirmedTask(response);
        }

        var ids = new List<int>(tasks.Count);
        var seen = new HashSet<int>();
        foreach (var task in tasks)
        {
            if (task?.Id is not int id || id <= 0 || !seen.Add(id))
            {
                throw UnconfirmedTask(response);
            }

            ids.Add(id);
        }

        return ids;
    }

    private static async Task<T> ReadTaskResponseAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadJsonAsync<T>(response, cancellationToken).ConfigureAwait(false);
        }
        catch (FogApiException ex)
        {
            // Un corps vide ou illisible après le POST ne permet pas de savoir si le serveur a créé les tâches.
            throw UnconfirmedTask(response, ex);
        }
    }

    private static FogApiException UnconfirmedTask(HttpResponseMessage response, FogApiException? error = null) =>
        new(response.StatusCode, null, "Réponse inattendue",
            "FOG n'a pas confirmé la création de toutes les tâches demandées. Vérifiez les tâches actives ou planifiées avant de relancer.",
            innerException: error);

    /// <summary>Annule les tâches actives d'un hôte ou d'un groupe ; faux s'il n'y en avait pas.</summary>
    public Task<bool> CancelTasksAsync(FogTaskTarget target, CancellationToken cancellationToken = default) =>
        target.IsGroup ? CancelGroupTasksAsync(target.Id, cancellationToken) : CancelHostTaskAsync(target.Id, cancellationToken);

    /// <summary>Tâches planifiées en attente.</summary>
    public async Task<IReadOnlyList<FogScheduledTask>> ListScheduledTasksAsync(CancellationToken cancellationToken = default) =>
        await ListAllRouteAsync<FogScheduledTask>("scheduledtask/current", null, cancellationToken).ConfigureAwait(false);

    /// <summary>Annule une tâche planifiée ; faux si elle n'était plus en attente.</summary>
    public Task<bool> CancelScheduledTaskAsync(int id, CancellationToken cancellationToken = default) =>
        CancelAsync($"scheduledtask/{Id(id)}/cancel", cancellationToken);

    /// <summary>Sessions multicast en cours, avec leur progression.</summary>
    public async Task<IReadOnlyList<FogMulticastSession>> ListMulticastSessionsAsync(CancellationToken cancellationToken = default) =>
        await ListAllRouteAsync<FogMulticastSession>("multicastsession/current", null, cancellationToken).ConfigureAwait(false);

    /// <summary>Arrête une session multicast ; faux si elle était déjà finie.</summary>
    public Task<bool> CancelMulticastSessionAsync(int id, CancellationToken cancellationToken = default) =>
        CancelAsync($"multicastsession/{Id(id)}/cancel", cancellationToken);

    /// <summary>Derniers changements d'état des tâches, du plus récent au plus ancien.</summary>
    public async Task<IReadOnlyList<FogTaskLogEntry>> ListTaskHistoryAsync(int count = 100, CancellationToken cancellationToken = default) =>
        (await ListRouteAsync<FogTaskLogEntry>(FogClasses.TaskLog, Latest(count), cancellationToken).ConfigureAwait(false)).Data;

    /// <summary>Derniers événements du journal du serveur, du plus récent au plus ancien.</summary>
    public async Task<IReadOnlyList<FogHistoryEntry>> ListHistoryAsync(int count = 100, CancellationToken cancellationToken = default) =>
        (await ListRouteAsync<FogHistoryEntry>(FogClasses.History, Latest(count), cancellationToken).ConfigureAwait(false)).Data;

    // ----- Serveur -----

    /// <summary>Autorité de certification publiée par le serveur (sans identifiant).</summary>
    public async Task<FogPublishedAuthority> GetPublishedAuthorityAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, _options.Server.CaCertificateDerUri), authenticate: false, cancellationToken).ConfigureAwait(false);
        var content = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        X509Certificate2 certificate;
        try
        {
            certificate = FogCertificatePinning.LoadCertificate(content);
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            throw new FogCertificateException("Le fichier ca.cert.der publié par FOG n'est pas un certificat valide.", ex);
        }

        using (certificate)
        {
            return Describe(certificate);
        }
    }

    // ----- Aides -----

    private static FogPublishedAuthority Describe(X509Certificate2 certificate) => new(
        FogCertificatePinning.ComputeFingerprint(certificate),
        certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false),
        certificate.NotAfter.ToUniversalTime());

    private static FogQuery Latest(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        return new FogQuery { Length = count, Sort = "-id" };
    }

    private async Task EnsureTargetExistsAsync(FogTaskTarget target, CancellationToken cancellationToken)
    {
        if (!target.IsGroup)
        {
            await RequireHostAsync(target.Id, cancellationToken).ConfigureAwait(false);
            return;
        }

        var group = await GetGroupAsync(target.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new FogPreconditionException(FogPreconditionReason.GroupNotFound, $"Le groupe FOG n° {target.Id} est introuvable.");
        if (group.HostCount is 0)
        {
            throw new FogPreconditionException(FogPreconditionReason.GroupEmpty, $"Le groupe FOG « {group.Name} » ne contient aucun hôte.");
        }
    }

    /// <summary>Route d'une classe ou d'une action : lettres, chiffres, tirets et barres obliques, pour ne jamais sortir de l'API.</summary>
    private static string Route(string fogClass)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fogClass);
        var route = fogClass.Trim().Trim('/');
        return route.Length > 0 && route.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_') && !route.Contains("//", StringComparison.Ordinal)
            ? route
            : throw new ArgumentException($"Classe FOG invalide : « {fogClass} ».", nameof(fogClass));
    }

    private static string Route(string fogClass, int id) => Route(fogClass) + "/" + Id(id);

    private static JsonObject Ids(string name, IReadOnlyCollection<int> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return new JsonObject { [name] = new JsonArray(ids.Distinct().Select(i => (JsonNode?)JsonValue.Create(i)).ToArray()) };
    }

    /// <summary>Corps d'écriture d'une fiche, sans l'identifiant ni les liens HTML que FOG ajoute aux listes.</summary>
    private static JsonObject WriteBody(FogEntity value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var json = JsonSerializer.SerializeToNode(value, value.GetType(), FogJson.Options)!.AsObject();
        json.Remove("id");
        foreach (var name in json.Select(p => p.Key).Where(k => k.EndsWith("link", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            json.Remove(name);
        }

        return json;
    }

    private static IEnumerable<string?> Texts(FogEntity value) =>
        JsonSerializer.SerializeToElement(value, value.GetType(), FogJson.Options).EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.String && !p.Name.EndsWith("link", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Value.GetString());

    private static void CheckSnapinFileName(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (fileName.Any(c => c is < (char)0x20 or > (char)0x7E or '"' or '\\' or '/'))
        {
            throw new ArgumentException("Le nom du fichier du snapin doit être en ASCII imprimable, sans guillemet ni séparateur de dossier.", nameof(fileName));
        }
    }

    /// <summary>Replace le flux au début avant une nouvelle tentative.</summary>
    private static void Rewind(Stream content, long start, int attempt)
    {
        if (attempt == 0)
        {
            return;
        }

        if (!content.CanSeek)
        {
            throw new InvalidOperationException("Nouvelle tentative impossible : le flux du snapin ne peut pas être relu.");
        }

        content.Position = start;
    }

    /// <summary>Champ de formulaire ; nom entre guillemets, forme attendue par l'analyseur multipart de PHP.</summary>
    internal static StringContent TextPart(string name, string value)
    {
        var field = new StringContent(value, Encoding.UTF8);
        field.Headers.ContentType = null;
        field.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"" + name + "\"" };
        return field;
    }

    /// <summary>Fichier d'un formulaire, sans <c>filename*</c>. Le flux n'est pas fermé avec la requête.</summary>
    internal static StreamContent FilePart(string name, string fileName, Stream content)
    {
        var file = new StreamContent(new NonClosingStream(content));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        file.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"" + name + "\"", FileName = "\"" + fileName + "\"" };
        return file;
    }
}
