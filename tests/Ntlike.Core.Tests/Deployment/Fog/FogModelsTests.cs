using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Deployment.Fog;

public class FogModelsTests
{
    [Fact]
    public void Host_IsReadWithExactFieldNames_AndTolerantValues()
    {
        var host = FogJson.Deserialize<FogHost>(
            """
            {"id":"7","name":"PC07","description":"","ip":"10.0.0.7","imageID":"3","imagename":"Win11","building":"0",
             "useAD":"1","ADDomain":"corp.example","ADOU":"OU=Postes","ADUser":"svc","pending":"0","enforce":"1",
             "printerLevel":"","hardwareModelID":null,"primac":"00:11:22:33:44:55",
             "macs":[{"mac":"00:11:22:33:44:55"},{"mac":"AA:BB:CC:DD:EE:FF"}],"customField":{"x":1}}
            """)!;

        Assert.Equal(7, host.Id);
        Assert.Equal(3, host.ImageId);
        Assert.True(host.HasImage);
        Assert.Equal("1", host.UseAd);
        Assert.Equal("OU=Postes", host.AdOu);
        Assert.False(host.Pending);
        Assert.True(host.Enforce);
        Assert.Null(host.PrinterLevel);
        Assert.Equal("0", host.Building);
        Assert.Equal(["00:11:22:33:44:55", "AA:BB:CC:DD:EE:FF"], host.Macs!);
        Assert.True(host.Extra!.ContainsKey("customField"));
    }

    [Theory]
    [InlineData("""["00:11:22:33:44:55","aa:bb:cc:dd:ee:ff"]""")]
    [InlineData("\"00:11:22:33:44:55|aa:bb:cc:dd:ee:ff\"")]
    [InlineData("\"00:11:22:33:44:55, aa:bb:cc:dd:ee:ff\"")]
    public void Host_MacList_AcceptsServerShapes(string macs)
    {
        var host = FogJson.Deserialize<FogHost>($$"""{"id":1,"macs":{{macs}}}""")!;

        Assert.Equal(["00:11:22:33:44:55", "aa:bb:cc:dd:ee:ff"], host.Macs!);
    }

    [Fact]
    public void Task_IsReadWithNullDates_AndNumericStrings()
    {
        var task = FogJson.Deserialize<FogTask>(
            """
            {"id":41,"name":"Deploy Task","hostID":"5","stateID":"3","typeID":"1","imageID":"3","createdTime":"2026-12-21 08:00:00",
             "checkInTime":"0000-00-00 00:00:00","scheduledStartTime":"","isForced":"0","pct":"42","percent":"42.00","bpm":"1.2GB",
             "timeElapsed":"00:01:00","timeRemaining":"00:02:00","dataCopied":"1.0GB","dataTotal":"3.0GB","storagegroupID":"1",
             "storagenodeID":"1","shutdown":"0","passreset":"","isDebug":"0","wol":"1"}
            """)!;

        Assert.Equal(41, task.Id);
        Assert.Equal(5, task.HostId);
        Assert.Equal(FogTaskStates.InProgress, task.StateId);
        Assert.Equal(42, task.Pct);
        Assert.Equal("42.00", task.Percent);
        Assert.Null(task.CheckInTime);
        Assert.Null(task.ScheduledStartTime);
        Assert.NotNull(task.CreatedTime);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero), task.CreatedTime);
        Assert.False(task.IsForced);
        Assert.True(task.Wol);
        Assert.True(FogTaskStates.IsActive(task.StateId));
        Assert.Equal("en cours", FogTaskStates.Describe(task.StateId));
    }

    [Theory]
    [InlineData("""{"id":1,"isEnabled":true,"protected":false,"compress":6}""", true, false, 6)]
    [InlineData("""{"id":1,"isEnabled":"1","protected":"0","compress":"19"}""", true, false, 19)]
    [InlineData("""{"id":1,"isEnabled":1,"protected":"yes","compress":""}""", true, true, null)]
    [InlineData("""{"id":1,"isEnabled":"0","protected":"","compress":null}""", false, null, null)]
    public void Image_BooleansAndIntegers_AreTolerant(string json, bool? enabled, bool? isProtected, int? compress)
    {
        var image = FogJson.Deserialize<FogImage>(json)!;

        Assert.Equal(enabled, image.IsEnabled);
        Assert.Equal(isProtected, image.Protected);
        Assert.Equal(compress, image.Compress);
    }

    [Fact]
    public void Serialization_UsesExactNames_AndOmitsNulls()
    {
        var json = FogJson.Serialize(new FogImage { Name = "Win11 « Pro »", OsId = FogOperatingSystems.Windows11, IsEnabled = true });

        Assert.Equal("""{"name":"Win11 « Pro »","osID":10,"isEnabled":true}""", json);
        Assert.Contains("\n", FogJson.Serialize(new FogGroup { Name = "A" }, indented: true), StringComparison.Ordinal);
    }

    [Fact]
    public void Constants_MatchVerifiedIdentifiers()
    {
        Assert.Equal((1, 2, 8, 17), (FogTaskTypes.Deploy, FogTaskTypes.Capture, FogTaskTypes.Multicast, FogTaskTypes.DeployNoSnapins));
        Assert.Equal((1, 2, 3, 4, 5, 6), (FogTaskStates.Queued, FogTaskStates.CheckedIn, FogTaskStates.InProgress, FogTaskStates.Complete, FogTaskStates.Cancelled, FogTaskStates.Failed));
        Assert.Equal((9, 10, 11), (FogOperatingSystems.Windows10, FogOperatingSystems.Windows11, FogOperatingSystems.WindowsServer));
        Assert.Equal(4, FogImagePartitionTypes.PartitionOnly(2));
        Assert.Equal("5", FogImageFormats.PartcloneZstd);
        Assert.False(FogTaskStates.IsActive(FogTaskStates.Complete));
        Assert.True(FogTaskStates.IsFinished(FogTaskStates.Failed));
        Assert.False(FogTaskStates.IsFinished(null));
    }

    [Fact]
    public void Query_EncodesFilterAsSingleParameter()
    {
        var query = new FogQuery { Start = 50, Length = 25, Sort = "-id", Fields = "id,name" }.Where("name", "PC 01").Where("imageID", "3,4");

        Assert.Equal("filter=name%3DPC%2001%26imageID%3D3%2C4&start=50&length=25&sort=-id&fields=id%2Cname", query.ToQueryString());
        Assert.Equal(string.Empty, new FogQuery().ToQueryString());
    }

    // ----- Erreurs (RFC 9457) -----

    [Fact]
    public void Problem_IsParsedFromBodyAndHeaders()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
        response.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Bearer", "error=\"insufficient_scope\", scope=\"task.write\""));
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));

        var error = FogApiException.FromResponse(
            HttpStatusCode.Forbidden,
            """{"type":"about:blank","title":"Forbidden","status":403,"detail":"Insufficient scope.","instance":"urn:fog:request:9f2c","code":"auth.forbidden"}""",
            response.Headers);

        Assert.Equal(FogProblemCodes.AuthForbidden, error.Code);
        Assert.Equal("9f2c", error.RequestId);
        Assert.Equal("task.write", error.RequiredScope);
        Assert.Equal(TimeSpan.FromSeconds(30), error.RetryAfter);
        Assert.Equal("about:blank", error.ProblemType);
        Assert.Contains("task.write", error.Message, StringComparison.Ordinal);
        Assert.Contains("urn:fog:request:9f2c", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"error":"invalid_scope","error_description":"Scope not allowed."}""", "invalid_scope", "Scope not allowed.")]
    [InlineData("""{"error":"resource.duplicate","code":"resource.duplicate","title":"Conflict"}""", "resource.duplicate", null)]
    [InlineData("""{"error":"Host already exists"}""", null, "Host already exists")]
    [InlineData("<html>Internal Server Error</html>", null, "<html>Internal Server Error</html>")]
    [InlineData("", null, null)]
    public void Problem_LegacyAndOAuthShapes_AreMapped(string body, string? code, string? detail)
    {
        var error = FogApiException.FromResponse(HttpStatusCode.Conflict, body);

        Assert.Equal(code, error.Code);
        Assert.Equal(detail, error.Detail);
        Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);
        Assert.True(error.IsConflict);
    }

    [Fact]
    public void Problem_ServerError_IsExplained()
    {
        var error = FogApiException.FromResponse(HttpStatusCode.InternalServerError, """{"title":"Internal Server Error","status":500,"code":"server.internal","instance":"urn:fog:request:1"}""");

        Assert.Contains("erreur interne du serveur", error.Message, StringComparison.Ordinal);
        Assert.False(error.IsRetryable);
    }

    // ----- Requêtes -----

    [Fact]
    public void HostRegistration_Validate_ReportsAllProblemsInFrench()
    {
        var errors = new FogHostRegistration { Name = "NOM TROP LONG POUR FOG", Macs = ["xx"], UseAd = true }.Validate();

        Assert.Equal(3, errors.Count);
        Assert.Contains(errors, e => e.Contains("15 caractères", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("MAC invalide", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("ADDomain", StringComparison.Ordinal));
        Assert.Contains(new FogHostRegistration { Name = "PC01", Macs = [] }.Validate(), e => e.Contains("Au moins une adresse MAC", StringComparison.Ordinal));
    }

    [Fact]
    public void HostUpdate_InvalidName_Throws()
    {
        Assert.Throws<ArgumentException>(() => new FogHostUpdate { Name = "PC 01" }.ToJson(SecretResolver.Basic));
        var json = new FogHostUpdate { Macs = ["00-11-22-33-44-55"], UseAd = false }.ToJson(SecretResolver.Basic).ToJsonString();
        Assert.Equal("""{"useAD":"0","macs":["00:11:22:33:44:55"]}""", json);
    }

    [Fact]
    public void ImageDefinition_FromOptions_DerivesSafeDefaults()
    {
        var definition = FogImageDefinition.FromOptions(new FogOptions(), "Préset Équipe Comptabilité très long pour un nom d'image FOG", build: 19045);

        Assert.Equal(FogImageDefinition.MaxNameLength, definition.Name!.Length);
        Assert.Equal(FogOperatingSystems.Windows10, definition.OsId);
        Assert.True(FogImageDefinition.IsValidPath(definition.Path!));
        Assert.DoesNotContain(definition.Path!, c => c > 127 || c == ' ');
        Assert.StartsWith("Preset-Equipe-Comptabilite", definition.Path, StringComparison.Ordinal);
        Assert.Empty(definition.ValidateForCreate());
        Assert.Equal(FogOperatingSystems.WindowsServer, FogImageDefinition.FromOptions(new FogOptions { ImageName = "Srv" }, "p", 26100, isServer: true).OsId);
        Assert.Equal(7, FogImageDefinition.FromOptions(new FogOptions { OsId = 7 }, "p").OsId);
    }

    [Theory]
    [InlineData("Win11", true)]
    [InlineData("parc/win11", true)]
    [InlineData("..", false)]
    [InlineData("a/../b", false)]
    [InlineData(".chunks", false)]
    [InlineData("a\tb", false)]
    [InlineData("", false)]
    public void ImageDefinition_PathRule(string path, bool valid) => Assert.Equal(valid, FogImageDefinition.IsValidPath(path));

    [Fact]
    public void ImageDefinition_ValidateForCreate_ListsMissingFields()
    {
        var errors = new FogImageDefinition { Name = new string('x', 41), Path = "..", Compress = 30 }.ValidateForCreate();

        Assert.Equal(6, errors.Count);
    }

    [Fact]
    public void TaskRequest_SingleSnapin_IsSentAsIdentifier()
    {
        var json = new FogTaskRequest { TaskTypeId = FogTaskTypes.SingleSnapin, DeploySnapinId = 4, DeployAllSnapins = true, Shutdown = true }.ToJson().ToJsonString();

        Assert.Equal("""{"taskTypeID":13,"shutdown":true,"deploySnapins":4}""", json);
    }

    [Fact]
    public void GroupTaskRequest_ReplaceConflicts()
    {
        var json = new FogGroupTaskRequest { TaskTypeId = FogTaskTypes.Multicast, Conflicts = FogGroupTaskConflicts.Replace, SplitByStorageGroup = true, DeployAllSnapins = true }.ToJson().ToJsonString();

        Assert.Equal("""{"taskTypeID":8,"conflicts":"replace","splitByStorageGroup":true,"deploySnapins":true}""", json);
    }

    [Fact]
    public void WimbootScript_UsesFogWimbootAndEndsWithBootOrMenu()
    {
        var script = FogIpxe.WimbootScript("http://${fog-ip}/fog/ntlike/");

        Assert.Equal(
            "kernel ${boot-url}/service/ipxe/wimboot\n"
            + "initrd http://${fog-ip}/fog/ntlike/BCD BCD\n"
            + "initrd http://${fog-ip}/fog/ntlike/boot.sdi boot.sdi\n"
            + "initrd http://${fog-ip}/fog/ntlike/boot.wim boot.wim\n"
            + "boot || goto MENU\n",
            script);
        Assert.StartsWith("kernel ${boot-url}/service/ipxe/wimboot\ninitrd ${boot-url}/ntlike/BCD BCD\n", FogIpxe.WimbootScript(), StringComparison.Ordinal);
        Assert.True(FogIpxe.EndsWithBootOrMenu(script));
        Assert.DoesNotContain(script, c => c > 127 || c == '\r');
    }

    [Theory]
    [InlineData("${boot-url}/ntlike", true)]
    [InlineData("https://fog.local/fog/ntlike", true)]
    [InlineData("http://10.0.0.1/ntlike", true)]
    [InlineData("ftp://fog/ntlike", false)]
    [InlineData("${boot-url}/dossier avec espace", false)]
    [InlineData("${", false)]
    [InlineData("${boot-url}/éléments", false)]
    [InlineData(null, false)]
    public void IpxeBaseUrl_Rule(string? url, bool valid) => Assert.Equal(valid, FogIpxe.IsValidBaseUrl(url));

    [Fact]
    public void PxeMenuEntry_WinpeIdReplacesParams()
    {
        Assert.Single(new FogPxeMenuEntryDefinition { Name = "ntlike.winpe", WinpeId = 3, RegMenu = 9 }.Validate());
        var entry = new FogPxeMenuEntryDefinition { Name = "ntlike.winpe", WinpeId = 3, Params = "ignoré" };

        Assert.Empty(entry.Validate());
        Assert.Equal("""{"name":"ntlike.winpe","winpeID":3,"regMenu":2}""", entry.ToJsonString(indented: false));
    }

    [Fact]
    public void SnapinUpload_FieldsFollowDocumentedNames()
    {
        var fields = new FogSnapinUpload { Name = "S", Args = "/quiet", StorageGroupId = 2, Action = "eteindre" }.ToFields().ToList();

        Assert.Equal(["snapin", "packtype", "args", "storagegroup", "isEnabled", "toReplicate", "os"], fields.Select(f => f.Key));
        Assert.Equal("0", fields[1].Value);
    }
}
