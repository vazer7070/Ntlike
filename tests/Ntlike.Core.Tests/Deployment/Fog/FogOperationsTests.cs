using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Opérations de l'API (tâches, planification, accès génériques, état du serveur) et session de l'interface web.</summary>
public sealed class FogOperationsTests : IDisposable
{
    private readonly FakeFogServer _fake = new();
    private readonly FogApiClient _client;

    public FogOperationsTests() => _client = new FogApiClient(FogServerModel.Options, _fake, disposeHandler: false);

    public void Dispose()
    {
        _client.Dispose();
        _fake.Dispose();
    }

    // ----- Tâches -----

    [Fact]
    public async Task Deploy_SendsTheOptions_AfterCheckingTheHost()
    {
        _fake.OnJson(HttpMethod.Get, "host/7", """{"id":7,"name":"PC-7","imageID":3}""");
        _fake.OnJson(HttpMethod.Get, "image/3", """{"id":3,"name":"W11","isEnabled":"1","osID":10,"imageTypeID":1}""");
        _fake.OnJson(HttpMethod.Get, "task/current", """{"data":[],"links":{"next":null}}""");
        _fake.OnJson(HttpMethod.Post, "host/7/task", """{"tasks":[{"id":41}]}""", HttpStatusCode.Created);

        var launch = await _client.LaunchTaskAsync(FogTaskTarget.Host(7), new FogTaskOptions { TaskTypeId = FogTaskTypes.Deploy, Shutdown = true, Wake = true });

        Assert.Equal([41], launch.TaskIds);
        Assert.Null(launch.ScheduledTaskId);
        var body = Body("host/7/task");
        Assert.Equal(1, (int)body["taskTypeID"]!);
        Assert.Equal(("true", "true", "true"), (body["shutdown"]!.ToString(), body["wol"]!.ToString(), body["deploySnapins"]!.ToString()));
        Assert.False(body.ContainsKey("conflicts"));
    }

    /// <summary>FOG ignore l'image d'une tâche d'hôte : elle doit d'abord devenir celle de l'hôte.</summary>
    [Theory]
    [InlineData(FogTaskTypes.Deploy, false)]
    [InlineData(FogTaskTypes.Capture, false)]
    [InlineData(FogTaskTypes.Deploy, true)]
    public async Task ChosenImage_BecomesTheOneOfTheHost_BeforeItsTask(int type, bool planned)
    {
        HostWithChosenImage();
        _fake.OnJson(HttpMethod.Put, "host/7", """{"id":7,"imageID":4}""");
        _fake.OnJson(HttpMethod.Post, "host/7/task", """{"tasks":[{"id":41}]}""", HttpStatusCode.Created);
        _fake.OnJson(HttpMethod.Get, "task/41", """{"id":41,"imageID":4}""");
        _fake.OnJson(HttpMethod.Post, "scheduledtask", """{"id":9,"imageID":4}""", HttpStatusCode.Created);

        await _client.LaunchTaskAsync(FogTaskTarget.Host(7), new FogTaskOptions { TaskTypeId = type, ImageId = 4 }, planned ? FogTaskSchedule.Cron("0 22 * * 1") : null);

        Assert.Equal(["PUT host/7", planned ? "POST scheduledtask" : "POST host/7/task"], Writes());
        Assert.Equal("""{"imageID":4}""", Assert.Single(_fake.To(HttpMethod.Put, "host/7")).Body);
    }

    [Theory]
    [InlineData("""{"data":[{"id":40,"hostID":7,"stateID":3}]}""", """{"id":4,"isEnabled":true}""", false)]
    [InlineData("""{"data":[{"id":40,"hostID":7,"stateID":3}]}""", """{"id":4,"isEnabled":true}""", true)]
    [InlineData("""{"data":[]}""", """{"id":4,"isEnabled":false}""", false)]
    public async Task ChosenImage_IsNotWrittenWhenTheTaskIsRefused(string active, string image, bool planned)
    {
        HostWithChosenImage(active, image);

        await Assert.ThrowsAsync<FogPreconditionException>(() => _client.LaunchTaskAsync(
            FogTaskTarget.Host(7), new FogTaskOptions { TaskTypeId = FogTaskTypes.Deploy, ImageId = 4 }, planned ? FogTaskSchedule.Cron("0 22 * * 1") : null));

        Assert.Empty(Writes());
    }

    [Fact]
    public async Task ChosenImage_NotConfirmedByFog_CreatesNoTask()
    {
        HostWithChosenImage();
        _fake.OnJson(HttpMethod.Put, "host/7", """{"id":7,"imageID":3}""");

        var error = await Assert.ThrowsAsync<FogApiException>(() => _client.LaunchTaskAsync(
            FogTaskTarget.Host(7), new FogTaskOptions { TaskTypeId = FogTaskTypes.Capture, ImageId = 4 }));

        Assert.Contains("pas confirmé l'image", error.Message, StringComparison.Ordinal);
        Assert.Equal(["PUT host/7"], Writes());
    }

    [Fact]
    public async Task TaskWithAnotherImage_IsCancelled()
    {
        HostWithChosenImage(host: """{"id":7,"name":"PC-7","imageID":4}""");
        _fake.OnJson(HttpMethod.Post, "host/7/task", """{"tasks":[{"id":41}]}""", HttpStatusCode.Created);
        _fake.OnJson(HttpMethod.Get, "task/41", """{"id":41,"imageID":3}""");
        _fake.On(HttpMethod.Delete, "task/41/cancel", _ => new HttpResponseMessage(HttpStatusCode.NoContent));

        var error = await Assert.ThrowsAsync<FogApiException>(() => _client.LaunchTaskAsync(
            FogTaskTarget.Host(7), new FogTaskOptions { TaskTypeId = FogTaskTypes.Capture, ImageId = 4 }));

        Assert.Contains("Elle est annulée", error.Message, StringComparison.Ordinal);
        Assert.Equal(["POST host/7/task", "DELETE task/41/cancel"], Writes());
    }

    [Fact]
    public async Task ChosenImage_ChangesNothingForATaskWithoutImage_AndGoesWithAGroupTask()
    {
        HostWithChosenImage();
        _fake.OnJson(HttpMethod.Get, "group/5", """{"id":5,"hostcount":2}""");
        _fake.OnJson(HttpMethod.Post, "host/7/task", """{"tasks":[{"id":41}]}""", HttpStatusCode.Created);
        _fake.OnJson(HttpMethod.Post, "group/5/task", """{"tasks":[{"id":42},{"id":43}]}""", HttpStatusCode.Created);

        await _client.LaunchTaskAsync(FogTaskTarget.Host(7), new FogTaskOptions { TaskTypeId = FogTaskTypes.HardwareInventory, ImageId = 4 });
        await _client.LaunchTaskAsync(FogTaskTarget.Group(5), new FogTaskOptions { TaskTypeId = FogTaskTypes.Deploy, ImageId = 4 });

        Assert.Equal(["POST host/7/task", "POST group/5/task"], Writes());
        Assert.False(Body("host/7/task").ContainsKey("imageID"));
        Assert.Equal(4, (int)Body("group/5/task")["imageID"]!);
    }

    private void HostWithChosenImage(string active = """{"data":[]}""", string image = """{"id":4,"isEnabled":true}""", string host = """{"id":7,"name":"PC-7","imageID":3}""")
    {
        _fake.OnJson(HttpMethod.Get, "host/7", host);
        _fake.OnJson(HttpMethod.Get, "image/4", image);
        _fake.OnJson(HttpMethod.Get, "task/current", active);
    }

    private IEnumerable<string> Writes() => _fake.Requests.Where(r => r.Method != HttpMethod.Get).Select(r => $"{r.Method} {r.Route}");

    [Fact]
    public async Task GroupTask_LeavesBusyHostsAside_OrReplacesTheirTask()
    {
        _fake.OnJson(HttpMethod.Get, "group/4", """{"id":4,"name":"Salle 1","hostcount":2}""");
        _fake.OnJson(HttpMethod.Post, "group/4/task", """{"tasks":[{"id":50},{"id":51}]}""", HttpStatusCode.Created);

        var launch = await _client.LaunchTaskAsync(FogTaskTarget.Group(4), new FogTaskOptions { TaskTypeId = FogTaskTypes.Multicast, Conflicts = FogGroupTaskConflicts.Replace });

        Assert.Equal([50, 51], launch.TaskIds);
        Assert.Equal("replace", Body("group/4/task")["conflicts"]!.ToString());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"tasks":[]}""")]
    [InlineData("""{"tasks":null}""")]
    [InlineData("""{"tasks":[null]}""")]
    [InlineData("""{"tasks":[{"id":{}}]}""")]
    [InlineData("""{"tasks":[{"id":0}]}""")]
    [InlineData("""{"tasks":[{"id":50},{}]}""")]
    [InlineData("""{"tasks":[{"id":50},{"id":50}]}""")]
    public async Task Launch_DoesNotReportUnconfirmedTasksAsCreated(string reply)
    {
        _fake.OnJson(HttpMethod.Get, "group/4", """{"id":4,"hostcount":2}""");
        _fake.OnJson(HttpMethod.Post, "group/4/task", reply, HttpStatusCode.Created);

        var error = await Assert.ThrowsAsync<FogApiException>(() => _client.LaunchTaskAsync(
            FogTaskTarget.Group(4), new FogTaskOptions { TaskTypeId = FogTaskTypes.Multicast }));

        Assert.Equal(HttpStatusCode.Created, error.StatusCode);
        Assert.Contains("avant de relancer", error.Message);
        Assert.Single(_fake.To(HttpMethod.Post, "group/4/task"));
    }

    [Fact]
    public async Task DeploymentHelpers_RejectPartlyConfirmedTaskLists()
    {
        _fake.OnJson(HttpMethod.Get, "group/4", """{"id":4,"hostcount":2}""");
        _fake.OnJson(HttpMethod.Get, "host/7", """{"id":7}""");
        _fake.OnJson(HttpMethod.Get, "task/current", """{"data":[]}""");
        const string reply = """{"tasks":[{"id":50},{}]}""";
        _fake.OnJson(HttpMethod.Post, "group/4/task", reply, HttpStatusCode.Created);
        _fake.OnJson(HttpMethod.Post, "host/7/task", reply, HttpStatusCode.Created);

        await Assert.ThrowsAsync<FogApiException>(() => _client.DeployToGroupAsync(4, new FogGroupTaskRequest()));
        await Assert.ThrowsAsync<FogApiException>(() => _client.CreateHostTaskAsync(
            7, new FogTaskRequest { TaskTypeId = FogTaskTypes.HardwareInventory }));
    }

    [Fact]
    public async Task EmptyResponse_IsAllowedForWakeOnly()
    {
        _fake.OnJson(HttpMethod.Get, "host/7", """{"id":7}""");
        _fake.OnJson(HttpMethod.Get, "task/current", """{"data":[]}""");
        _fake.On(HttpMethod.Post, "host/7/task", _ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var target = FogTaskTarget.Host(7);

        var wake = await _client.LaunchTaskAsync(target, new FogTaskOptions { TaskTypeId = FogTaskTypes.WakeUp });

        Assert.Empty(wake.TaskIds);
        var error = await Assert.ThrowsAsync<FogApiException>(() => _client.LaunchTaskAsync(
            target, new FogTaskOptions { TaskTypeId = FogTaskTypes.HardwareInventory }));
        Assert.Equal(HttpStatusCode.NoContent, error.StatusCode);
        Assert.Contains("avant de relancer", error.Message);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"id":0}""")]
    [InlineData("""{"id":9,"hostID":8}""")]
    [InlineData("""{"id":9,"isGroupTask":true}""")]
    [InlineData("""{"id":9,"taskTypeID":2}""")]
    [InlineData("""{"id":9,"isActive":"0"}""")]
    [InlineData("""{"id":9,"imageID":4}""")]
    public async Task ScheduledTask_RequiresAPositiveIdAndConsistentDetails(string reply)
    {
        _fake.OnJson(HttpMethod.Get, "host/7", """{"id":7,"imageID":3}""");
        _fake.OnJson(HttpMethod.Get, "image/3", """{"id":3,"isEnabled":true}""");
        _fake.OnJson(HttpMethod.Post, "scheduledtask", reply, HttpStatusCode.Created);

        var error = await Assert.ThrowsAsync<FogApiException>(() => _client.LaunchTaskAsync(
            FogTaskTarget.Host(7), new FogTaskOptions { TaskTypeId = FogTaskTypes.Deploy, ImageId = 3 }, FogTaskSchedule.Cron("0 22 * * 1")));

        Assert.Contains("avant de relancer", error.Message);
        Assert.Single(_fake.To(HttpMethod.Post, "scheduledtask"));
    }

    [Fact]
    public async Task ScheduledTasks_UseADateOrACronExpression()
    {
        _fake.OnJson(HttpMethod.Get, "host/7", """{"id":7,"name":"PC-7","imageID":3}""");
        _fake.OnJson(HttpMethod.Get, "group/4", """{"id":4,"name":"Salle 1","hostcount":2}""");
        _fake.OnJson(HttpMethod.Post, "scheduledtask", """{"id":9}""", HttpStatusCode.Created);

        var date = new DateTimeOffset(2030, 6, 1, 22, 0, 0, TimeSpan.Zero);
        var once = await _client.LaunchTaskAsync(FogTaskTarget.Host(7), new FogTaskOptions { TaskTypeId = FogTaskTypes.Deploy }, FogTaskSchedule.At(date));
        await _client.LaunchTaskAsync(FogTaskTarget.Group(4), new FogTaskOptions { TaskTypeId = FogTaskTypes.HardwareInventory, Name = "Inventaire", Wake = true }, FogTaskSchedule.Cron(" 30  22 * * 1-5 "));

        Assert.Equal(9, once.ScheduledTaskId);
        var bodies = _fake.To(HttpMethod.Post, "scheduledtask").Select(r => JsonNode.Parse(r.Body!)!.AsObject()).ToList();
        Assert.Equal(("S", date.ToUnixTimeSeconds(), "0", "-1"), (bodies[0]["type"]!.ToString(), (long)bodies[0]["scheduleTime"]!, bodies[0]["isGroupTask"]!.ToString(), bodies[0]["other2"]!.ToString()));
        Assert.Equal(("C", "30", "22", "*", "*", "1-5"), (
            bodies[1]["type"]!.ToString(), bodies[1]["minute"]!.ToString(), bodies[1]["hour"]!.ToString(),
            bodies[1]["dayOfMonth"]!.ToString(), bodies[1]["month"]!.ToString(), bodies[1]["dayOfWeek"]!.ToString()));
        Assert.Equal(("1", "Inventaire", "1"), (bodies[1]["isGroupTask"]!.ToString(), bodies[1]["name"]!.ToString(), bodies[1]["other4"]!.ToString()));
    }

    [Theory]
    [InlineData("0 22 * * *", true)]
    [InlineData("*/15 8-18 1,15 1-6/2 0", true)]
    [InlineData("0 22 * *", false)]
    [InlineData("60 22 * * *", false)]
    [InlineData("0 18-8 * * *", false)]
    [InlineData("0 */0 * * *", false)]
    [InlineData("0 22 * * lundi", false)]
    [InlineData("", false)]
    public void Cron_IsCheckedBeforeSending(string expression, bool valid)
    {
        Assert.Equal(valid, FogTaskSchedule.ValidateCron(expression) is null);
        if (!valid)
        {
            Assert.Throws<ArgumentException>(() => FogTaskSchedule.Cron(expression));
        }
    }

    [Fact]
    public void ImpossibleTasks_AreRefusedLocally()
    {
        Assert.Single(new FogTaskOptions { TaskTypeId = FogTaskTypes.Multicast }.Validate(FogTaskTarget.Host(1)));
        Assert.Single(new FogTaskOptions { TaskTypeId = FogTaskTypes.Capture }.Validate(FogTaskTarget.Group(1)));
        Assert.Single(new FogTaskOptions { TaskTypeId = FogTaskTypes.SingleSnapin }.Validate(FogTaskTarget.Host(1)));
        Assert.Single(new FogTaskOptions { TaskTypeId = FogTaskTypes.PasswordReset }.Validate(FogTaskTarget.Host(1)));
        Assert.Empty(new FogTaskOptions { TaskTypeId = FogTaskTypes.FastWipe }.Validate(FogTaskTarget.Group(1)));
    }

    [Fact]
    public void DestructiveTasks_AreKnown()
    {
        Assert.All([FogTaskTypes.Deploy, FogTaskTypes.Multicast, FogTaskTypes.FastWipe], t => Assert.True(FogTaskTypes.ErasesDisk(t)));
        Assert.All([FogTaskTypes.Capture, FogTaskTypes.HardwareInventory, FogTaskTypes.Memtest, FogTaskTypes.WakeUp], t => Assert.False(FogTaskTypes.ErasesDisk(t)));
    }

    [Fact]
    public async Task ActiveTasks_NameTheirHostAndImage()
    {
        _fake.OnJson(HttpMethod.Get, "task/current", """
            {"data":[{"id":40,"hostID":38,"stateID":3,"typeID":1,"pct":42,"timeRemaining":"00:03:10",
            "hostLink":"<a href=\"?id=38\">(38) - SALLE-7</a>","imageLink":"<a href=\"?id=3\">(3) - W11 &amp; Office</a>"}],"links":{"next":null}}
            """);

        var task = Assert.Single(await _client.ListActiveTasksAsync());

        Assert.Equal(("SALLE-7", "W11 & Office", 42), (task.HostName, task.ImageName, task.Pct));
    }

    // ----- Accès génériques -----

    [Fact]
    public async Task GenericAccess_ReachesAnyClass()
    {
        _fake.OnJson(HttpMethod.Get, "bundle/2", """{"id":2,"name":"Bureau","inconnu":[1,2]}""");
        _fake.OnJson(HttpMethod.Put, "bundle/2", """{"id":2,"name":"Bureau"}""");
        _fake.OnJson(HttpMethod.Post, "software", """{"id":5,"name":"7-Zip"}""", HttpStatusCode.Created);

        Assert.Equal(2, (await _client.GetAsync(FogClasses.Bundle, 2))!.Value.GetProperty("inconnu").GetArrayLength());
        Assert.Equal("Bureau", (await _client.GetAsync<FogBundle>(FogClasses.Bundle, 2))!.Name);
        Assert.Null(await _client.GetAsync(FogClasses.Bundle, 3));
        await _client.SendAsync(HttpMethod.Put, FogClasses.Bundle, 2, new JsonObject { ["description"] = "Postes de bureau" });
        Assert.Equal("""{"description":"Postes de bureau"}""", Assert.Single(_fake.To(HttpMethod.Put, "bundle/2")).Body);

        var created = await _client.CreateAsync(FogClasses.Software, new FogSoftware { Id = 99, Name = "7-Zip", Backend = "winget" });
        Assert.Equal(5, created.Id);
        Assert.False(Body("software").ContainsKey("id"));
    }

    [Theory]
    [InlineData("../management")]
    [InlineData("host?x=1")]
    [InlineData("")]
    public async Task GenericAccess_RefusesAnotherAddress(string fogClass) =>
        await Assert.ThrowsAnyAsync<ArgumentException>(() => _client.SendAsync(HttpMethod.Get, fogClass));

    // ----- État du serveur -----

    [Fact]
    public async Task ServerState_ListsServicesNodesAndSpace()
    {
        using var model = new FogServerModel();
        model.Named("storagenode", "principal")["online"] = true;
        model.Intercept = r => r.RequestUri!.AbsolutePath switch
        {
            "/fog/api/v1/system/info" => FakeFogServer.Json("""{"version":"1.8.1"}"""),
            "/fog/management/other/ca.cert.der" => new HttpResponseMessage(HttpStatusCode.NotFound),
            _ => null,
        };
        using var client = model.Client();
        using var session = await model.SignInAsync();

        var state = await FogServerState.ReadAsync(client, session);

        Assert.Equal("1.8.1", state.Version);
        Assert.Equal(new FogServiceState("SCHEDULERGLOBALENABLED", "Tâches planifiées", true), Assert.Single(state.Services));
        var node = Assert.Single(state.Nodes);
        Assert.Equal((true, 400L, 1000L), (node.Online, node.Space!.Free, node.Space.Total));
        Assert.Null(state.Authority);
        Assert.Null((await FogServerState.ReadAsync(client)).Nodes[0].Space);
    }

    // ----- Interface web -----

    [Fact]
    public async Task WebSession_RefusesHttpAndABadPassword_WithoutShowingIt()
    {
        using var model = new FogServerModel();
        var http = FogServerModel.Options with { Server = FogServerAddress.Parse("http://fog.example.test/fog") };
        await Assert.ThrowsAsync<InvalidOperationException>(() => FogWebSession.SignInAsync(http, "admin", SecretValue.FromPlain("mauvais-secret"), model));

        var error = await Assert.ThrowsAsync<FogApiException>(() => FogWebSession.SignInAsync(FogServerModel.Options, "admin", SecretValue.FromPlain("mauvais-secret"), model));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.DoesNotContain("mauvais-secret", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void WinPEHashes_AreReadNextToTheirField()
    {
        var (bcd, wim) = (new string('a', 64), new string('B', 64));
        var hashes = FogWebSession.ParseWinPEHashes($"<input name=\"winpebcd\"><p>SHA-256 : {bcd}</p><input name=\"winpesdi\"><p>aucun</p><input name=\"winpewim\"><p>{wim}</p>");

        Assert.Equal((bcd, null, wim.ToLowerInvariant()), (hashes.Bcd, hashes.BootSdi, hashes.BootWim));
        Assert.False(hashes.IsComplete);

        // Fichier absent : le jeton CSRF qui termine le formulaire a la forme d'une empreinte, mais n'en est pas une.
        var absent = FogWebSession.ParseWinPEHashes($"<input name=\"winpewim\"><p>Not uploaded yet.</p><input type=\"hidden\" name=\"csrf\" value=\"{wim}\"><p></p>");
        Assert.Null(absent.BootWim);
    }

    private JsonObject Body(string route) => JsonNode.Parse(Assert.Single(_fake.To(HttpMethod.Post, route)).Body!)!.AsObject();
}
