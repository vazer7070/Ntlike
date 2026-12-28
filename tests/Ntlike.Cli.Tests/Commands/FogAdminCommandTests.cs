using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Deployment.Fog;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>Administration du serveur FOG : hôtes, tâches de tout type, menu, inscription, état et API libre.</summary>
public sealed class FogAdminCommandTests : IDisposable
{
    private readonly CliTestHost _host = new() { Width = 250 };
    private readonly TemporaryDirectory _directory = new();
    private readonly FakeFogServer _server = new();

    public FogAdminCommandTests()
    {
        _host.Services.AddSingleton<IFogClientFactory>(_server);
        _host.Host.Variables["FOG_JETON"] = TestPresets.FogToken;
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
        _server.Dispose();
    }

    // ----- Certificat -----

    [Fact]
    public void RefusedCertificate_ShowsTheFingerprintToPin()
    {
        _server.Authority = new FogPublishedAuthority("AB12", "CN=FOG Server CA", DateTime.UtcNow);
        _server.On("GET image", () => throw new FogCertificateException("Certificat refusé."));

        var known = Run("fog", "images");
        _server.Authority = null;
        var unknown = Run("fog", "images");

        Assert.Equal(ExitCodes.RemoteServiceFailed, known.ExitCode);
        Assert.Contains("--ca-fingerprint AB12", known.Errors);
        Assert.Contains("CN=FOG Server CA", known.Errors);
        Assert.Equal(ExitCodes.RemoteServiceFailed, unknown.ExitCode);
        Assert.DoesNotContain("--ca-fingerprint", unknown.Errors);
    }

    // ----- État -----

    [Fact]
    public void Status_VersionServicesAndStorage()
    {
        _server
            .On("GET system/info", """{"version":"1.8.1"}""")
            .On("GET setting", """{"data":[{"id":1,"name":"MULTICASTGLOBALENABLED","value":"1"},{"id":2,"name":"SCHEDULERGLOBALENABLED","value":"0"}]}""")
            .On("GET storagenode", """{"data":[{"id":1,"name":"DefaultMember","path":"/images"}]}""")
            .On("GET storagenode/1", """{"id":1,"name":"DefaultMember","path":"/images","online":true}""");

        var text = Run("fog", "status");
        var json = Run("fog", "status", "--json");

        Assert.True(text.ExitCode == ExitCodes.Success, text.All);
        Assert.Contains("1.8.1", text.Output);
        Assert.Contains("Tâches planifiées", text.Output);
        Assert.Contains("en ligne", text.Output);
        using var document = JsonDocument.Parse(json.Output);
        Assert.Equal("1.8.1", document.RootElement.GetProperty("version").GetString());
        Assert.Equal(2, document.RootElement.GetProperty("services").GetArrayLength());
        Assert.Equal("/images", document.RootElement.GetProperty("nodes")[0].GetProperty("path").GetString());
    }

    [Fact]
    public void GroupsAndSnapins_AreListed()
    {
        _server
            .On("GET group", """{"data":[{"id":3,"name":"Salle 12","hostcount":24}]}""")
            .On("GET snapin", """{"data":[{"id":4,"name":"7-Zip","file":"7zip.msi","isEnabled":true}]}""");

        Assert.Contains("Salle 12", Run("fog", "groups").Output);
        Assert.Contains("7zip.msi", Run("fog", "snapins").Output);
        Assert.Contains("\"name\": \"Salle 12\"", Run("fog", "groups", "--json").Output);
        Assert.Contains("\"enabled\": true", Run("fog", "snapins", "--json").Output);
    }

    // ----- Hôtes -----

    [Fact]
    public void Hosts_ListIsTheDefaultCommand()
    {
        _server.On("GET host", """{"data":[{"id":1,"name":"PC-001"}]}""");
        Assert.Contains("PC-001", Run("fog", "hosts").Output);
        Assert.Contains("PC-001", Run("fog", "hosts", "list").Output);
    }

    [Fact]
    public void HostCreate_SendsEverythingAndNoSecretIsShown()
    {
        _host.Host.Variables["JONCTION"] = TestPresets.JoinPassword;
        _server
            .On("GET image", """{"data":[{"id":2,"name":"Win11"}]}""")
            .On("GET snapin", """{"data":[{"id":4,"name":"7-Zip"}]}""")
            .On("GET group", """{"data":[]}""").On("POST group", """{"id":3,"name":"Salle 12"}""", HttpStatusCode.Created)
            .On("POST host", """{"id":12,"name":"PC-001"}""", HttpStatusCode.Created);

        var result = Run("fog", "hosts", "create", "PC-001", "--mac", "AA-BB-CC-DD-EE-FF", "--image", "Win11", "--group", "Salle 12", "--snapin", "7-Zip", "--domain", "exemple.local", "--domain-user", "jonction", "--domain-password-env", "JONCTION");
        var invalid = Run("fog", "hosts", "create", "PC-001");
        var name = Run("fog", "hosts", "create", "un nom beaucoup trop long", "--mac", "AA-BB-CC-DD-EE-FF");

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Contains("PC-001 (n° 12) créé", result.Output);
        Assert.DoesNotContain(TestPresets.JoinPassword, result.All);
        using var body = Body("POST host");
        Assert.Equal(2, body.RootElement.GetProperty("imageID").GetInt32());
        Assert.Equal("exemple.local", body.RootElement.GetProperty("ADDomain").GetString());
        Assert.Contains("3", body.RootElement.GetProperty("groups").ToString());
        Assert.Contains("4", body.RootElement.GetProperty("snapins").ToString());
        Assert.Equal(ExitCodes.InvalidArguments, invalid.ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, name.ExitCode);
    }

    [Fact]
    public void HostEdit_ChangesOnlyWhatIsAsked()
    {
        KnownHost()
            .On("GET group", """{"data":[{"id":3,"name":"Salle 12"}]}""")
            .On("GET snapin", """{"data":[{"id":4,"name":"7-Zip"}]}""")
            .On("GET snapinassociation", """{"data":[{"id":90,"hostID":12,"snapinID":4},{"id":91,"hostID":12,"snapinID":5}]}""")
            .On("PUT host/12", """{"id":12,"name":"PC-100"}""").On("PUT group/join", "{}").On("DELETE snapinassociation/90", "{}");

        var result = Run("fog", "hosts", "edit", "PC-001", "--name", "PC-100", "--group", "Salle 12", "--remove-snapin", "7-Zip");
        var nothing = Run("fog", "hosts", "edit", "PC-001");

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        using var body = Body("PUT host/12");
        Assert.Equal("PC-100", body.RootElement.GetProperty("name").GetString());
        Assert.False(body.RootElement.TryGetProperty("imageID", out _));
        Assert.Contains("PUT group/join", _server.Calls);
        Assert.Contains("DELETE snapinassociation/90", _server.Calls);
        Assert.DoesNotContain("DELETE snapinassociation/91", _server.Calls);
        Assert.Equal(ExitCodes.InvalidArguments, nothing.ExitCode);
    }

    [Fact]
    public void HostDelete_AsksFirst()
    {
        KnownHost().On("DELETE host/12", "{}");
        var refused = Run("fog", "hosts", "delete", "PC-001");
        var done = Run("fog", "hosts", "delete", "PC-001", "12", "--yes");

        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
        Assert.Equal(ExitCodes.Success, done.ExitCode);
        Assert.Single(_server.Calls, c => c == "DELETE host/12");
    }

    [Fact]
    public void HostImport_ChecksThenSends()
    {
        _server
            .On("GET host", """{"data":[{"id":12,"name":"PC-001"}]}""").On("GET macaddressassociation", """{"data":[{"id":1,"hostID":12,"mac":"aa:bb:cc:dd:ee:01"}]}""")
            .On("GET image", """{"data":[{"id":2,"name":"Win11"}]}""").On("GET group", """{"data":[{"id":3,"name":"Salle 12"}]}""")
            .On("POST host", """{"id":13,"name":"PC-002"}""", HttpStatusCode.Created);
        var csv = _directory.Write("postes.csv", "Nom;MAC;Image;kernelArgs;Étage\nPC-001;aa:bb:cc:dd:ee:01;Win11;;\nPC-002;aa:bb:cc:dd:ee:02;Win11;nomodeset;2\nPC-003;pas-une-mac;Win11;;\n");

        var preview = Run("fog", "hosts", "import", csv, "--what-if");
        var sent = _server.Calls.Any(c => c.StartsWith("POST", StringComparison.Ordinal));
        var done = Run("fog", "hosts", "import", csv, "--group", "Salle 12", "--yes", "--json");
        var column = Run("fog", "hosts", "import", csv, "--column", "nom=Absente", "--what-if");

        Assert.True(preview.ExitCode == ExitCodes.ValidationFailed, preview.All);
        Assert.Contains("à créer", preview.Output);
        Assert.Contains("déjà enregistré", preview.Output);
        Assert.Contains("Adresse MAC invalide", preview.Output);
        Assert.Contains("Non repris : Étage.", preview.Errors);
        Assert.False(sent);
        Assert.Equal(ExitCodes.ValidationFailed, done.ExitCode);
        using var body = Body("POST host");
        Assert.Equal("nomodeset", body.RootElement.GetProperty("kernelArgs").GetString());
        Assert.Single(_server.Calls, c => c == "POST host");
        using var document = JsonDocument.Parse(done.Output);
        Assert.Equal(["skip", "create", "invalid"], document.RootElement.EnumerateArray().Select(r => r.GetProperty("action").GetString()!));
        Assert.Equal(13, document.RootElement[1].GetProperty("id").GetInt32());
        Assert.Equal(ExitCodes.InvalidArguments, column.ExitCode);
        Assert.Contains("Colonnes : Nom, MAC, Image, kernelArgs, Étage", column.Errors);
    }

    [Fact]
    public void HostImport_UsesTheSameMacNameInPreviewAndOnTheServer()
    {
        _server.On("GET host", """{"data":[]}""").On("GET macaddressassociation", """{"data":[]}""")
            .On("GET image", """{"data":[]}""").On("POST host", """{"id":13,"name":"UCA4BBCC010203"}""", HttpStatusCode.Created);
        var csv = _directory.Write("postes.csv", "MAC\na4:bb:cc:01:02:03\n");
        var bad = Run("fog", "hosts", "import", csv, "--mac-prefix", "TEST", "--yes");
        Assert.Equal(ExitCodes.InvalidArguments, bad.ExitCode);
        var preview = Run("fog", "hosts", "import", csv, "--mac-prefix", "uc", "--what-if", "--json");
        Assert.True(preview.ExitCode == ExitCodes.Success, preview.All);
        using var rows = JsonDocument.Parse(preview.Output);
        Assert.Equal("UCA4BBCC010203", rows.RootElement[0].GetProperty("name").GetString());
        Assert.DoesNotContain("POST host", _server.Calls);

        var done = Run("fog", "hosts", "import", csv, "--mac-prefix", "UC", "--yes");
        Assert.True(done.ExitCode == ExitCodes.Success, done.All);
        using var body = Body("POST host");
        Assert.Equal("UCA4BBCC010203", body.RootElement.GetProperty("name").GetString());
    }

    [Fact]
    public void HostSync_ShowsThenCorrectsTheHostsOfThePreset()
    {
        _server.On("GET group", """{"data":[{"id":3,"name":"Salle 12"}]}""").On("GET groupassociation", """{"data":[{"id":1,"groupID":3,"hostID":12},{"id":2,"groupID":3,"hostID":13}]}""")
            .On("GET image", """{"data":[{"id":2,"name":"Win11"}]}""").On("GET task/current", """{"data":[]}""")
            .On("GET host/12", """{"id":12,"name":"PC-001","imageID":2}""").On("GET host/13", """{"id":13,"name":"PC-002","imageID":9,"imagename":"Ancienne"}""")
            .On("PUT host/13", """{"id":13}""");
        var preset = SyncPreset();

        var preview = _host.Run("fog", "hosts", "sync", preset, "--what-if");
        Assert.True(preview.ExitCode == ExitCodes.Success, preview.All);
        Assert.Contains("image : Ancienne → Win11", preview.Output);
        Assert.Contains("1 hôte(s) conforme(s)", preview.Output);
        Assert.DoesNotContain("PUT host/13", _server.Calls);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("fog", "hosts", "sync", preset).ExitCode);

        // FOG répond, mais sa fiche ne change pas : la correction est un échec.
        var done = _host.Run("fog", "hosts", "sync", preset, "--yes", "--json");
        Assert.Equal(ExitCodes.CompletedWithErrors, done.ExitCode);
        using var document = JsonDocument.Parse(done.Output);
        Assert.Equal(["unchanged", "failed"], document.RootElement.EnumerateArray().Select(r => r.GetProperty("state").GetString()!));
        using var body = Body("PUT host/13");
        Assert.Equal("""{"imageID":2}""", body.RootElement.GetRawText());

        var unnamed = _host.Run("fog", "hosts", "sync", preset, "--rename", "--yes");
        Assert.Equal(ExitCodes.ValidationFailed, unnamed.ExitCode);
    }

    [Fact]
    public void HostSync_SaysWhichGroupIsMissing()
    {
        _server.On("GET group", """{"data":[{"id":3,"name":"Salle 12"}]}""").On("GET groupassociation", """{"data":[]}""");
        var preset = SyncPreset("Salle 9");

        var result = _host.Run("fog", "hosts", "sync", preset, "--yes", "--json");

        Assert.Equal(ExitCodes.CompletedWithErrors, result.ExitCode);
        Assert.Contains("Groupe absent du serveur : Salle 9.", result.Errors);
        Assert.Equal("[]", result.Output.Trim());
    }

    [Fact]
    public void Plugin_IsShownAndItsRuleRemoved()
    {
        _host.Services.AddSingleton<IFogShells>(new FakeFogShells());
        _server.On("GET plugin", """{"data":[]}""");
        var preset = SyncPreset();

        var status = _host.Run("fog", "plugin", preset, "--host-key", FakeFogShells.HostKey);
        Assert.True(status.ExitCode == ExitCodes.Success, status.All);
        Assert.Contains("absente", status.Output);
        var removed = _host.Run("fog", "plugin", preset, "--host-key", FakeFogShells.HostKey, "--remove", "--yes");
        Assert.True(removed.ExitCode == ExitCodes.Success, removed.All);
        Assert.Contains("Extension retirée", removed.Output);
        Assert.Contains("\"upToDate\": false", _host.Run("fog", "plugin", preset, "--host-key", FakeFogShells.HostKey, "--json").Output);
    }

    [Fact]
    public void HostEdit_IgnoresADock()
    {
        KnownHost().On("GET macaddressassociation", """{"data":[{"id":7,"hostID":12,"mac":"00:50:b6:00:00:01","primary":"0"}]}""");

        var alone = Run("fog", "hosts", "edit", "PC-001", "--ignore-mac", "00-50-B6");
        var invalid = Run("fog", "hosts", "edit", "PC-001", "--ignore-mac", "00-50");

        Assert.Equal(ExitCodes.RemoteServiceFailed, alone.ExitCode);
        Assert.Contains("seule adresse", alone.Errors);
        Assert.Equal(ExitCodes.InvalidArguments, invalid.ExitCode);
    }

    private string SyncPreset(params string[] groups)
    {
        var preset = new Core.Presets.Preset { Name = "Win11" };
        var fog = preset.Deployment.Fog;
        (fog.Enabled, fog.ServerUrl, fog.ApiToken) = (true, FakeFogServer.Url, Core.Security.SecretValue.FromPlain(TestPresets.FogToken));
        fog.Publish.Groups.AddRange(["Salle 12", .. groups]);
        (fog.Ssh.Enabled, fog.Ssh.UserName, fog.Ssh.Password) = (true, "fogadmin", Core.Security.SecretValue.FromPlain("motdepasse-ssh"));
        return _directory.Save(preset);
    }

    [Fact]
    public void HostImport_ShowsTheRenamedHost()
    {
        _server.On("GET host", """{"data":[{"id":12,"name":"PC-001","primac":"a4:bb:cc:01:02:03"}]}""").On("GET image", """{"data":[]}""")
            .On("GET macaddressassociation", """{"data":[{"id":1,"hostID":12,"mac":"a4:bb:cc:01:02:03","primary":"1"}]}""")
            .On("PUT host/12", """{"id":12,"name":"UC-A4BBCC010203","macs":["a4:bb:cc:01:02:03"]}""");
        var csv = _directory.Write("postes.csv", "MAC\na4:bb:cc:01:02:03\n");

        var kept = Run("fog", "hosts", "import", csv, "--mac-prefix", "UC-", "--yes");
        var preview = Run("fog", "hosts", "import", csv, "--mac-prefix", "UC-", "--update", "--what-if");
        Assert.DoesNotContain("PUT host/12", _server.Calls);
        var done = Run("fog", "hosts", "import", csv, "--mac-prefix", "UC-", "--update", "--yes");

        Assert.Contains("déjà enregistré : PC-001", kept.Output);
        Assert.Contains("à renommer : PC-001 → UC-A4BBCC010203", preview.Output);
        Assert.Contains("renommé : PC-001 → UC-A4BBCC010203", done.Output);
        Assert.Equal(ExitCodes.Success, done.ExitCode);
    }

    // ----- Tâches -----

    [Fact]
    public void TaskStart_InventoryNeedsNoImage()
    {
        KnownHost(image: false).On("GET task/current", """{"data":[]}""").On("POST host/12/task", """{"tasks":[{"id":45}]}""", HttpStatusCode.Created);
        var result = Run("fog", "task", "start", "inventory", "PC-001", "--yes");
        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Contains("Tâche n° 45 créée (inventaire matériel) : PC-001 (n° 12)", result.Output);
        using var body = Body("POST host/12/task");
        Assert.Equal(FogTaskTypes.HardwareInventory, body.RootElement.GetProperty("taskTypeID").GetInt32());
    }

    [Fact]
    public void TaskStart_MulticastOnAGroup()
    {
        _server
            .On("GET group", """{"data":[{"id":3,"name":"Salle 12"}]}""").On("GET group/3", """{"id":3,"name":"Salle 12"}""")
            .On("POST group/3/task", """{"tasks":[{"id":45},{"id":46}]}""", HttpStatusCode.Created)
            .On("GET task/45", """{"id":45,"stateID":1,"typeID":8}""").On("GET task/46", """{"id":46,"stateID":1,"typeID":8}""");

        var text = Run("fog", "task", "start", "multicast", "--group", "Salle 12", "--replace", "--yes");
        var json = Run("fog", "task", "start", "multicast", "--group", "Salle 12", "--yes", "--json");
        var host = Run("fog", "task", "start", "multicast", "PC-001", "--group", "Salle 12", "--yes");

        Assert.True(text.ExitCode == ExitCodes.Success, text.All);
        Assert.Contains("2 tâches créées, n° 45, 46", text.Output);
        using var body = Body("POST group/3/task");
        Assert.Equal("replace", body.RootElement.GetProperty("conflicts").GetString());
        using var document = JsonDocument.Parse(json.Output);
        Assert.Equal(2, document.RootElement.GetArrayLength());
        Assert.Equal(ExitCodes.InvalidArguments, host.ExitCode);
    }

    [Fact]
    public void TaskStart_CaptureOfAGroupIsRefused()
    {
        _server.On("GET group", """{"data":[{"id":3,"name":"Salle 12"}]}""").On("GET group/3", """{"id":3,"name":"Salle 12"}""");

        var result = Run("fog", "task", "start", "capture", "--group", "Salle 12", "--yes");

        Assert.NotEqual(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Une capture vise un seul hôte", result.Errors);
    }

    [Theory]
    [InlineData("--cron", "0 22 * * 1-5", "C")]
    [InlineData("--at", "2026-12-24 22:00", "S")]
    public void TaskStart_Scheduled(string option, string when, string type)
    {
        KnownHost().On("GET snapin", """{"data":[{"id":4,"name":"7-Zip"}]}""").On("POST scheduledtask", """{"id":7}""", HttpStatusCode.Created);

        var text = Run("fog", "task", "start", "snapin", "PC-001", "--snapin", "7-Zip", option, when, "--yes");
        var json = Run("fog", "task", "start", "snapin", "PC-001", "--snapin", "7-Zip", option, when, "--yes", "--json");

        Assert.True(text.ExitCode == ExitCodes.Success, text.All);
        Assert.Contains("Tâche planifiée n° 7", text.Output);
        using var body = Body("POST scheduledtask");
        Assert.Equal(type, body.RootElement.GetProperty("type").GetString());
        Assert.Equal("4", body.RootElement.GetProperty("other2").GetString());
        using var document = JsonDocument.Parse(json.Output);
        Assert.Equal(7, document.RootElement.GetProperty("id").GetInt32());
        Assert.Equal(12, document.RootElement.GetProperty("hostId").GetInt32());
        Assert.Equal("snapin", document.RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public void TaskStart_DoesNotAnnounceAnUnconfirmedSchedule()
    {
        KnownHost().On("POST scheduledtask", "{}", HttpStatusCode.Created);

        var result = Run("fog", "task", "start", "deploy", "PC-001", "--cron", "0 22 * * 1", "--yes");

        Assert.NotEqual(ExitCodes.Success, result.ExitCode);
        Assert.Contains("avant de relancer", result.Errors);
        Assert.Single(_server.Calls, c => c == "POST scheduledtask");
    }

    [Theory]
    [InlineData("inconnu", null, null, "secureboot-enroll")]
    [InlineData("deploy", "--at", "demain", "date illisible")]
    [InlineData("deploy", "--cron", "chaque nuit", "cinq champs")]
    [InlineData("password-reset", null, null, "compte Windows")]
    public void TaskStart_RefusesWhatFogWouldRefuse(string kind, string? option, string? value, string expected)
    {
        KnownHost();
        string[] arguments = ["fog", "task", "start", kind, "PC-001", "--yes", .. option is null ? [] : new[] { option, value! }];
        var result = Run(arguments);
        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains(expected, result.Errors);
    }

    [Fact]
    public void ScheduledMulticastAndHistory_AreListed()
    {
        _server
            .On("GET scheduledtask/current", """{"data":[{"id":7,"name":"Nuit","type":"Cron","taskTypeID":12,"minute":"0","hour":"22","dayOfMonth":"*","month":"*","dayOfWeek":"1-5","isGroupTask":true,"hostID":3}]}""")
            .On("GET multicastsession/current", """{"data":[{"id":8,"name":"Salle 12","clients":24,"percent":40,"stateID":3}]}""")
            .On("GET tasklog", """{"data":[{"id":1,"taskID":45,"stateID":4,"hostName":"PC-001","createdTime":"2026-12-22 08:15:00"}]}""");

        Assert.Contains("0 22 * * 1-5", Run("fog", "task", "scheduled").Output);
        Assert.Contains("groupe n° 3", Run("fog", "task", "scheduled").Output);
        Assert.Contains("\"groupId\": 3", Run("fog", "task", "scheduled", "--json").Output);
        Assert.Contains("40 %", Run("fog", "task", "multicast").Output);
        Assert.Contains("\"clients\": 24", Run("fog", "task", "multicast", "--json").Output);
        Assert.Contains("terminée", Run("fog", "task", "history").Output);
        Assert.Contains("\"taskId\": 45", Run("fog", "task", "history", "--json", "--count", "10").Output);
    }

    [Fact]
    public void Cancel_AsksWhenItCan()
    {
        _server.On("DELETE task/45/cancel", "{}").On("DELETE scheduledtask/7/cancel", "{}").On("DELETE multicastsession/8/cancel", "{}")
            .On("GET group", """{"data":[{"id":3,"name":"Salle 12"}]}""").On("DELETE group/3/cancel", "{}");
        Assert.Contains("Annulation acceptée", Run("fog", "task", "cancel", "--scheduled", "7").Output);
        Assert.Contains("Annulation acceptée", Run("fog", "task", "cancel", "--multicast", "8").Output);
        Assert.Contains("groupe Salle 12", Run("fog", "task", "cancel", "--group", "Salle 12").Output);

        _host.Interactive = true;
        _host.Input.Add("n");
        Assert.Equal(ExitCodes.Cancelled, Run("fog", "task", "cancel", "45").ExitCode);
        Assert.DoesNotContain("DELETE task/45/cancel", _server.Calls);
        Assert.Equal(ExitCodes.Success, Run("fog", "task", "cancel", "45", "--yes").ExitCode);
        Assert.Contains("DELETE task/45/cancel", _server.Calls);
    }

    // ----- Menu, inscription -----

    [Fact]
    public void Menu_ListSetDelete()
    {
        _server
            .On("GET pxemenuoptions", """{"data":[{"id":20,"name":"winpe","description":"Ancien","params":"echo\nboot || goto MENU","regMenu":2,"order":5}]}""")
            .On("PUT pxemenuoptions/20", """{"id":20,"name":"winpe","description":"Secours"}""").On("DELETE pxemenuoptions/20", "{}");

        var list = Run("fog", "menu", "list");
        var set = Run("fog", "menu", "set", "winpe", "--label", "Secours", "--visible", "inconnus");
        var delete = Run("fog", "menu", "delete", "winpe", "--yes");
        var missing = Run("fog", "menu", "delete", "absente", "--yes");

        Assert.Contains("tous les hôtes", list.Output);
        Assert.True(set.ExitCode == ExitCodes.Success, set.All);
        using var body = Body("PUT pxemenuoptions/20");
        Assert.Equal("Secours", body.RootElement.GetProperty("description").GetString());
        Assert.Contains("goto MENU", body.RootElement.GetProperty("params").GetString());
        Assert.Equal(0, body.RootElement.GetProperty("regMenu").GetInt32());
        Assert.Equal(ExitCodes.Success, delete.ExitCode);
        Assert.Equal(ExitCodes.RemoteServiceFailed, missing.ExitCode);
    }

    [Fact]
    public void Menu_NewEntryFromAScript()
    {
        _server.On("GET pxemenuoptions", """{"data":[]}""").On("POST pxemenuoptions", """{"id":21,"name":"secours"}""", HttpStatusCode.Created);
        var script = _directory.Write("secours.ipxe", "kernel http://x\nboot || goto MENU\n");
        var result = Run("fog", "menu", "set", "secours", "--script", script);
        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Contains("créée", result.Output);
        Assert.Contains("goto MENU", _server.Requests.Single(r => r.Method == "POST").Body);
    }

    [Fact]
    public void Registration_ListSetDelete()
    {
        _server
            .On("GET regprofile", """{"data":[{"id":5,"slug":"salle12","name":"Salle 12","mask":"S12-***","nextNumber":4,"imageID":2,"deploy":true,"enabled":true}]}""")
            .On("PUT regprofile/5", """{"id":5,"slug":"salle12"}""").On("POST regprofile", """{"id":6,"slug":"salle13"}""", HttpStatusCode.Created).On("DELETE regprofile/5", "{}");

        Assert.Contains("S12-***", Run("fog", "registration", "list").Output);
        Assert.Contains("\"mask\": \"S12-***\"", Run("fog", "registration", "list", "--json").Output);
        Assert.Contains("modifié", Run("fog", "registration", "set", "salle12", "--next", "10", "--deploy", "non").Output);
        Assert.Contains("créé", Run("fog", "registration", "set", "salle13", "--mask", "S13-***").Output);
        Assert.Equal(ExitCodes.InvalidArguments, Run("fog", "registration", "set", "salle13", "--deploy", "peut-être").ExitCode);
        Assert.Equal(ExitCodes.Success, Run("fog", "registration", "delete", "salle12", "--yes").ExitCode);
        using var body = Body("PUT regprofile/5");
        Assert.Equal(10, body.RootElement.GetProperty("nextNumber").GetInt32());
        Assert.False(body.RootElement.TryGetProperty("mask", out _));
    }

    [Fact]
    public void RegistrationMask_ThatFogIgnoresIsSaid()
    {
        _server.On("GET regprofile", """{"data":[]}""").On("POST regprofile", """{"id":6,"slug":"salle13"}""", HttpStatusCode.Created);

        var split = Run("fog", "registration", "set", "salle13", "--mask", "PC-**-**");
        var correct = Run("fog", "registration", "set", "salle13", "--mask", "PC-***");

        Assert.Equal(ExitCodes.Success, split.ExitCode);
        Assert.Contains("créé", split.Output, StringComparison.Ordinal);
        Assert.Contains("un seul bloc d'étoiles", split.Errors, StringComparison.Ordinal);
        Assert.Empty(correct.Errors);
    }

    [Fact]
    public void RegistrationCounter_OfAStoredProfileIsNotSaidModified()
    {
        _server.On("GET regprofile", """{"data":[{"id":5,"slug":"salle12","mask":"S12-***","nextNumber":6}]}""")
            .On("PUT regprofile/5", """{"id":5,"slug":"salle12","mask":"S12-***","nextNumber":6}""");

        var alone = Run("fog", "registration", "set", "salle12", "--next", "40");
        var together = Run("fog", "registration", "set", "salle12", "--next", "40", "--deploy", "non");
        var json = Run("fog", "registration", "set", "salle12", "--next", "40", "--json");
        var same = Run("fog", "registration", "set", "salle12", "--next", "6");

        foreach (var result in new[] { alone, together, json })
        {
            Assert.Equal(ExitCodes.CompletedWithErrors, result.ExitCode);
            Assert.Contains("6", result.Errors, StringComparison.Ordinal);
            Assert.Contains("page web de FOG", result.Errors, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("modifié", alone.Output, StringComparison.Ordinal);
        Assert.Contains("modifié", together.Output, StringComparison.Ordinal);
        Assert.Contains("\"nextNumber\": 6", json.Output, StringComparison.Ordinal);
        Assert.Equal((ExitCodes.Success, string.Empty), (same.ExitCode, same.Errors));
    }

    // ----- API libre -----

    [Fact]
    public void Api_ReadsAndWritesAnything()
    {
        _server
            .On("GET host", """{"data":[{"id":12,"name":"PC-001","champ inconnu":true}]}""").On("GET setting/12", """{"id":12,"value":"1"}""")
            .On("PUT setting/12", """{"id":12,"value":"0"}""").On("DELETE host/12", "").On("POST host/12/task", """{"tasks":[]}""");
        var file = _directory.Write("corps.json", """{"value":"0"}""");

        var list = Run("fog", "api", "get", "host", "--filter", "name=PC-001");
        var one = Run("fog", "api", "get", "setting", "12");
        var put = Run("fog", "api", "put", "setting", "12", "--data", "@" + file);
        _host.StandardInput.Text = """{"taskTypeID":14}""";
        var post = Run("fog", "api", "POST", "host", "12", "task");
        var delete = Run("fog", "api", "delete", "host", "12");
        var invalid = Run("fog", "api", "put", "setting", "12", "--data", "{");
        var method = Run("fog", "api", "patch", "setting");

        Assert.Contains("champ inconnu", list.Output);
        Assert.Contains(_server.Requests, r => r.Query.Contains("filter=name=PC-001", StringComparison.Ordinal));
        Assert.Contains("\"value\": \"1\"", one.Output);
        Assert.Equal(ExitCodes.Success, put.ExitCode);
        Assert.Contains("\"0\"", _server.Requests.Single(r => r.Call == "PUT setting/12").Body);
        Assert.Equal(ExitCodes.Success, post.ExitCode);
        Assert.Contains("14", _server.Requests.Single(r => r.Call == "POST host/12/task").Body);
        Assert.Equal((ExitCodes.Success, string.Empty), (delete.ExitCode, delete.Output));
        Assert.Equal(ExitCodes.InvalidArguments, invalid.ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, method.ExitCode);
    }

    private CliResult Run(params string[] arguments) => _host.Run([.. arguments, "--server", FakeFogServer.Url, "--token-env", "FOG_JETON"]);

    private JsonDocument Body(string call) => JsonDocument.Parse(_server.Requests.First(r => r.Call == call).Body!);

    private FakeFogServer KnownHost(bool image = true)
    {
        var fields = """ "id":12,"name":"PC-001","imageID": """ + (image ? "2" : "0");
        return _server.On("GET host", "{\"data\":[{" + fields + "}]}").On("GET host/12", "{" + fields + "}").On("GET image/2", """{"id":2,"name":"Win11","isEnabled":true}""");
    }
}
