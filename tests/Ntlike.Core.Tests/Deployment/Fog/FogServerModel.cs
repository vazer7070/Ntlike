using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>
/// Serveur FOG en mémoire : les objets créés sont gardés, comme sur un vrai serveur, ce qui permet de publier deux fois de suite.
/// Il reproduit les comportements relevés sur FOG 1.8.1 (jonctions qui ne font qu'ajouter, image d'un groupe donnée à ses
/// hôtes, entrée de menu créée par un profil, image toujours mise d'abord dans le premier groupe de stockage, liste des hôtes sans réglages Active Directory).
/// </summary>
internal sealed class FogServerModel : HttpMessageHandler
{
    private const string Csrf = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly Dictionary<string, List<JsonObject>> _classes = new(StringComparer.Ordinal);
    private int _nextId = 100;

    public FogServerModel()
    {
        Add("storagegroup", new JsonObject { ["name"] = "default" }, id: 1);
        Add("storagenode", new JsonObject { ["name"] = "principal", ["isMaster"] = "1", ["isEnabled"] = "1", ["storagegroupID"] = 1 }, id: 1);
        foreach (var (name, value) in new[]
        {
            ("FOG_AD_DEFAULT_DOMAINNAME", ""), ("FOG_AD_DEFAULT_OU", ""), ("FOG_AD_DEFAULT_USER", ""), ("FOG_AD_DEFAULT_PASSWORD", ""),
            ("FOG_PXE_MENU_TIMEOUT", "3"), ("FOG_PXE_MENU_HIDDEN", "0"), ("FOG_PXE_HIDDENMENU_TIMEOUT", "3"), ("FOG_NO_MENU", ""),
            ("FOG_BOOT_EXIT_TYPE", "sanboot"), ("FOG_EFI_BOOT_EXIT_TYPE", "sanboot"), ("FOG_REGISTRATION_ENABLED", "1"),
            ("FOG_QUICKREG_AUTOPOP", "0"), ("FOG_QUICKREG_SYS_NAME", "PC-*"), ("FOG_QUICKREG_IMG_ID", ""), ("FOG_QUICKREG_IMG_WHEN_REG", "0"),
            ("FOG_QUICKREG_GROUP_ASSOC", ""), ("FOG_QUICKREG_PROD_KEY_BIOS", "0"), ("SCHEDULERGLOBALENABLED", "1"),
            ("FOG_PLUGINSYS_ENABLED", "0"), ("FOG_HOST_IDENTIFY_SMBIOS", "log"),
        })
        {
            Add("setting", new JsonObject { ["name"] = name, ["value"] = value });
        }

        Add("pxemenuoptions", new JsonObject { ["name"] = "fog.local", ["description"] = "Disque", ["default"] = true, ["parent"] = 0 }, id: 1);
    }

    /// <summary>Requêtes d'écriture reçues (<c>POST image</c>…), hors connexion.</summary>
    public List<string> Writes { get; } = [];

    /// <summary>Corps des requêtes d'écriture, dans le même ordre.</summary>
    public List<string> Bodies { get; } = [];

    /// <summary>Snapins de chaque groupe.</summary>
    public Dictionary<int, HashSet<int>> GroupSnapins { get; } = [];

    /// <summary>Groupes de chaque profil d'inscription.</summary>
    public Dictionary<int, HashSet<int>> ProfileGroups { get; } = [];

    /// <summary>Hôtes dont une tâche est en cours : FOG refuse alors de changer leur image, et celle de leurs groupes.</summary>
    public HashSet<int> Busy { get; } = [];

    /// <summary>Médias WinPE : nom, empreintes par champ.</summary>
    public Dictionary<int, (string Name, Dictionary<string, string> Files)> WinPE { get; } = [];

    /// <summary>Réponse à la place du serveur, pour simuler une panne ; null = réponse normale.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?>? Intercept { get; set; }

    /// <summary>Faux : les fichiers des extensions ont été effacés du serveur. FOG garde leur ligne, et refuse de les activer.</summary>
    public bool HasPluginFiles { get; set; } = true;

    /// <summary>Droits retirés au compte de l'API (<c>POST image</c>, <c>PUT host/join</c>…).</summary>
    public HashSet<string> Denied { get; } = [];

    /// <summary>Contrôles de droits reçus : FOG refuse un corps qui n'est pas un objet, une fois le droit vérifié.</summary>
    public List<string> Probes { get; } = [];

    public static FogApiClientOptions Options { get; } = new()
    {
        Server = FogServerAddress.Parse(FakeFogServer.ServerUrl),
        Credentials = new FogBearerTokenCredentials { Token = SecretValue.FromPlain("fog_" + new string('a', 128)) },
        MaxRetries = 0,
    };

    public FogApiClient Client() => new(Options, this, disposeHandler: false);

    public Task<FogWebSession> SignInAsync() => FogWebSession.SignInAsync(Options, "admin", SecretValue.FromPlain("mot-de-passe-web"), this);

    public IReadOnlyList<JsonObject> All(string fogClass) => _classes.TryGetValue(fogClass, out var items) ? items : [];

    public JsonObject Named(string fogClass, string name) => All(fogClass).Single(i => i["name"]?.ToString() == name);

    public string Setting(string name) => Named("setting", name)["value"]!.ToString();

    public int Add(string fogClass, JsonObject value, int? id = null)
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

    /// <summary>Hôte membre d'un groupe.</summary>
    public int AddHost(string name, int? groupId = null)
    {
        var id = Add("host", new JsonObject { ["name"] = name, ["imageID"] = 0, ["useAD"] = "0" });
        if (groupId is not null)
        {
            Add("groupassociation", new JsonObject { ["groupID"] = groupId, ["hostID"] = id });
        }

        return id;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Intercept?.Invoke(request) is { } answer)
        {
            return answer;
        }

        var uri = request.RequestUri!;
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1]) : string.Empty);
        var web = uri.AbsolutePath == "/fog/management/index.php";
        var parts = new Dictionary<string, (string? FileName, byte[] Content)>();
        if (request.Content is MultipartContent multipart)
        {
            foreach (var part in multipart)
            {
                var disposition = part.Headers.ContentDisposition!;
                parts[disposition.Name!.Trim('"')] = (disposition.FileName?.Trim('"'), await part.ReadAsByteArrayAsync(cancellationToken));
            }
        }

        var body = request.Content is null || parts.Count > 0 ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var route = web ? "web:" + query.GetValueOrDefault("node") + "/" + query.GetValueOrDefault("sub") : uri.AbsolutePath[FakeFogServer.ApiPrefix.Length..];
        if (!web && Denied.Contains(request.Method + " " + route))
        {
            return FakeFogServer.Problem(HttpStatusCode.Forbidden, "auth.forbidden", "Forbidden");
        }

        if (!web && body == "[]")
        {
            Probes.Add(request.Method + " " + route);
            return FakeFogServer.Problem(HttpStatusCode.BadRequest, "request.body_not_object", "Bad Request");
        }

        if (request.Method != HttpMethod.Get && route != "web:home/login")
        {
            Writes.Add(request.Method + " " + route);
            Bodies.Add(body.Length > 0 ? body : string.Join('&', parts.Select(p => p.Key + "=" + (p.Value.FileName ?? Encoding.UTF8.GetString(p.Value.Content)))));
        }

        return web ? Web(request, route, query, body, parts) : Api(request.Method, route, query, body, parts);
    }

    private HttpResponseMessage Api(HttpMethod method, string route, Dictionary<string, string> query, string body, Dictionary<string, (string? FileName, byte[] Content)> parts)
    {
        var segments = route.Split('/');
        var fogClass = segments[0];
        if (route is "system/info" or "whoami")
        {
            return Json(new JsonObject { ["version"] = "1.8.1" });
        }

        if (route == "snapin/createwithfile")
        {
            var (fileName, content) = parts["snapinfile"];
            var snapin = new JsonObject { ["hash"] = Convert.ToHexStringLower(SHA512.HashData(content)), ["size"] = content.Length, ["file"] = fileName, ["isEnabled"] = "0" };
            foreach (var (form, field) in new[]
            {
                ("snapin", "name"), ("description", "description"), ("rw", "runWith"), ("rwa", "runWithArgs"), ("packtype", "packtype"), ("timeout", "timeout"),
                ("isEnabled", "isEnabled"), ("os", "os"), ("returnCodes", "returnCodes"),
            })
            {
                if (parts.TryGetValue(form, out var value))
                {
                    snapin[field] = Encoding.UTF8.GetString(value.Content);
                }
            }

            var action = parts.TryGetValue("action", out var asked) ? Encoding.UTF8.GetString(asked.Content) : string.Empty;
            snapin["reboot"] = action == "reboot" ? "1" : "0";
            snapin["shutdown"] = action == "shutdown" ? "1" : "0";

            var id = Add("snapin", snapin);
            Add("snapingroupassociation", new JsonObject { ["snapinID"] = id, ["storagegroupID"] = 1, ["primary"] = true });
            return Json(snapin, HttpStatusCode.Created);
        }

        if (segments.Length == 3 && segments[2] == "uploadsnapinfiles")
        {
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (segments.Length == 3 && (fogClass, segments[2]) == ("plugin", "install"))
        {
            var plugin = All("plugin").Single(i => (int)i["id"]! == int.Parse(segments[1], CultureInfo.InvariantCulture));
            if (!HasPluginFiles)
            {
                return FakeFogServer.Problem(HttpStatusCode.BadRequest, "request.invalid", plugin["name"] + " has no code on disk");
            }

            (plugin["state"], plugin["installed"]) = ("1", "1");
            return Json(plugin);
        }

        if (segments.Length == 2 && segments[1] == "join")
        {
            return Join(fogClass, JsonNode.Parse(body)!.AsObject());
        }

        if (route == "task/current")
        {
            var tasks = new JsonArray([.. Busy.Select(h => (JsonNode)new JsonObject { ["id"] = 9000 + h, ["hostID"] = h, ["stateID"] = 3 })]);
            return Json(new JsonObject { ["data"] = tasks, ["page"] = new JsonObject { ["start"] = 0, ["returned"] = tasks.Count }, ["links"] = new JsonObject { ["next"] = null } });
        }

        if (segments.Length == 1)
        {
            if (method == HttpMethod.Post)
            {
                var created = JsonNode.Parse(body)!.AsObject();
                var id = Add(fogClass, created);
                Created(fogClass, id, created);
                return Json(created, HttpStatusCode.Created);
            }

            var rows = All(fogClass).AsEnumerable();
            foreach (var condition in query.GetValueOrDefault("filter", string.Empty).Split('&', StringSplitOptions.RemoveEmptyEntries).Select(c => c.Split('=', 2)))
            {
                // Une virgule sépare les valeurs admises.
                rows = rows.Where(r => condition[1].Split(',').Contains(r[condition[0]]?.ToString(), StringComparer.OrdinalIgnoreCase));
            }

            var data = new JsonArray(rows.Select(r => (JsonNode)Row(fogClass, r)).ToArray());
            return Json(new JsonObject { ["data"] = data, ["page"] = new JsonObject { ["start"] = 0, ["returned"] = data.Count }, ["links"] = new JsonObject { ["next"] = null } });
        }

        var item = All(fogClass).FirstOrDefault(i => (int)i["id"]! == int.Parse(segments[1], CultureInfo.InvariantCulture));
        if (item is null)
        {
            return FakeFogServer.Problem(HttpStatusCode.NotFound, "resource.not_found", "Not Found");
        }

        if (method == HttpMethod.Put)
        {
            var id = (int)item["id"]!;
            if (JsonNode.Parse(body)!["imageID"] is not null && (fogClass == "group" ? Members(id).Any(h => Busy.Contains((int)h["id"]!)) : fogClass == "host" && Busy.Contains(id)))
            {
                return FakeFogServer.Problem(HttpStatusCode.UnprocessableEntity, "validation.invalid", "There is a host in a tasking");
            }

            var wasEnabled = IsOn(item["enabled"]);
            foreach (var (name, value) in JsonNode.Parse(body)!.AsObject())
            {
                // Le compteur d'un profil enregistré n'avance que par les inscriptions (RegProfile::save).
                if ((fogClass, name) == ("regprofile", "nextNumber"))
                {
                    continue;
                }

                // Seule une capture change ce numéro (Route::$serverOwnedFields).
                if ((fogClass, name) == ("image", "generation") && value?.ToString() != item[name]?.ToString())
                {
                    return FakeFogServer.Problem(HttpStatusCode.UnprocessableEntity, "validation.invalid", "generation is maintained by the server and cannot be set");
                }

                item[name] = value?.DeepClone();
            }

            if (fogClass == "regprofile" && IsOn(item["enabled"]) != wasEnabled && All("pxemenuoptions").FirstOrDefault(e => e["id"]!.ToString() == item["menuID"]?.ToString()) is { } entry)
            {
                entry["regMenu"] = wasEnabled ? FogPxeMenuVisibility.DoNotList : FogPxeMenuVisibility.NotRegistered;
            }

            if (fogClass == "group" && item["imageID"] is { } image)
            {
                foreach (var host in Members((int)item["id"]!))
                {
                    host["imageID"] = image.DeepClone();
                }
            }
        }
        else if (method == HttpMethod.Delete)
        {
            _classes[fogClass].Remove(item);
        }

        return Json(item);
    }

    private void Created(string fogClass, int id, JsonObject created)
    {
        if (fogClass == "group")
        {
            GroupSnapins[id] = [];
        }
        else if (fogClass == "image")
        {
            AddStorageGroups(id, created["storagegroups"] as JsonArray ?? []);
            created.Remove("storagegroups");
        }
        else if (fogClass == "regprofile")
        {
            ProfileGroups[id] = [];
            if (IsOn(created["manageMenu"]))
            {
                created["menuID"] = Add("pxemenuoptions", new JsonObject
                {
                    ["name"] = "fog.reg." + created["slug"],
                    ["description"] = created["name"]!.DeepClone(),
                    ["args"] = "mode=autoreg regprofile=" + created["slug"],
                    ["regMenu"] = IsOn(created["enabled"]) ? FogPxeMenuVisibility.NotRegistered : FogPxeMenuVisibility.DoNotList,
                    ["default"] = false,
                    ["parent"] = 20,
                });
            }
        }
    }

    /// <summary>Une image sans groupe reçoit d'abord le premier, qui devient le principal ; les autres s'ajoutent.</summary>
    private void AddStorageGroups(int imageId, JsonArray groups)
    {
        var known = All("imageassociation").Where(a => (int)a["imageID"]! == imageId).Select(a => (int)a["storagegroupID"]!).ToHashSet();
        var first = known.Count == 0 ? All("storagegroup").Select(g => (int)g["id"]!).Take(1) : [];
        foreach (var group in first.Concat(groups.Select(g => (int)g!)))
        {
            if (known.Add(group))
            {
                Add("imageassociation", new JsonObject { ["imageID"] = imageId, ["storagegroupID"] = group, ["primary"] = known.Count == 1 });
            }
        }
    }

    private static bool IsOn(JsonNode? value) => value?.ToString() is "true" or "1";

    private HttpResponseMessage Join(string fogClass, JsonObject body)
    {
        var ids = body["ids"]!.AsArray().Select(i => (int)i!).ToList();
        foreach (var item in All(fogClass).Where(i => ids.Contains((int)i["id"]!)))
        {
            var id = (int)item["id"]!;
            foreach (var (name, value) in body.Where(p => p.Key != "ids"))
            {
                switch (name)
                {
                    case "snapins" when fogClass == "group":
                        GroupSnapins[id].UnionWith(value!.AsArray().Select(v => (int)v!));
                        break;
                    case "hosts":
                        foreach (var host in value!.AsArray())
                        {
                            Add("groupassociation", new JsonObject { ["groupID"] = id, ["hostID"] = (int)host! });
                        }

                        break;
                    case "storagegroups":
                        AddStorageGroups(id, value!.AsArray());
                        break;
                    default:
                        item[name] = value?.DeepClone();
                        break;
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
            foreach (var name in new[] { "useAD", "ADDomain", "ADOU", "ADUser" })
            {
                row.Remove(name);
            }
        }
        else if (fogClass == "group")
        {
            row["grants"] = GroupSnapins.GetValueOrDefault((int)item["id"]!) is { Count: > 0 } snapins ? snapins.Count + " snapins" : string.Empty;
        }

        return row;
    }

    private IEnumerable<JsonObject> Members(int groupId)
    {
        var hosts = All("groupassociation").Where(a => (int)a["groupID"]! == groupId).Select(a => (int)a["hostID"]!).ToHashSet();
        return All("host").Where(h => hosts.Contains((int)h["id"]!));
    }

    private HttpResponseMessage Web(HttpRequestMessage request, string route, Dictionary<string, string> query, string body, Dictionary<string, (string? FileName, byte[] Content)> parts)
    {
        var id = query.TryGetValue("id", out var text) ? int.Parse(text, CultureInfo.InvariantCulture) : 0;
        if (request.Method == HttpMethod.Post && (!request.Headers.TryGetValues("X-CSRF-Token", out var token) || token.Single() != Csrf))
        {
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }

        switch (route)
        {
            case "web:/":
                var page = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"<meta name=\"csrf-token\" content=\"{Csrf}\">") };
                page.Headers.TryAddWithoutValidation("Set-Cookie", "PHPSESSID=session-1; path=/; HttpOnly");
                return page;
            case "web:home/login":
                return body.Contains("upass=mot-de-passe-web", StringComparison.Ordinal)
                    ? new HttpResponseMessage(HttpStatusCode.Accepted)
                    : new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("""{"error":"Invalid Login"}""") };
            case var _ when !request.Headers.TryGetValues("Cookie", out var cookies) || cookies.Single() != "PHPSESSID=session-1":
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            case "web:group/getSnapinsList":
                return Associations("snapin", GroupSnapins[id]);
            case "web:regprofile/getGroupsList":
                return Associations("group", ProfileGroups[id]);
            case "web:regprofile/edit":
                ProfileGroups[id].UnionWith(body.Split('&').Select(p => p.Split('=')).Where(p => Uri.UnescapeDataString(p[0]) == "additems[]").Select(p => int.Parse(p[1], CultureInfo.InvariantCulture)));
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            case "web:home/diskusage":
                return Json(new JsonObject { ["_labels"] = new JsonArray("Free", "Used"), ["free"] = 400, ["used"] = "600" });
            case "web:winpe/getWinpeList":
                return Json(new JsonObject { ["data"] = new JsonArray(WinPE.Select(w => (JsonNode)new JsonObject { ["id"] = w.Key, ["name"] = $"<a href=\"?id={w.Key}\">{w.Value.Name}</a>" }).ToArray()) });
            case "web:winpe/add":
            case "web:winpe/edit" when request.Method == HttpMethod.Post:
                var files = id == 0 ? [] : WinPE[id].Files;
                foreach (var (field, part) in parts.Where(p => p.Value.FileName is not null))
                {
                    files[field] = Convert.ToHexStringLower(SHA256.HashData(part.Content));
                }

                WinPE[id == 0 ? ++_nextId : id] = (Encoding.UTF8.GetString(parts["winpe"].Content), files);
                return new HttpResponseMessage(id == 0 ? HttpStatusCode.Created : HttpStatusCode.Accepted);
            case "web:winpe/edit":
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(string.Join('\n', new[] { "winpebcd", "winpesdi", "winpewim" }.Select(f => $"<input type=\"file\" name=\"{f}\"><p>{WinPE[id].Files.GetValueOrDefault(f)}</p>"))),
                };
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private HttpResponseMessage Associations(string fogClass, HashSet<int> associated) =>
        Json(new JsonObject
        {
            ["data"] = new JsonArray(All(fogClass)
                .Select(i => (JsonNode)new JsonObject { ["id"] = (int)i["id"]!, ["association"] = associated.Contains((int)i["id"]!) ? "associated" : "dissociated" })
                .ToArray()),
        });

    private static HttpResponseMessage Json(JsonObject json, HttpStatusCode status = HttpStatusCode.OK) => FakeFogServer.Json(json.ToJsonString(), status);
}
