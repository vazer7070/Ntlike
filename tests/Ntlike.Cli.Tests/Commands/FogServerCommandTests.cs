using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Cli.Tests.Commands;

public sealed class FogServerCommandTests : IDisposable
{
    private const string Token = TestPresets.FogToken;

    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();
    private readonly FakeFogServer _server = new();

    public FogServerCommandTests() => _host.Services.AddSingleton<IFogClientFactory>(_server);

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
        _server.Dispose();
    }

    // ----- fog test -----

    [Fact]
    public void Test_ReportsVersionAndIdentityWithoutTheToken()
    {
        _server
            .On("GET system/info", """{"version":"1.8.1"}""")
            .On("GET whoami", $$$"""{"name":"ntlike","id":4,"apiToken":"autre-jeton","user":{"name":"admin","password":"motdepasse"},"scopes":["host.view","host.task"],"echo":"{{{Token}}}"}""");

        var text = _host.Run("fog", "test", PresetFile());
        var json = _host.Run("fog", "test", PresetFile(), "--json");

        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Contains("1.8.1", text.Output);
        Assert.Contains("jeton porteur accepté", text.Output);
        Assert.Contains("certificat vérifié par le système", text.Output);
        Assert.Contains("host.view, host.task", text.Output);
        Assert.Equal("Bearer " + Token, _server.Requests.First(r => r.Route == "whoami").Authorization);
        using var document = JsonDocument.Parse(json.Output);
        var root = document.RootElement;
        Assert.Equal(FakeFogServer.Url, root.GetProperty("server").GetString());
        Assert.Equal(FakeFogServer.Url + "/api/v1/", root.GetProperty("apiUrl").GetString());
        Assert.Equal("bearer", root.GetProperty("authentication").GetString());
        Assert.Equal("system", root.GetProperty("certificate").GetString());
        Assert.True(root.GetProperty("encrypted").GetBoolean());
        Assert.True(root.GetProperty("authenticated").GetBoolean());
        Assert.Equal("admin", root.GetProperty("identity").GetProperty("user.name").GetString());
        Assert.All([Token, "autre-jeton", "motdepasse"], s =>
        {
            Assert.DoesNotContain(s, text.All);
            Assert.DoesNotContain(s, json.All);
        });
    }

    [Fact]
    public void Test_TellsWhatASharedDockWouldDo()
    {
        _server.On("GET system/info", """{"version":"1.8.1"}""").On("GET whoami", """{"name":"ntlike"}""")
            .On("GET setting", """{"data":[{"id":1,"name":"FOG_HOST_IDENTIFY_SMBIOS","value":"log"}]}""");

        Assert.Contains("FOG_HOST_IDENTIFY_SMBIOS=log : un ordinateur neuf sur un dock connu est pris pour l'hôte de ce dock.", _host.Run("fog", "test", PresetFile()).Output);
        Assert.Contains("\"smbiosIdentity\": \"log\"", _host.Run("fog", "test", PresetFile(), "--json").Output);
    }

    [Fact]
    public void Test_WithoutToken_ChecksThePublicRouteOnly()
    {
        _server.On("GET system/info", """{"version":"1.8.1"}""");

        var result = _host.Run("fog", "test", "--server", "fog.exemple.local");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("aucune", result.Output);
        Assert.Equal(["GET system/info"], _server.Calls);
        Assert.Null(_server.Requests[0].Authorization);
    }

    [Fact]
    public void Test_AsksForTheTokenWithoutEchoingIt()
    {
        _server.On("GET system/info", """{"version":"1.8.1"}""").On("GET whoami", """{"name":"ntlike"}""");
        _host.Interactive = true;
        _host.Input.Add(Token);

        var result = _host.Run("fog", "test", "--server", FakeFogServer.Url);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Jeton d'API FOG", result.Output);
        Assert.Equal("Bearer " + Token, _server.Requests[^1].Authorization);
        Assert.DoesNotContain(Token, result.All);
    }

    [Fact]
    public void Test_RefusedToken_IsARemoteFailure()
    {
        _server
            .On("GET system/info", """{"version":"1.8.1"}""")
            .Fails("GET whoami", HttpStatusCode.Unauthorized, FogProblemCodes.AuthTokenExpired, "Token expired");

        var result = _host.Run("fog", "test", PresetFile());

        Assert.Equal(ExitCodes.RemoteServiceFailed, result.ExitCode);
        Assert.Contains("le jeton a expiré", result.Errors);
        Assert.DoesNotContain(Token, result.All);
        Assert.Empty(result.Output);
    }

    [Fact]
    public void Test_PageInsteadOfApi_ExplainsWhatToCheck()
    {
        _server.On("GET system/info", "<html><body>FOG</body></html>", mediaType: "text/html");

        var result = _host.Run("fog", "test", "--server", FakeFogServer.Url);

        Assert.Equal(ExitCodes.RemoteServiceFailed, result.ExitCode);
        Assert.Contains("FOG", result.Errors);
    }

    [Fact]
    public void Test_NoAnswer_IsARemoteFailureNotACancellation()
    {
        _server.On("GET system/info", () => throw new TaskCanceledException("délai", new TimeoutException()));
        var timeout = _host.Run("fog", "test", "--server", FakeFogServer.Url);
        Assert.Equal(ExitCodes.RemoteServiceFailed, timeout.ExitCode);
        Assert.Contains("n'a pas répondu en", timeout.Errors);
    }

    [Fact]
    public void Test_UnreachableServer_IsARemoteFailure()
    {
        _server.On("GET system/info", () => throw new HttpRequestException("Hôte inconnu."));
        var result = _host.Run("fog", "test", "--server", FakeFogServer.Url);
        Assert.Equal(ExitCodes.RemoteServiceFailed, result.ExitCode);
        Assert.Contains("Connexion impossible", result.Errors);
        Assert.Contains("Hôte inconnu.", result.Errors);
    }

    // ----- Connexion -----

    [Fact]
    public void Connection_RequiresAPresetOrAServer()
    {
        var nothing = _host.Run("fog", "images");
        var notFog = _host.Run("fog", "images", _directory.Save(TestPresets.Simple(), "simple.ntlike.json"));

        Assert.Equal(ExitCodes.InvalidArguments, nothing.ExitCode);
        Assert.Contains("--server", nothing.Errors);
        Assert.Equal(ExitCodes.InvalidArguments, notFog.ExitCode);
        Assert.Contains("n'indique pas de serveur FOG", notFog.Errors);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Connection_TokenComesFromAnEnvironmentVariable()
    {
        _server.On("GET image", """{"data":[]}""");
        var missing = _host.Run("fog", "images", "--server", FakeFogServer.Url, "--token-env", "FOG_JETON");
        _host.Host.Variables["FOG_JETON"] = Token;
        var found = _host.Run("fog", "images", "--server", FakeFogServer.Url, "--token-env", "FOG_JETON");
        var none = _host.Run("fog", "images", "--server", FakeFogServer.Url);

        Assert.Equal(ExitCodes.ValidationFailed, missing.ExitCode);
        Assert.Contains("FOG_JETON", missing.Errors);
        Assert.Equal(ExitCodes.Success, found.ExitCode);
        Assert.Equal("Bearer " + Token, Assert.Single(_server.Requests).Authorization);
        Assert.Equal(ExitCodes.InvalidArguments, none.ExitCode);
        Assert.Contains("--token-env", none.Errors);
        Assert.All([missing, found, none], r => Assert.DoesNotContain(Token, r.All));
    }

    [Fact]
    public void Connection_LegacyTokensNeedBothVariables()
    {
        _server.On("GET image", """{"data":[]}""");
        _host.Host.Variables["GLOBAL"] = "jeton-global";
        _host.Host.Variables["UTILISATEUR"] = "jeton-utilisateur";

        var alone = _host.Run("fog", "images", "--server", FakeFogServer.Url, "--user-token-env", "UTILISATEUR");
        var both = _host.Run("fog", "images", "--server", FakeFogServer.Url, "--token-env", "GLOBAL", "--user-token-env", "UTILISATEUR");

        Assert.Equal(ExitCodes.InvalidArguments, alone.ExitCode);
        Assert.Equal(ExitCodes.Success, both.ExitCode);
        Assert.IsType<FogLegacyTokenCredentials>(_server.Options!.Credentials);
        Assert.DoesNotContain("jeton-global", both.All);
        Assert.DoesNotContain("jeton-utilisateur", both.All);
    }

    [Fact]
    public void Connection_HttpIsRefusedUnlessAllowed()
    {
        _server.On("GET image", """{"data":[]}""");
        _host.Host.Variables["FOG_JETON"] = Token;
        string[] arguments = ["fog", "images", "--server", "http://fog.exemple.local/fog", "--token-env", "FOG_JETON"];

        var refused = _host.Run(arguments);
        var allowed = _host.Run([.. arguments, "--allow-http", "--json"]);

        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
        Assert.Contains("--allow-http", refused.Errors);
        Assert.Equal(ExitCodes.Success, allowed.ExitCode);
        Assert.Contains("en clair", allowed.Errors);
        Assert.Equal("[]", allowed.Output.Trim());
    }

    [Fact]
    public void Connection_PinsTheAuthorityOfThePresetOrOfTheOption()
    {
        _server.On("GET system/info", """{"version":"1.8.1"}""").On("GET whoami", "{}");
        var fingerprint = WriteAuthority("certificats/ca.der");
        var preset = FogPreset();
        preset.Deployment.Fog.CaCertificatePath = @"{preset}\certificats\ca.der";

        var fromPreset = _host.Run("fog", "test", _directory.Save(preset), "--json");
        var pinned = _server.Options!.EffectivePinnedFingerprint;
        var fromOption = _host.Run("fog", "test", _directory.Save(preset), "--ca-fingerprint", new string('A', 64), "--json");
        var invalid = _host.Run("fog", "test", _directory.Save(preset), "--ca-fingerprint", "AB:CD");

        Assert.Equal(ExitCodes.Success, fromPreset.ExitCode);
        Assert.Contains("\"certificate\": \"pinned\"", fromPreset.Output);
        Assert.Equal(fingerprint, pinned, ignoreCase: true);
        Assert.Equal(ExitCodes.Success, fromOption.ExitCode);
        Assert.Equal(new string('a', 64), _server.Options!.PinnedCaFingerprint, ignoreCase: true);
        Assert.Null(_server.Options.PinnedCaCertificate);
        Assert.Equal(ExitCodes.InvalidArguments, invalid.ExitCode);
        Assert.Contains("SHA-256", invalid.Errors);
    }

    [Fact]
    public void Connection_IncompletePreset_IsAValidationError()
    {
        var preset = FogPreset();
        preset.Deployment.Fog.AuthMode = FogAuthMode.OAuthClientCredentials;

        var result = _host.Run("fog", "images", _directory.Save(preset));

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("OAuth", result.Errors);
    }

    // ----- fog images, fog hosts -----

    [Fact]
    public void Images_ReadsEveryPage()
    {
        _server
            .On("GET image", """{"data":[{"id":2,"name":"Win11-Ref","path":"Win11Ref","osID":10,"imageTypeID":1,"format":"5","isEnabled":true,"protected":true}],"page":{"start":0,"length":1000,"returned":1},"links":{"next":"/fog/api/v1/image?start=1&length=1000"}}""")
            .On("GET image", """{"data":[{"id":1,"name":"Atelier","osID":9,"isEnabled":false}],"page":{"start":1,"length":1000,"returned":1},"links":{"next":null}}""");

        var text = _host.Run("fog", "images", PresetFile());

        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.True(text.Output.IndexOf("Atelier", StringComparison.Ordinal) < text.Output.IndexOf("Win11-Ref", StringComparison.Ordinal));
        Assert.Contains("active, protégée", text.Output);
        Assert.Contains("désactivée", text.Output);
        Assert.Contains("un disque, redimensionnable", text.Output);
        Assert.Contains("2 image(s).", text.Output);
        Assert.Equal(["start=0&length=1000", "start=1&length=1000"], _server.Requests.Select(r => r.Query));
    }

    [Fact]
    public void Images_AServerThatIgnoresTheOffsetDoesNotLoop()
    {
        _server.On("GET image", """{"data":[{"id":1,"name":"Atelier"}],"links":{"next":"/fog/api/v1/image?start=0"}}""");

        var result = _host.Run("fog", "images", PresetFile(), "--json");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(2, _server.Requests.Count);
        using var document = JsonDocument.Parse(result.Output);
        Assert.Equal(1, document.RootElement.GetArrayLength());
    }

    [Fact]
    public void Images_JsonAndSearch()
    {
        _server.On("GET image", """{"data":[{"id":2,"name":"Win11-Réf","path":"Win11Ref","osID":10,"imageTypeID":1,"imagePartitionTypeID":1,"format":"5","isEnabled":true},{"id":1,"name":"Atelier"}]}""");

        var result = _host.Run("fog", "images", PresetFile(), "--search", "win11-ref", "--json");
        var nothing = _host.Run("fog", "images", PresetFile(), "--search", "absent");

        using var document = JsonDocument.Parse(result.Output);
        var image = Assert.Single(document.RootElement.EnumerateArray());
        Assert.Equal(2, image.GetProperty("id").GetInt32());
        Assert.Equal("Windows 11", image.GetProperty("os").GetString());
        Assert.Equal(10, image.GetProperty("osId").GetInt32());
        Assert.Equal("Partclone Zstd", image.GetProperty("format").GetString());
        Assert.True(image.GetProperty("enabled").GetBoolean());
        Assert.Contains("Aucune image.", nothing.Output);
    }

    [Fact]
    public void Hosts_ByMacAddress()
    {
        _server
            .On("GET macaddressassociation", """{"data":[{"id":9,"hostID":12,"mac":"aa:bb:cc:dd:ee:ff","pending":false}]}""")
            .On("GET host/12", """{"id":12,"name":"PC-001","primac":"aa:bb:cc:dd:ee:ff","macs":["aa:bb:cc:dd:ee:ff"],"imageID":2,"imagename":"Win11-Ref","ip":"10.0.0.12"}""");

        var text = _host.Run("fog", "hosts", PresetFile(), "--mac", "AA-BB-CC-DD-EE-FF");
        var json = _host.Run("fog", "hosts", PresetFile(), "--mac", "aabbccddeeff", "--json");

        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Contains("PC-001", text.Output);
        Assert.Contains("Win11-Ref", text.Output);
        Assert.Equal("filter=mac=aa:bb:cc:dd:ee:ff", _server.Requests[0].Query);
        using var document = JsonDocument.Parse(json.Output);
        var host = Assert.Single(document.RootElement.EnumerateArray());
        Assert.Equal(12, host.GetProperty("id").GetInt32());
        Assert.Equal("aa:bb:cc:dd:ee:ff", host.GetProperty("primaryMac").GetString());
        Assert.Equal("Win11-Ref", host.GetProperty("image").GetString());
    }

    [Fact]
    public void Hosts_UnknownOrInvalidMacAddress()
    {
        _server.On("GET macaddressassociation", """{"data":[]}""");

        var unknown = _host.Run("fog", "hosts", PresetFile(), "--mac", "AA-BB-CC-DD-EE-FF", "--json");
        var invalid = _host.Run("fog", "hosts", PresetFile(), "--mac", "AA-BB");
        var both = _host.Run("fog", "hosts", PresetFile(), "--mac", "AA-BB-CC-DD-EE-FF", "--search", "x");

        Assert.Equal(ExitCodes.Success, unknown.ExitCode);
        Assert.Equal("[]", unknown.Output.Trim());
        Assert.Equal(ExitCodes.InvalidArguments, invalid.ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, both.ExitCode);
    }

    [Fact]
    public void Hosts_SearchIsDoneByTheServer()
    {
        _server
            .On("GET host/search/PC-", """{"data":[{"id":2,"name":"PC-002","pending":true},{"id":1,"name":"PC-001","imageID":7}]}""")
            .On("GET host", """{"data":[{"id":1,"name":"PC-001"}]}""");

        var search = _host.Run("fog", "hosts", PresetFile(), "--search", "PC-");
        var all = _host.Run("fog", "hosts", PresetFile());

        Assert.Contains("à approuver", search.Output);
        Assert.Contains("n° 7", search.Output);
        Assert.Contains("2 hôte(s).", search.Output);
        Assert.Contains("1 hôte(s).", all.Output);
    }

    // ----- fog task -----

    [Fact]
    public void TaskList_ShowsActiveTasksWithHostNames()
    {
        _server
            .On("GET task/current", """{"data":[{"id":45,"hostID":12,"stateID":3,"typeID":1,"pct":37,"createdTime":"2026-12-22 08:15:00"},{"id":46,"hostID":13,"stateID":1,"typeID":2}]}""")
            .On("GET host", """{"data":[{"id":12,"name":"PC-001"},{"id":12,"name":"PC-001"}]}""");

        var text = _host.Run("fog", "task", "list", "--preset", PresetFile());
        var json = _host.Run("fog", "task", "list", "-p", PresetFile(), "--json");

        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Contains("PC-001", text.Output);
        Assert.Contains("37 %", text.Output);
        Assert.Contains("n° 13", text.Output);
        Assert.Contains("en file d'attente", text.Output);
        using var document = JsonDocument.Parse(json.Output);
        var first = document.RootElement[0];
        Assert.Equal("inProgress", first.GetProperty("state").GetString());
        Assert.Equal("deploy", first.GetProperty("type").GetString());
        Assert.Equal("PC-001", first.GetProperty("host").GetString());
        Assert.Equal(37, first.GetProperty("percent").GetInt32());
    }

    [Fact]
    public void TaskList_WorksWithoutTheRightToReadHosts()
    {
        _server
            .On("GET task/current", """{"data":[{"id":45,"hostID":12,"stateID":3,"typeID":1}]}""")
            .Fails("GET host", HttpStatusCode.Forbidden, "auth.forbidden", "host.view");
        var some = _host.Run("fog", "task", "list", "--preset", PresetFile());
        Assert.Equal(ExitCodes.Success, some.ExitCode);
        Assert.Contains("n° 12", some.Output);
    }

    [Fact]
    public void TaskShow_DescribesTheTask()
    {
        _server
            .On("GET task/45", """{"id":45,"name":"Déploiement","hostID":12,"imageID":2,"stateID":3,"typeID":17,"pct":80,"timeElapsed":"00:04:10","timeRemaining":"00:01:02","dataCopied":"8.1 GiB","dataTotal":"10 GiB"}""")
            .On("GET host/12", """{"id":12,"name":"PC-001"}""")
            .On("GET image/2", """{"id":2,"name":"Win11-Ref"}""");

        var text = _host.Run("fog", "task", "show", "45", "--preset", PresetFile());
        var missing = _host.Run("fog", "task", "show", "99", "--preset", PresetFile());

        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Contains("PC-001 (n° 12)", text.Output);
        Assert.Contains("Win11-Ref (n° 2)", text.Output);
        Assert.Contains("en cours (80 %)", text.Output);
        Assert.Contains("8.1 GiB sur 10 GiB", text.Output);
        Assert.Equal(ExitCodes.RemoteServiceFailed, missing.ExitCode);
        Assert.Contains("introuvable", missing.Errors);
    }

    [Fact]
    public void Deploy_CreatesTheTaskOfTheNamedHost()
    {
        HostAndImage().On("GET task/current", """{"data":[]}""").On("POST host/12/task", """{"tasks":[{"id":45}]}""", HttpStatusCode.Created);

        var result = _host.Run("fog", "task", "deploy", "PC-001", "--preset", PresetFile(), "--yes", "--no-snapins", "--no-wol", "--shutdown", "--name", "Salle 3");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Tâche n° 45 créée", result.Output);
        Assert.Single(result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        using var body = JsonDocument.Parse(_server.Requests.Single(r => r.Method == "POST").Body!);
        Assert.Equal(FogTaskTypes.DeployNoSnapins, body.RootElement.GetProperty("taskTypeID").GetInt32());
        Assert.Equal("Salle 3", body.RootElement.GetProperty("taskName").GetString());
        Assert.True(body.RootElement.GetProperty("shutdown").GetBoolean());
        Assert.False(body.RootElement.GetProperty("wol").GetBoolean());
        Assert.DoesNotContain(Token, result.All);
    }

    [Fact]
    public void Capture_AsksForConfirmation()
    {
        HostAndImage().On("GET task/current", """{"data":[]}""").On("POST host/12/task", """{"tasks":[{"id":46}]}""", HttpStatusCode.Created);
        string[] arguments = ["fog", "task", "capture", "PC-001", "--preset", PresetFile()];

        var refused = _host.Run(arguments);
        var requestsWithoutConsole = _server.Requests.Count;
        _host.Interactive = true;
        _host.Input.Add("n");
        var declined = _host.Run(arguments);
        _host.Input[0] = "o";
        var accepted = _host.Run(arguments);

        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
        Assert.Contains("--yes", refused.Errors);
        Assert.Equal(0, requestsWithoutConsole);
        Assert.Equal(ExitCodes.Cancelled, declined.ExitCode);
        Assert.Contains("rien n'a été créé", declined.Errors);
        Assert.Contains("sera remplacé par le disque de PC-001", declined.Output);
        Assert.Equal(ExitCodes.Success, accepted.ExitCode);
        Assert.Contains("(capture)", accepted.Output);
        Assert.Single(_server.Requests, r => r.Method == "POST");
    }

    /// <summary>FOG ignore l'image d'une tâche d'hôte : elle devient celle de l'hôte, et la confirmation le dit.</summary>
    [Fact]
    public void Capture_WithAnotherImage_ChangesTheHostFirst()
    {
        HostAndImage().On("GET image", """{"data":[{"id":8,"name":"Autre"}]}""").On("GET image/8", """{"id":8,"name":"Autre","isEnabled":true}""")
            .On("GET task/current", """{"data":[]}""").On("PUT host/12", """{"id":12,"imageID":8}""")
            .On("POST host/12/task", """{"tasks":[{"id":46}]}""", HttpStatusCode.Created).On("GET task/46", """{"id":46,"imageID":8}""");
        _host.Interactive = true;
        _host.Input.Add("o");

        var result = _host.Run("fog", "task", "capture", "PC-001", "--image", "Autre", "--preset", PresetFile());

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Contains("image Autre (n° 8) au lieu de ", result.Output);
        Assert.Contains("Autre (n° 8) devient l'image de l'hôte dans FOG.", result.Output);
        Assert.Contains("le contenu de l'image Autre (n° 8) sera remplacé par le disque de PC-001.", result.Output);
        Assert.Equal(["PUT host/12", "POST host/12/task"], _server.Calls.Where(c => !c.StartsWith("GET", StringComparison.Ordinal)));
    }

    [Fact]
    public void Create_ExplainsWhatPreventsTheTask()
    {
        _server
            .On("GET host", """{"data":[{"id":13,"name":"PC-002"}]}""")
            .On("GET host", """{"data":[]}""");
        var withoutImage = _host.Run("fog", "task", "deploy", "PC-002", "--preset", PresetFile(), "--yes");
        var unknown = _host.Run("fog", "task", "deploy", "PC-404", "--preset", PresetFile(), "--yes");

        Assert.Equal(ExitCodes.RemoteServiceFailed, withoutImage.ExitCode);
        Assert.Contains("n'a pas d'image associée", withoutImage.Errors);
        Assert.Equal(ExitCodes.RemoteServiceFailed, unknown.ExitCode);
        Assert.Contains("Aucun hôte FOG ne correspond à « PC-404 »", unknown.Errors);
        Assert.DoesNotContain(_server.Requests, r => r.Method == "POST");
    }

    [Fact]
    public void Create_HostAlreadyBusy_IsReported()
    {
        HostAndImage().On("GET task/current", """{"data":[{"id":44,"hostID":12,"stateID":3}]}""");
        var result = _host.Run("fog", "task", "deploy", "12", "--preset", PresetFile(), "--yes");
        Assert.Equal(ExitCodes.RemoteServiceFailed, result.ExitCode);
        Assert.Contains("n° 44", result.Errors);
    }

    [Fact]
    public void Deploy_WaitReportsTheOutcome()
    {
        HostAndImage()
            .On("GET task/current", """{"data":[]}""")
            .On("POST host/12/task", """{"tasks":[{"id":45}]}""", HttpStatusCode.Created)
            .On("GET task/45", """{"id":45,"hostID":12,"stateID":1,"typeID":1}""")
            .On("GET task/45", """{"id":45,"hostID":12,"stateID":3,"typeID":1,"pct":50,"dataCopied":"5 GiB","dataTotal":"10 GiB"}""")
            .On("GET task/45", """{"id":45,"hostID":12,"stateID":3,"typeID":1,"pct":50,"dataCopied":"5 GiB","dataTotal":"10 GiB"}""")
            .On("GET task/45", """{"id":45,"hostID":12,"stateID":4,"typeID":1,"pct":100}""");

        var result = _host.Run("fog", "task", "deploy", "PC-001", "--preset", PresetFile(), "--yes", "--wait", "--json");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        using var document = JsonDocument.Parse(result.Output);
        Assert.Equal("completed", document.RootElement.GetProperty("outcome").GetString());
        Assert.Equal("complete", document.RootElement.GetProperty("state").GetString());
        Assert.Equal("PC-001", document.RootElement.GetProperty("host").GetString());
        Assert.Contains("50 %, 5 GiB sur 10 GiB", result.Errors);
        Assert.Equal(3, result.Errors.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Theory]
    [InlineData(5, "a été annulée")]
    [InlineData(6, "est en échec")]
    public void Wait_AnUnsuccessfulTaskFailsTheCommand(int state, string expected)
    {
        _server.On("GET task/45", $$"""{"id":45,"hostID":12,"stateID":{{state}},"typeID":1}""");
        var result = _host.Run("fog", "task", "wait", "45", "--preset", PresetFile());
        Assert.Equal(ExitCodes.RemoteServiceFailed, result.ExitCode);
        Assert.Contains(expected, result.Errors);
    }

    [Fact]
    public async Task Wait_InterruptedByTheUser_LeavesTheTaskRunning()
    {
        using var cancellation = new CancellationTokenSource();
        _server.On("GET task/45", """{"id":45,"hostID":12,"stateID":3,"typeID":1}""");
        _server.BeforeResponse = _ =>
        {
            if (_server.Requests.Count == 2)
            {
                cancellation.Cancel();
            }
        };

        var result = await _host.RunAsync(cancellation.Token, "fog", "task", "wait", "45", "--preset", PresetFile());

        Assert.Equal(ExitCodes.Cancelled, result.ExitCode);
        Assert.Contains("La tâche n° 45 continue", result.All);
        Assert.Contains($"ntlike fog task cancel 45 --preset {CommandLine.Quote(PresetFile())}\n", result.All);
        Assert.DoesNotContain(_server.Requests, r => r.Method == "DELETE");
    }

    /// <summary>La commande proposée s'adresse au même serveur ; ni les jetons ni les identifiants d'une adresse n'y figurent.</summary>
    [Fact]
    public void FollowUpCommand_RepeatsTheConnectionOptions()
    {
        var settings = new FogTaskWaitCommand.Settings { Server = "https://admin:motdepasse@fog.exemple.local/fog/management", TokenVariable = "FOG_JETON" };
        Assert.Equal($"ntlike fog task cancel 45 --server {FakeFogServer.Url} --token-env FOG_JETON", settings.FollowUp("fog task cancel 45"));
    }

    [Fact]
    public void Cancel_ByNumberOrByHost()
    {
        HostAndImage()
            .On("DELETE task/45/cancel", "{}")
            .Fails("DELETE host/12/cancel", HttpStatusCode.Conflict, FogProblemCodes.RequestConflict, "no active task");

        var byNumber = _host.Run("fog", "task", "cancel", "45", "--preset", PresetFile());
        var byHost = _host.Run("fog", "task", "cancel", "--host", "PC-001", "--preset", PresetFile());
        var json = _host.Run("fog", "task", "cancel", "--host", "PC-001", "--preset", PresetFile(), "--json");
        var neither = _host.Run("fog", "task", "cancel", "--preset", PresetFile());
        var both = _host.Run("fog", "task", "cancel", "45", "--host", "PC-001", "--preset", PresetFile());

        Assert.Equal(ExitCodes.Success, byNumber.ExitCode);
        Assert.Contains("Annulation acceptée", byNumber.Output);
        Assert.Equal(ExitCodes.Success, byHost.ExitCode);
        Assert.Contains("Rien à annuler", byHost.Output);
        Assert.Contains("\"cancelled\": false", json.Output);
        Assert.Equal(ExitCodes.InvalidArguments, neither.ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, both.ExitCode);
    }

    private FakeFogServer HostAndImage() => _server
        .On("GET host", """{"data":[{"id":12,"name":"PC-001","primac":"aa:bb:cc:dd:ee:ff","imageID":2}]}""")
        .On("GET host/12", """{"id":12,"name":"PC-001","primac":"aa:bb:cc:dd:ee:ff","imageID":2}""")
        .On("GET image/2", """{"id":2,"name":"Win11-Ref","isEnabled":true}""");

    private string PresetFile() => _directory.Save(FogPreset());

    private static Preset FogPreset()
    {
        var preset = TestPresets.WithSecrets();
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.ServerUrl = FakeFogServer.Url;
        preset.Deployment.Fog.ApiToken = SecretValue.FromPlain(Token);
        return preset;
    }

    /// <summary>Écrit une autorité de certification et retourne son empreinte SHA-256.</summary>
    private string WriteAuthority(string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=FOG de test", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var path = _directory.File(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Cert));
        return Convert.ToHexString(SHA256.HashData(certificate.RawData));
    }
}
