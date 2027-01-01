using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>
/// Serveur FOG en mémoire pour les pages : fiches gardées par classe, listes, écritures, associations, tâches et compte web, avec
/// la forme des réponses relevée sur FOG 1.8.1.
/// </summary>
public sealed class FakeFogSite : HttpMessageHandler
{
    public const string Url = "https://fog.exemple.fr/fog";
    public const string Token = "fog_jeton-de-test";
    public const string WebPassword = "mot-de-passe-web";
    private const string Csrf = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string Api = "/fog/api/v1/";

    private readonly Lock _lock = new();
    private readonly Dictionary<string, List<JsonObject>> _classes = new(StringComparer.Ordinal);
    private int _nextId = 1000;

    public FakeFogSite()
    {
        Add("storagegroup", new JsonObject { ["name"] = "default" }, 1);
        Add("storagenode", new JsonObject { ["name"] = "DefaultMember", ["ip"] = "192.168.1.20", ["online"] = true, ["storagegroupID"] = 1, ["path"] = "/images" }, 1);
        foreach (var (id, name) in new[] { (9, "Windows 10"), (10, "Windows 11"), (11, "Windows Server"), (4, "Windows Other"), (50, "Linux") })
        {
            Add("os", new JsonObject { ["name"] = name }, id);
        }

        foreach (var (id, name) in new[] { (1, "Single Disk - Resizable"), (2, "Multiple Partition Image - Single Disk (Not Resizable)"), (4, "Raw Image") })
        {
            Add("imagetype", new JsonObject { ["name"] = name }, id);
        }

        Add("imagepartitiontype", new JsonObject { ["name"] = "Everything" }, 1);
        foreach (var (id, name) in new[] { (1, "Deploy"), (2, "Capture"), (4, "Memtest86+"), (8, "Multi-Cast"), (10, "Hardware Inventory"), (11, "Password Reset"), (12, "All Snapins"), (14, "Wake-Up"), (33, "Example Task") })
        {
            Add("tasktype", new JsonObject { ["name"] = name }, id);
        }

        foreach (var (name, value) in new[] { ("SCHEDULERGLOBALENABLED", "1"), ("MULTICASTGLOBALENABLED", "1"), ("SYNCREPLICATORGLOBALENABLED", "1"), ("PINGHOSTGLOBALENABLED", "0"), ("FOG_PXE_MENU_TIMEOUT", "3") })
        {
            Add("setting", new JsonObject { ["name"] = name, ["value"] = value });
        }

        Add("pxemenuoptions", new JsonObject { ["name"] = "fog.local", ["description"] = "Boot from hard disk", ["default"] = true, ["regMenu"] = 2, ["order"] = 1, ["parent"] = 0 }, 1);
    }

    /// <summary>Requêtes d'écriture reçues : <c>POST image {…}</c>.</summary>
    public List<string> Writes { get; } = [];

    /// <summary>Routes lues.</summary>
    public List<string> Reads { get; } = [];

    /// <summary>Réponse ou panne à la place du serveur ; null = réponse normale.</summary>
    public Func<HttpMethod, string, HttpResponseMessage?>? Intercept { get; set; }

    /// <summary>Attend avant de répondre, pour observer une opération en cours.</summary>
    public Func<string, CancellationToken, Task>? Delay { get; set; }

    public IReadOnlyList<JsonObject> All(string fogClass)
    {
        lock (_lock)
        {
            return _classes.TryGetValue(fogClass, out var items) ? [.. items] : [];
        }
    }

    public JsonObject Named(string fogClass, string name) => All(fogClass).Single(i => i["name"]?.ToString() == name);

    public int Add(string fogClass, JsonObject value, int? id = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (_lock)
        {
            var number = id ?? ++_nextId;
            value["id"] = number;
            if (!_classes.TryGetValue(fogClass, out var items))
            {
                _classes[fogClass] = items = [];
            }

            items.Add(value);
            return number;
        }
    }

    public int AddImage(string name) => Add("image", new JsonObject { ["name"] = name, ["path"] = name, ["isEnabled"] = true, ["osID"] = 10 });

    public int AddGroup(string name) => Add("group", new JsonObject { ["name"] = name });

    public int AddSnapin(string name) => Add("snapin", new JsonObject { ["name"] = name });

    /// <summary>Poste inscrit, avec son inventaire et ses groupes.</summary>
    public int AddHost(string name, string mac, string? model = null, int? image = null, params int[] groups)
    {
        var id = Add("host", new JsonObject { ["name"] = name, ["imageID"] = image ?? 0, ["useAD"] = "0", ["pending"] = false });
        Add("macaddressassociation", new JsonObject { ["hostID"] = id, ["mac"] = mac, ["primary"] = true });
        if (model is not null)
        {
            Add("inventory", new JsonObject { ["hostID"] = id, ["sysproduct"] = model });
        }

        foreach (var group in groups)
        {
            Add("groupassociation", new JsonObject { ["groupID"] = group, ["hostID"] = id });
        }

        return id;
    }

    /// <summary>Tâche en cours.</summary>
    public int AddTask(int host, int type, int state = 3, string? percent = null, string? remaining = null)
    {
        var target = All("host").First(h => Id(h) == host);
        var image = All("image").FirstOrDefault(i => Id(i) == Number(target["imageID"]));
        return Add("task", new JsonObject
        {
            ["name"] = "Tâche",
            ["hostID"] = host,
            ["imageID"] = Number(target["imageID"]),
            ["typeID"] = type,
            ["stateID"] = state,
            ["percent"] = percent,
            ["pct"] = 0,
            ["timeRemaining"] = remaining,
            ["createdTime"] = "2026-12-22 08:15:00",
            ["hostLink"] = $"<a href=\"../management/index.php?node=host\">({host}) - {target["name"]}</a>",
            ["imageLink"] = image is null ? null : $"<a href=\"../management/index.php?node=image\">({Id(image)}) - {image["name"]}</a>",
        });
    }

    public static HttpResponseMessage Problem(HttpStatusCode status, string code, string title) => new(status)
    {
        Content = new StringContent($$"""{"title":"{{title}}","status":{{(int)status}},"code":"{{code}}","detail":"{{title}}"}""", Encoding.UTF8, "application/problem+json"),
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var uri = request.RequestUri!;
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        var isApi = path.StartsWith(Api, StringComparison.Ordinal);
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1]) : string.Empty);
        var route = isApi ? path[Api.Length..] : path == "/fog/management/index.php" ? "web:" + query.GetValueOrDefault("node") + "/" + query.GetValueOrDefault("sub") : path;
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        if (Delay is not null)
        {
            await Delay(route, cancellationToken);
        }

        lock (_lock)
        {
            if (request.Method == HttpMethod.Get)
            {
                Reads.Add(route);
            }
            else if (route != "web:home/login")
            {
                Writes.Add($"{request.Method} {route} {body}".TrimEnd());
            }

            if (Intercept?.Invoke(request.Method, route) is { } answer)
            {
                return answer;
            }

            if (!isApi)
            {
                return Web(request, route, body);
            }

            return route != "system/info" && request.Headers.Authorization?.Parameter != Token
                ? Problem(HttpStatusCode.Unauthorized, "auth.invalid", "Unauthorized")
                : Respond(request.Method, route, query, body);
        }
    }

    private static HttpResponseMessage Web(HttpRequestMessage request, string route, string body)
    {
        switch (route)
        {
            case "web:/":
                var page = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"<meta name=\"csrf-token\" content=\"{Csrf}\">") };
                page.Headers.TryAddWithoutValidation("Set-Cookie", "PHPSESSID=session-1; path=/; HttpOnly");
                return page;
            case "web:home/login":
                return body.Contains("upass=" + WebPassword, StringComparison.Ordinal)
                    ? new HttpResponseMessage(HttpStatusCode.Accepted)
                    : new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("""{"error":"Invalid Login"}""") };
            case "web:home/diskusage":
                return Json(new JsonObject { ["_labels"] = new JsonArray("Free", "Used"), ["free"] = 440_000_000_000, ["used"] = 560_000_000_000 });
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private HttpResponseMessage Respond(HttpMethod method, string route, Dictionary<string, string> query, string body)
    {
        switch (route)
        {
            case "system/info":
                return Json(new JsonObject { ["version"] = "1.8.1" });
            case "whoami":
                return Json(new JsonObject { ["NET_hostname"] = "fog" });
            case "task/current":
                return List(All("task").Where(t => Number(t["stateID"]) is >= 1 and <= 3));
            case "multicastsession/current":
                return List(All("multicastsession"));
            case "scheduledtask/current":
                return List(All("scheduledtask"));
        }

        var parts = route.Split('/');
        var fogClass = parts[0];
        if (parts is [_, "join"])
        {
            return Join(fogClass, JsonNode.Parse(body)!.AsObject());
        }

        if (parts.Length == 1)
        {
            if (method == HttpMethod.Post)
            {
                var created = JsonNode.Parse(body)!.AsObject();
                if (All(fogClass).Any(i => i["name"] is { } name && name.ToString() == created["name"]?.ToString()))
                {
                    return Problem(HttpStatusCode.Conflict, "resource.conflict", "Name already exists");
                }

                Add(fogClass, created);
                Created(fogClass, created);
                return Json(created, HttpStatusCode.Created);
            }

            var rows = All(fogClass).AsEnumerable();
            foreach (var condition in query.GetValueOrDefault("filter", string.Empty).Split('&', StringSplitOptions.RemoveEmptyEntries).Select(c => c.Split('=', 2)))
            {
                // Une virgule sépare les valeurs admises.
                rows = rows.Where(r => condition[1].Split(',').Contains(r[condition[0]]?.ToString(), StringComparer.OrdinalIgnoreCase));
            }

            return List(rows.Select(r => Row(fogClass, r)));
        }

        var item = All(fogClass).FirstOrDefault(i => Id(i) == int.Parse(parts[1], CultureInfo.InvariantCulture));
        if (item is null)
        {
            return Problem(HttpStatusCode.NotFound, "resource.not_found", "Not Found");
        }

        if (parts is [_, _, "cancel"])
        {
            _classes[fogClass].Remove(item);
            return Json(new JsonObject());
        }

        if (parts is [_, _, "task"])
        {
            var hosts = fogClass == "host" ? [Id(item)] : Members(Id(item)).Select(Id).ToList();
            var type = Number(JsonNode.Parse(body)!["taskTypeID"]) ?? 0;
            if (type == FogTaskTypes.WakeUp)
            {
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            var tasks = hosts.Select(h => (JsonNode)new JsonObject { ["id"] = AddTask(h, type, 1) }).ToArray();
            return Json(new JsonObject { ["tasks"] = new JsonArray(tasks) }, HttpStatusCode.Created);
        }

        if (method == HttpMethod.Put)
        {
            foreach (var (name, value) in JsonNode.Parse(body)!.AsObject())
            {
                item[name] = value?.DeepClone();
            }

            return Json(item);
        }

        if (method == HttpMethod.Delete)
        {
            _classes[fogClass].Remove(item);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        var single = (JsonObject)item.DeepClone();
        if (fogClass == "host")
        {
            single["macs"] = new JsonArray(Macs(Id(item)).Select(m => (JsonNode)m).ToArray());
        }

        return Json(single);
    }

    private void Created(string fogClass, JsonObject item)
    {
        if (fogClass != "host")
        {
            return;
        }

        var first = true;
        foreach (var mac in item["macs"]?.AsArray() ?? [])
        {
            Add("macaddressassociation", new JsonObject { ["hostID"] = Id(item), ["mac"] = mac!.ToString(), ["primary"] = first });
            first = false;
        }

        foreach (var group in item["groups"]?.AsArray() ?? [])
        {
            Add("groupassociation", new JsonObject { ["groupID"] = Number(group), ["hostID"] = Id(item) });
        }

        item.Remove("macs");
        item.Remove("groups");
    }

    private HttpResponseMessage Join(string fogClass, JsonObject body)
    {
        foreach (var id in body["ids"]!.AsArray().Select(i => Number(i)!.Value))
        {
            foreach (var host in body["hosts"]?.AsArray() ?? [])
            {
                Add("groupassociation", new JsonObject { ["groupID"] = id, ["hostID"] = Number(host) });
            }

            if (fogClass == "host")
            {
                foreach (var snapin in body["snapins"]?.AsArray() ?? [])
                {
                    Add("snapinassociation", new JsonObject { ["hostID"] = id, ["snapinID"] = Number(snapin) });
                }
            }
        }

        return new HttpResponseMessage(HttpStatusCode.Accepted);
    }

    private JsonObject Row(string fogClass, JsonObject item)
    {
        var row = (JsonObject)item.DeepClone();
        if (fogClass == "host")
        {
            var groups = All("groupassociation").Where(a => Number(a["hostID"]) == Id(item)).Select(a => Number(a["groupID"])).ToHashSet();
            row["groups"] = string.Join(", ", All("group").Where(g => groups.Contains(Id(g))).Select(g => g["name"]!.ToString()));
            row["imagename"] = All("image").FirstOrDefault(i => Id(i) == Number(item["imageID"]))?["name"]?.ToString();
            row["primac"] = Macs(Id(item)).FirstOrDefault();
            foreach (var name in new[] { "useAD", "ADDomain", "ADOU", "ADUser" })
            {
                row.Remove(name);
            }
        }
        else if (fogClass == "group")
        {
            row["members"] = Members(Id(item)).Count();
        }

        return row;
    }

    private IEnumerable<string> Macs(int host) => All("macaddressassociation").Where(m => Number(m["hostID"]) == host).Select(m => m["mac"]!.ToString());

    private IEnumerable<JsonObject> Members(int group)
    {
        var ids = All("groupassociation").Where(a => Number(a["groupID"]) == group).Select(a => Number(a["hostID"])).ToHashSet();
        return All("host").Where(h => ids.Contains(Id(h)));
    }

    private static int Id(JsonObject item) => Number(item["id"]) ?? 0;

    private static int? Number(JsonNode? node) => int.TryParse(node?.ToString(), CultureInfo.InvariantCulture, out var number) ? number : null;

    private static HttpResponseMessage List(IEnumerable<JsonObject> rows)
    {
        var data = new JsonArray(rows.Select(r => r.DeepClone()).ToArray());
        return Json(new JsonObject { ["data"] = data, ["page"] = new JsonObject { ["start"] = 0, ["returned"] = data.Count }, ["links"] = new JsonObject { ["next"] = null } });
    }

    private static HttpResponseMessage Json(JsonObject json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };
}

/// <summary>Ouvre les connexions vers un <see cref="FakeFogSite"/>.</summary>
public sealed class FakeFogConnector(FakeFogSite site) : FogConnector
{
    /// <summary>Panne à la connexion ; null = aucune.</summary>
    public Exception? Failure { get; set; }

    public override Task<FogApiClient> ConnectAsync(FogApiClientOptions options, CancellationToken cancellationToken) =>
        Failure is null ? Task.FromResult(new FogApiClient(options with { MaxRetries = 0 }, site, disposeHandler: false)) : Task.FromException<FogApiClient>(Failure);

    public override Task<FogWebSession?> SignInAsync(FogPublishOptions publish, FogApiClientOptions options, CancellationToken cancellationToken) =>
        FogWebSession.FromPresetAsync(publish, options, site, cancellationToken);
}

/// <summary>Lectures sur le serveur et sur cet ordinateur, données par le test.</summary>
public sealed class FakeFogAccess(IProcessRunner processes, IHostEnvironment host) : FogSystemAccess(processes, host)
{
    public const string Fingerprint = "3f7a0c5d1e2b4896a7c0d1e2f3a4b5c6d7e8f90112233445566778899aabbccd";
    public const string SshKey = "SHA256:n4bQgYhMfWWaL+qgxVrQFaO/TxsrC4Is0V1sFbDwCgg";

    public IReadOnlyList<string> Switches { get; set; } = ["Commutateur par défaut", "Réseau de l'atelier"];

    public string? Model { get; set; } = "Latitude 5450";

    public Exception? Failure { get; set; }

    public override Task<FogPublishedAuthority> ReadAuthorityAsync(FogServerAddress server, CancellationToken cancellationToken) =>
        Answer(new FogPublishedAuthority(Fingerprint, "FOG Server CA", new DateTime(2036, 5, 4, 0, 0, 0, DateTimeKind.Utc)));

    public override Task<string> ReadSshKeyAsync(string server, int port, CancellationToken cancellationToken) => Answer(SshKey);

    public override Task<IReadOnlyList<string>> ReadSwitchesAsync(CancellationToken cancellationToken) => Answer(Switches);

    public override Task<string?> ReadComputerModelAsync(CancellationToken cancellationToken) => Answer(Model);

    private Task<T> Answer<T>(T value) => Failure is null ? Task.FromResult(value) : Task.FromException<T>(Failure);
}

/// <summary>Chiffrement de test : le secret n'est pas lisible dans le preset.</summary>
public sealed class FakeSecretProtector : ISecretProtector
{
    public string Id => "test";

    public bool IsAvailable => true;

    public string Protect(string plainText) => Convert.ToHexString(Encoding.UTF8.GetBytes(plainText));

    public string Unprotect(string payload) => Encoding.UTF8.GetString(Convert.FromHexString(payload));
}
