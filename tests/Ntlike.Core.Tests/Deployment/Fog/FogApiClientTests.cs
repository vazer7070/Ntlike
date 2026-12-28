using System.Net;
using System.Text;
using System.Text.Json;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Deployment.Fog;

public class FogApiClientTests
{
    private const string Token = "fog_0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static readonly DateTimeOffset Start = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);

    private readonly FakeFogServer _server = new();
    private readonly ManualTimeProvider _time = new(Start);
    private readonly List<TimeSpan> _delays = [];
    private readonly List<string> _warnings = [];

    private FogApiClient Client(FogCredentials? credentials = null, string url = FakeFogServer.ServerUrl, bool allowInsecure = false, int maxRetries = 3) =>
        new(Options(credentials ?? new FogBearerTokenCredentials { Token = SecretValue.FromPlain(Token) }, url, allowInsecure, maxRetries), _server, disposeHandler: false);

    private FogApiClientOptions Options(FogCredentials? credentials, string url = FakeFogServer.ServerUrl, bool allowInsecure = false, int maxRetries = 3) => new()
    {
        Server = FogServerAddress.Parse(url),
        Credentials = credentials,
        AllowInsecureHttp = allowInsecure,
        Warning = _warnings.Add,
        TimeProvider = _time,
        MaxRetries = maxRetries,
        Delay = (delay, _) =>
        {
            _delays.Add(delay);
            _time.Advance(delay);
            return Task.CompletedTask;
        },
        IdempotencyKeyFactory = () => "key-" + _server.Requests.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static FogOAuthClientCredentials OAuth(string? scope = "host.read task.write") =>
        new() { ClientId = "ntlike", ClientSecret = SecretValue.FromPlain("s3cr3t"), Scope = scope };

    private static string TokenResponse(string token, int expiresIn = 3600) =>
        $$"""{"access_token":"{{token}}","token_type":"Bearer","expires_in":{{expiresIn}},"scope":"host.read task.write"}""";

    // ----- En-têtes, HTTPS -----

    [Fact]
    public async Task Empty_token_is_an_unavailable_secret()
    {
        using var client = Client(new FogBearerTokenCredentials { Token = SecretValue.FromPlain(" ") });

        await Assert.ThrowsAsync<SecretResolutionException>(() => client.WhoAmIAsync());
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task BearerToken_IsSentWithJsonAcceptHeaders_ButNotOnPublicRoutes()
    {
        _server.OnJson(HttpMethod.Get, "system/info", """{"version":"1.8.0"}""")
               .OnJson(HttpMethod.Get, "image", """{"data":[{"id":"3","name":"Win11"}],"page":{"start":0,"length":50,"returned":1}}""");
        using var client = Client();

        var info = await client.GetSystemInfoAsync();
        var images = await client.ListImagesAsync();

        Assert.Equal("1.8.0", info.Version);
        Assert.Equal(3, Assert.Single(images.Data).Id);
        var publicRequest = _server.Requests[0];
        Assert.Null(publicRequest.Header("Authorization"));
        var request = _server.Requests[1];
        Assert.Equal("https://fog.example.test/fog/api/v1/image", request.Uri.ToString());
        Assert.Equal("Bearer " + Token, request.Header("Authorization"));
        Assert.Contains("application/json", request.Header("Accept"), StringComparison.Ordinal);
        Assert.Contains("application/problem+json", request.Header("Accept"), StringComparison.Ordinal);
        Assert.Contains("NTLike", request.Header("User-Agent"), StringComparison.Ordinal);
        Assert.Empty(_warnings);
    }

    [Fact]
    public void Credentials_OverHttp_AreRefusedUnlessAllowed()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Client(url: "http://fog.example.test/fog"));
        Assert.Contains("HTTPS", error.Message, StringComparison.Ordinal);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Credentials_OverHttp_AreSentWithWarning_WhenAllowed()
    {
        _server.OnJson(HttpMethod.Get, "host", """{"data":[]}""");
        using var client = Client(url: "http://fog.example.test/fog", allowInsecure: true);

        await client.ListHostsAsync();

        Assert.Contains(_warnings, w => w.Contains("en clair", StringComparison.Ordinal));
        Assert.Equal("Bearer " + Token, _server.Requests.Single().Header("Authorization"));
        Assert.Equal("http", _server.Requests.Single().Uri.Scheme);
    }

    [Fact]
    public async Task AnonymousClient_OverHttp_IsAllowedWithoutWarning()
    {
        _server.OnJson(HttpMethod.Get, "system/info", """{"version":"1.8.1"}""");
        using var client = new FogApiClient(Options(credentials: null, url: "http://fog.example.test/fog"), _server, disposeHandler: false);

        var connection = await client.TestConnectionAsync();

        Assert.Equal("1.8.1", connection.Version);
        Assert.Null(connection.Identity);
        Assert.Empty(_warnings);
    }

    [Theory]
    [InlineData("""{"NET_hostname":"fog01","NET_fog_server_ip":"192.0.2.10"}""", "fog01")]
    [InlineData("""{"NET_hostname":""}""", null)]
    [InlineData("""{}""", null)]
    public async Task ConnectionTest_GivesTheNameOfTheServer(string identity, string? expected)
    {
        _server.OnJson(HttpMethod.Get, "system/info", """{"version":"1.8.1"}""").OnJson(HttpMethod.Get, "whoami", identity);
        using var client = Client();

        var connection = await client.TestConnectionAsync();

        Assert.Equal(expected, connection.ServerName);
    }

    [Fact]
    public async Task LegacyTokens_AreSentInDocumentedHeaders()
    {
        _server.OnJson(HttpMethod.Get, "whoami", """{"NET_hostname":"fog01","FOG_install_type":"N"}""");
        var credentials = new FogLegacyTokenCredentials { ApiToken = SecretValue.FromPlain("Z2xvYmFs"), UserToken = SecretValue.FromPlain("dXNlcg==") };
        using var client = Client(credentials);

        var identity = await client.WhoAmIAsync();

        Assert.Equal("fog01", identity.GetProperty("NET_hostname").GetString());
        var request = _server.Requests.Single();
        Assert.Equal("Z2xvYmFs", request.Header("fog-api-token"));
        Assert.Equal("dXNlcg==", request.Header("fog-user-token"));
        Assert.Null(request.Header("Authorization"));
    }

    [Fact]
    public async Task Redirect_IsReportedAsDisabledApi()
    {
        _server.On(HttpMethod.Get, "host", _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.PermanentRedirect);
            response.Headers.Location = new Uri("https://fog.example.test/fog/management/index.php");
            return response;
        });
        using var client = Client();

        var error = await Assert.ThrowsAsync<FogApiException>(() => client.ListHostsAsync());

        Assert.Equal(HttpStatusCode.PermanentRedirect, error.StatusCode);
        Assert.Contains("désactivée", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispose_ReleasesOwnedHandlerOnly()
    {
        var owned = new FakeFogServer();
        new FogApiClient(Options(null), owned).Dispose();
        Assert.True(owned.Disposed);

        new FogApiClient(Options(null), _server, disposeHandler: false).Dispose();
        Assert.False(_server.Disposed);
    }

    // ----- OAuth 2 -----

    [Fact]
    public async Task OAuth_TokenIsRequestedWithBasicAuth_AndCachedUntilExpiry()
    {
        var issued = 0;
        _server.On(HttpMethod.Post, "oauth/token", _ => FakeFogServer.Json(TokenResponse("at-" + ++issued)))
               .OnJson(HttpMethod.Get, "host", """{"data":[]}""");
        using var client = Client(OAuth());

        await client.ListHostsAsync();
        await client.ListHostsAsync();

        var tokenRequests = _server.To(HttpMethod.Post, "oauth/token").ToList();
        var tokenRequest = Assert.Single(tokenRequests);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("ntlike:s3cr3t")), tokenRequest.Header("Authorization"));
        Assert.StartsWith("application/x-www-form-urlencoded", tokenRequest.Header("Content-Type"), StringComparison.Ordinal);
        Assert.Equal("grant_type=client_credentials&scope=host.read+task.write", tokenRequest.Body);
        Assert.All(_server.To(HttpMethod.Get, "host"), r => Assert.Equal("Bearer at-1", r.Header("Authorization")));

        // Renouvellement avant expiration : 3600 s moins la marge de 60 s.
        _time.Advance(TimeSpan.FromSeconds(3539));
        await client.ListHostsAsync();
        Assert.Single(_server.To(HttpMethod.Post, "oauth/token"));

        _time.Advance(TimeSpan.FromSeconds(2));
        await client.ListHostsAsync();
        Assert.Equal(2, _server.To(HttpMethod.Post, "oauth/token").Count());
        Assert.Equal("Bearer at-2", _server.To(HttpMethod.Get, "host").Last().Header("Authorization"));
    }

    [Fact]
    public async Task OAuth_ShortLivedToken_UsesHalfLifetimeMargin()
    {
        var issued = 0;
        _server.On(HttpMethod.Post, "oauth/token", _ => FakeFogServer.Json(TokenResponse("at-" + ++issued, expiresIn: 60)))
               .OnJson(HttpMethod.Get, "host", """{"data":[]}""");
        using var client = Client(OAuth(scope: null));

        await client.ListHostsAsync();
        _time.Advance(TimeSpan.FromSeconds(29));
        await client.ListHostsAsync();
        _time.Advance(TimeSpan.FromSeconds(2));
        await client.ListHostsAsync();

        Assert.Equal(2, issued);
        Assert.Equal("grant_type=client_credentials", _server.To(HttpMethod.Post, "oauth/token").First().Body);
    }

    [Fact]
    public async Task OAuth_RejectedToken_IsRenewedOnce()
    {
        var issued = 0;
        _server.On(HttpMethod.Post, "oauth/token", _ => FakeFogServer.Json(TokenResponse("at-" + ++issued)))
               .OnSequence(
                   HttpMethod.Get,
                   "host",
                   () => FakeFogServer.Problem(HttpStatusCode.Unauthorized, FogProblemCodes.AuthTokenRevoked, "Unauthorized"),
                   () => FakeFogServer.Json("""{"data":[{"id":1,"name":"PC01"}]}"""));
        using var client = Client(OAuth());

        var hosts = await client.ListHostsAsync();

        Assert.Equal("PC01", Assert.Single(hosts.Data).Name);
        Assert.Equal(2, issued);
        Assert.Equal("Bearer at-2", _server.To(HttpMethod.Get, "host").Last().Header("Authorization"));
    }

    [Fact]
    public async Task OAuth_RepeatedRejection_IsReported()
    {
        _server.On(HttpMethod.Post, "oauth/token", _ => FakeFogServer.Json(TokenResponse("at")))
               .On(HttpMethod.Get, "host", _ => FakeFogServer.Problem(HttpStatusCode.Unauthorized, FogProblemCodes.AuthTokenInvalid, "Unauthorized"));
        using var client = Client(OAuth());

        var error = await Assert.ThrowsAsync<FogApiException>(() => client.ListHostsAsync());

        Assert.True(error.IsUnauthorized);
        Assert.True(error.IsTokenRejected);
        Assert.Equal(2, _server.To(HttpMethod.Get, "host").Count());
    }

    [Fact]
    public async Task OAuth_ClientError_IsMappedWithoutSecret()
    {
        _server.OnJson(HttpMethod.Post, "oauth/token", """{"error":"invalid_client","error_description":"Client authentication failed."}""", HttpStatusCode.Unauthorized);
        using var client = Client(OAuth());

        var error = await Assert.ThrowsAsync<FogApiException>(() => client.ListHostsAsync());

        Assert.Equal(FogProblemCodes.OAuthInvalidClient, error.Code);
        Assert.Equal("Client authentication failed.", error.Detail);
        Assert.DoesNotContain("s3cr3t", error.Message, StringComparison.Ordinal);
        Assert.Empty(_server.To(HttpMethod.Get, "host"));
    }

    [Fact]
    public void OAuth_OverHttp_IsRefused_AndWarnedWhenAllowed()
    {
        Assert.Throws<InvalidOperationException>(() => Client(OAuth(), url: "http://fog.example.test/fog"));
        using var client = Client(OAuth(), url: "http://fog.example.test/fog", allowInsecure: true);
        Assert.Contains(_warnings, w => w.Contains("OAuth", StringComparison.Ordinal));
    }

    // ----- Erreurs et nouvelles tentatives -----

    [Fact]
    public async Task ProblemDetails_AreMappedToException()
    {
        _server.On(HttpMethod.Post, "host", _ =>
        {
            var response = FakeFogServer.Json(
                """
                {"type":"https://docs.fogproject.org/errors/validation.failed","title":"Unprocessable Content","status":422,
                 "detail":"One or more fields are invalid.","instance":"urn:fog:request:abc123","code":"validation.failed",
                 "errors":[{"field":"name","code":"validation.invalid","message":"Name is too long."}]}
                """,
                HttpStatusCode.UnprocessableEntity);
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json");
            response.Headers.TryAddWithoutValidation("FOG-Request-Id", "abc123");
            return response;
        });
        using var client = Client();

        var error = await Assert.ThrowsAsync<FogApiException>(() =>
            client.RegisterHostAsync(new FogHostRegistration { Name = "PC01", Macs = ["00:11:22:33:44:55"] }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, error.StatusCode);
        Assert.Equal(FogProblemCodes.ValidationFailed, error.Code);
        Assert.Equal("Unprocessable Content", error.Title);
        Assert.Equal("One or more fields are invalid.", error.Detail);
        Assert.Equal("abc123", error.RequestId);
        var field = Assert.Single(error.Errors);
        Assert.Equal("name", field.Field);
        Assert.Equal("validation.invalid", field.Code);
        Assert.Equal("Name is too long.", field.Message);
        Assert.Contains("Name is too long.", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TlsRequired_IsRecognised()
    {
        _server.On(HttpMethod.Get, "host", _ => FakeFogServer.Problem(HttpStatusCode.Forbidden, FogProblemCodes.AuthTlsRequired, "Forbidden"));
        using var client = Client();

        var error = await Assert.ThrowsAsync<FogApiException>(() => client.ListHostsAsync());

        Assert.True(error.IsForbidden);
        Assert.True(error.IsTlsRequired);
        Assert.Contains("HTTPS", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TooManyRequests_IsRetriedAfterRetryAfterDelay()
    {
        _server.OnSequence(
            HttpMethod.Get,
            "image",
            () =>
            {
                var response = FakeFogServer.Problem(HttpStatusCode.TooManyRequests, FogProblemCodes.RateLimitExceeded, "Too Many Requests");
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
                return response;
            },
            () => FakeFogServer.Json("""{"data":[]}"""));
        using var client = Client();

        await client.ListImagesAsync();

        Assert.Equal([TimeSpan.FromSeconds(7)], _delays);
        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task ServiceUnavailable_GivesUpAfterMaxRetries_WithCappedBackoff()
    {
        _server.On(HttpMethod.Get, "image", _ => FakeFogServer.Problem(HttpStatusCode.ServiceUnavailable, FogProblemCodes.ServerBusy, "Service Unavailable"));
        using var client = Client(maxRetries: 2);

        var error = await Assert.ThrowsAsync<FogApiException>(() => client.ListImagesAsync());

        Assert.True(error.IsRetryable);
        Assert.Equal(3, _server.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], _delays);
    }

    [Fact]
    public async Task GetById_ReturnsNullOnNotFound()
    {
        _server.On(HttpMethod.Get, "image/9", _ => FakeFogServer.Problem(HttpStatusCode.NotFound, FogProblemCodes.RouteNotFound, "Not Found"));
        using var client = Client();

        Assert.Null(await client.GetImageAsync(9));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.GetImageAsync(0));
    }

    // ----- Hôtes -----

    [Fact]
    public async Task FindHostByMac_UsesExactAssociationFilter_ThenLoadsHost()
    {
        _server.OnJson(
                HttpMethod.Get,
                "macaddressassociation?filter=mac=00:1a:2b:3c:4d:5e",
                """{"data":[{"id":1,"hostID":"4","mac":"00:1a:2b:3c:4d:5e","pending":"1"},{"id":2,"hostID":"7","mac":"00:1A:2B:3C:4D:5E","pending":"0"}]}""")
               .OnJson(HttpMethod.Get, "host/7", """{"id":7,"name":"PC07","imageID":"3","macs":["00:1a:2b:3c:4d:5e"]}""");
        using var client = Client();

        var host = await client.FindHostByMacAsync("00-1A-2B-3C-4D-5E");

        Assert.NotNull(host);
        Assert.Equal(7, host.Id);
        Assert.Equal(3, host.ImageId);
        Assert.Contains("filter=mac%3D00%3A1a%3A2b%3A3c%3A4d%3A5e", _server.Requests[0].Uri.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FindHostByMac_FollowsPagesAndAcceptsRepeatedAssociationsOfOneHost()
    {
        _server.OnJson(HttpMethod.Get, "macaddressassociation?filter=mac=00:1a:2b:3c:4d:5e",
                   """{"data":[{"hostID":4,"pending":true}],"links":{"next":"macaddressassociation?cursor=abc"}}""")
               .OnJson(HttpMethod.Get, "macaddressassociation?cursor=abc",
                   """{"data":[{"hostID":3,"mac":"00:1a:2b:3c:4d:5f"},{"hostID":7},{"hostID":7,"mac":"00-1A-2B-3C-4D-5E"},{"hostID":7,"mac":"001a2b3c4d5e"}]}""")
               .OnJson(HttpMethod.Get, "host/7", """{"id":7,"name":"PC07"}""");
        using var client = Client();

        var host = await client.FindHostByMacAsync("001A2B3C4D5E");

        Assert.Equal(7, host?.Id);
        Assert.Single(_server.To(HttpMethod.Get, "host/7"));
    }

    [Fact]
    public async Task FindHostByMac_RefusesConflictingOwnersAcrossPages()
    {
        _server.OnJson(HttpMethod.Get, "macaddressassociation?filter=mac=00:1a:2b:3c:4d:5e",
                   """{"data":[{"hostID":4,"mac":"00:1a:2b:3c:4d:5e"}],"links":{"next":"macaddressassociation?start=1"}}""")
               .OnJson(HttpMethod.Get, "macaddressassociation?start=1", """{"data":[{"hostID":7,"mac":"00:1a:2b:3c:4d:5e"}]}""")
               .OnJson(HttpMethod.Get, "host/4", """{"id":4}""");
        using var client = Client();

        var error = await Assert.ThrowsAsync<FogApiException>(() => client.FindHostByMacAsync("001A2B3C4D5E"));

        Assert.Contains("plusieurs", error.Message);
        Assert.Empty(_server.To(HttpMethod.Get, "host/4"));
    }

    [Theory]
    [InlineData("""{"id":8,"macs":["00:1a:2b:3c:4d:5e"]}""")]
    [InlineData("""{"id":7,"macs":["00:1a:2b:3c:4d:5f"]}""")]
    [InlineData("""{"id":7}""")]
    public async Task FindHostByMac_RequiresConfirmationWhenTheAssociationOmitsItsMac(string reply)
    {
        _server.OnJson(HttpMethod.Get, "macaddressassociation?filter=mac=00:1a:2b:3c:4d:5e", """{"data":[{"hostID":7}]}""")
               .OnJson(HttpMethod.Get, "host/7", reply);
        using var client = Client();

        await Assert.ThrowsAsync<FogApiException>(() => client.FindHostByMacAsync("001A2B3C4D5E"));
    }

    [Fact]
    public async Task FindHostByMac_AcceptsThePrimaryMacWhenTheAssociationOmitsIt()
    {
        _server.OnJson(HttpMethod.Get, "macaddressassociation?filter=mac=00:1a:2b:3c:4d:5e", """{"data":[{"hostID":7}]}""")
               .OnJson(HttpMethod.Get, "host/7", """{"id":7,"primac":"00-1A-2B-3C-4D-5E"}""");
        using var client = Client();

        Assert.Equal(7, (await client.FindHostByMacAsync("001A2B3C4D5E"))?.Id);
    }

    [Fact]
    public async Task FindHostByMac_ReturnsNull_WhenUnknown_AndRejectsInvalidMac()
    {
        _server.OnJson(HttpMethod.Get, "macaddressassociation?filter=mac=00:1a:2b:3c:4d:5e", """{"data":[]}""");
        using var client = Client();

        Assert.Null(await client.FindHostByMacAsync("001A2B3C4D5E"));
        await Assert.ThrowsAsync<FormatException>(() => client.FindHostByMacAsync("pas-une-mac"));
    }

    [Fact]
    public async Task RegisterHost_SendsNormalizedMacsAndBase64AdPassword()
    {
        _server.OnJson(HttpMethod.Post, "host", """{"id":12,"name":"PC12"}""", HttpStatusCode.Created);
        using var client = Client();

        var host = await client.RegisterHostAsync(new FogHostRegistration
        {
            Name = "PC12",
            Macs = ["00-11-22-33-44-55", "0011.2233.4455", "AA:BB:CC:DD:EE:FF"],
            ImageId = 3,
            UseAd = true,
            AdDomain = "corp.example",
            AdOu = "OU=Postes,DC=corp,DC=example",
            AdUser = "svc-join",
            AdPassword = SecretValue.FromPlain("Pässw0rd!"),
            Groups = [2, 2, 5],
        });

        Assert.Equal(12, host.Id);
        var request = _server.Requests.Single();
        Assert.Equal("key-0", request.Header("Idempotency-Key"));
        Assert.StartsWith("application/json", request.Header("Content-Type"), StringComparison.Ordinal);
        using var body = JsonDocument.Parse(request.Body!);
        var root = body.RootElement;
        Assert.Equal("PC12", root.GetProperty("name").GetString());
        Assert.Equal(["00:11:22:33:44:55", "aa:bb:cc:dd:ee:ff"], root.GetProperty("macs").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(3, root.GetProperty("imageID").GetInt32());
        Assert.Equal("1", root.GetProperty("useAD").GetString());
        Assert.Equal("corp.example", root.GetProperty("ADDomain").GetString());
        Assert.Equal("OU=Postes,DC=corp,DC=example", root.GetProperty("ADOU").GetString());
        Assert.Equal("svc-join", root.GetProperty("ADUser").GetString());
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("Pässw0rd!")), root.GetProperty("ADPass").GetString());
        Assert.Equal([2, 5], root.GetProperty("groups").EnumerateArray().Select(e => e.GetInt32()));
    }

    [Theory]
    [InlineData("NOM-TROP-LONG-POUR-FOG", "00:11:22:33:44:55")]
    [InlineData("PC 01", "00:11:22:33:44:55")]
    [InlineData("PC01", "00:11:22:33:44")]
    public async Task RegisterHost_InvalidInput_IsRejectedBeforeAnyRequest(string name, string mac)
    {
        using var client = Client();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.RegisterHostAsync(new FogHostRegistration { Name = name, Macs = [mac] }));

        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task UpdateHost_SendsOnlyChangedFields()
    {
        _server.OnJson(HttpMethod.Put, "host/4", """{"id":4,"name":"PC04","imageID":8}""");
        using var client = Client();

        var host = await client.UpdateHostAsync(4, new FogHostUpdate { ImageId = 8 });

        Assert.Equal(8, host.ImageId);
        Assert.Equal("""{"imageID":8}""", _server.Requests.Single().Body);
        Assert.Null(_server.Requests.Single().Header("Idempotency-Key"));
    }

    [Fact]
    public async Task FindHostByName_UsesNameFilter_AndMatchesExactly()
    {
        _server.OnJson(HttpMethod.Get, "host?filter=name=PC01", """{"data":[{"id":5,"name":"pc01"}]}""");
        using var client = Client();

        var host = await client.FindHostByNameAsync("PC01");

        Assert.Equal(5, host?.Id);
    }

    [Fact]
    public async Task FindHostByName_FollowsFilteredPagesAndDeduplicatesById()
    {
        _server.OnJson(HttpMethod.Get, "host?filter=name=PC01", """{"data":[{"id":1,"name":"PC010"}],"links":{"next":"host?cursor=abc"}}""")
               .OnJson(HttpMethod.Get, "host?cursor=abc", """{"data":[{"id":5,"name":"pc01"},{"id":"5","name":"PC01"}]}""");
        using var client = Client();

        Assert.Equal(5, (await client.FindHostByNameAsync("PC01"))?.Id);
    }

    [Theory]
    [InlineData("""{"data":[{"id":8,"name":"pc01"}]}""")]
    [InlineData("""{"data":[{"name":"PC01"}]}""")]
    [InlineData("""{"data":[{"id":7,"name":"PC01"}],"links":{"next":"host?cursor=more"}}""")]
    [InlineData("""{"data":[],"links":{"next":"host?cursor=another"}}""")]
    [InlineData("""{"data":[null]}""")]
    [InlineData("""{"data":[{"id":7,"name":"PC01"}],"links":{"next":"group?cursor=more"}}""")]
    public async Task FindHostByName_RefusesAmbiguousOrIncompleteResults(string page)
    {
        _server.OnJson(HttpMethod.Get, "host?filter=name=PC01", """{"data":[{"id":7,"name":"PC01"}],"links":{"next":"host?cursor=more"}}""")
               .OnJson(HttpMethod.Get, "host?cursor=more", page);
        using var client = Client();

        await Assert.ThrowsAsync<FogApiException>(() => client.FindHostByNameAsync("PC01"));
        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task FindByName_AlsoRejectsMultipleLocalMatches()
    {
        _server.OnJson(HttpMethod.Get, "group", """[{"id":3,"name":"Salle*"},{"id":7,"name":"salle*"}]""");
        using var client = Client();

        await Assert.ThrowsAsync<FogApiException>(() => client.FindGroupByNameAsync("Salle*"));
    }

    [Fact]
    public async Task FindImageByName_FallsBackToLocalFilter_OnUnknownFilter_AndFollowsPages()
    {
        _server.On(HttpMethod.Get, "image?filter=name=Win11 Pro", _ =>
                   FakeFogServer.Problem(HttpStatusCode.UnprocessableEntity, FogProblemCodes.RequestUnknownFilter, "Unknown filter"))
               .OnJson(HttpMethod.Get, "image", """{"data":[{"id":1,"name":"Win10"}],"page":{"start":0,"length":1,"returned":1},"links":{"next":"/fog/api/v1/image?start=1"}}""")
               .OnJson(HttpMethod.Get, "image?start=1", """{"data":[{"id":2,"name":"win11 pro"}],"page":{"start":1,"length":1,"returned":1},"links":{"next":null}}""");
        using var client = Client();

        var image = await client.FindImageByNameAsync("Win11 Pro");

        Assert.Equal(2, image?.Id);
        Assert.Equal(3, _server.Requests.Count);
    }

    [Fact]
    public async Task ListAll_FollowsCursorLinks_WhenPageStartIsNull()
    {
        _server.OnJson(HttpMethod.Get, "task/current", """{"data":[{"id":7,"hostID":5,"stateID":1}],"page":{"start":null,"length":1,"returned":1},"links":{"next":"https://fog.example.test/fog/api/v1/task/current?cursor=abc"}}""")
               .OnJson(HttpMethod.Get, "task/current?cursor=abc", """{"data":[{"id":8,"hostID":6,"stateID":3}],"page":{"start":null,"length":1,"returned":1},"links":{"next":null}}""");
        using var client = Client();

        var tasks = await client.ListActiveTasksAsync();

        Assert.Equal([7, 8], tasks.Select(t => t.Id ?? 0));
        Assert.Equal("cursor=abc", _server.Requests[1].Query);
    }

    [Fact]
    public async Task ListAll_StopsWhenTheServerRepeatsTheSameNextLink()
    {
        _server.OnJson(HttpMethod.Get, "task/current", """{"data":[{"id":7}],"links":{"next":"task/current?cursor=same"}}""")
               .OnJson(HttpMethod.Get, "task/current?cursor=same", """{"data":[{"id":8}],"links":{"next":"task/current?cursor=same"}}""");
        using var client = Client();

        var tasks = await client.ListActiveTasksAsync();

        Assert.Equal(2, tasks.Count);
        Assert.Equal(2, _server.Requests.Count);
    }

    [Theory]
    [InlineData("/fog/api/v1/image?start=2", "image?start=2")]
    [InlineData("image?cursor=x%20y", "image?cursor=x%20y")]
    [InlineData("https://fog.example.test/fog/api/v1/host?start=50", "host?start=50")]
    [InlineData("https://other.example.test/fog/api/v1/image?start=2", null)]
    [InlineData("http://fog.example.test/fog/api/v1/image?start=2", null)]
    [InlineData("https://fog.example.test:8443/fog/api/v1/image?start=2", null)]
    [InlineData("/fog/management/index.php?node=image", null)]
    [InlineData("/fog/api/v1/", null)]
    [InlineData("  ", null)]
    public void ResolveNextLink_StaysOnTheConfiguredApi(string link, string? expected)
    {
        Assert.Equal(expected, FogApiClient.ResolveNextLink(FogServerAddress.Parse(FakeFogServer.ServerUrl), link));
    }

    [Fact]
    public async Task FindByName_WithWildcardCharacters_FiltersLocally()
    {
        _server.OnJson(HttpMethod.Get, "group", """[{"id":1,"name":"Salle*"},{"id":2,"name":"Salle B"}]""");
        using var client = Client();

        var group = await client.FindGroupByNameAsync("Salle*");

        Assert.Equal(1, group?.Id);
        Assert.Equal(string.Empty, _server.Requests.Single().Query);
    }

    // ----- Tâches -----

    private void HostWithImage(int hostId = 5, int imageId = 3, bool imageEnabled = true, string activeTasks = """{"data":[]}""")
    {
        _server.OnJson(HttpMethod.Get, $"host/{hostId}", $$"""{"id":{{hostId}},"name":"PC0{{hostId}}","imageID":{{imageId}}}""")
               .OnJson(HttpMethod.Get, $"image/{imageId}", $$"""{"id":{{imageId}},"name":"Win11","isEnabled":"{{(imageEnabled ? 1 : 0)}}","protected":"1"}""")
               .OnJson(HttpMethod.Get, "task/current", activeTasks);
    }

    [Fact]
    public async Task CreateDeployTask_ChecksPreconditions_ThenPostsTask()
    {
        HostWithImage(activeTasks: """{"data":[{"id":40,"hostID":"6","stateID":"3"}]}""");
        _server.OnJson(HttpMethod.Post, "host/5/task", """{"tasks":[{"id":41,"url":"/fog/api/v1/task/41"}]}""", HttpStatusCode.Created);
        using var client = Client();

        var taskId = await client.CreateDeployTaskAsync(5, deploySnapins: false, taskName: "Déploiement test");

        Assert.Equal(41, taskId);
        Assert.Equal(["host/5", "image/3", "task/current", "host/5/task"], _server.Requests.Select(r => r.Route));
        using var body = JsonDocument.Parse(_server.Requests[^1].Body!);
        Assert.Equal(FogTaskTypes.DeployNoSnapins, body.RootElement.GetProperty("taskTypeID").GetInt32());
        Assert.Equal("Déploiement test", body.RootElement.GetProperty("taskName").GetString());
        Assert.True(body.RootElement.GetProperty("wol").GetBoolean());
        Assert.False(body.RootElement.TryGetProperty("deploySnapins", out _));
        Assert.NotNull(_server.Requests[^1].Header("Idempotency-Key"));
    }

    [Fact]
    public async Task CreateDeployTask_WithSnapins_UsesDeployType()
    {
        HostWithImage();
        _server.OnJson(HttpMethod.Post, "host/5/task", """{"tasks":[{"id":42}]}""", HttpStatusCode.Created);
        using var client = Client();

        await client.CreateDeployTaskAsync(5);

        using var body = JsonDocument.Parse(_server.Requests[^1].Body!);
        Assert.Equal(FogTaskTypes.Deploy, body.RootElement.GetProperty("taskTypeID").GetInt32());
        Assert.True(body.RootElement.GetProperty("deploySnapins").GetBoolean());
    }

    [Fact]
    public async Task CreateCaptureTask_WarnsForProtectedImage()
    {
        HostWithImage();
        _server.OnJson(HttpMethod.Post, "host/5/task", """{"tasks":[{"id":43}]}""", HttpStatusCode.Created);
        using var client = Client();

        Assert.Equal(43, await client.CreateCaptureTaskAsync(5));

        Assert.Contains(_warnings, w => w.Contains("protégée", StringComparison.Ordinal));
        using var body = JsonDocument.Parse(_server.Requests[^1].Body!);
        Assert.Equal(FogTaskTypes.Capture, body.RootElement.GetProperty("taskTypeID").GetInt32());
    }

    [Fact]
    public async Task CreateTask_HostWithoutImage_IsRejectedBeforePost()
    {
        _server.OnJson(HttpMethod.Get, "host/5", """{"id":5,"name":"PC05","imageID":"0"}""");
        using var client = Client();

        var error = await Assert.ThrowsAsync<FogPreconditionException>(() => client.CreateCaptureTaskAsync(5));

        Assert.Equal(FogPreconditionReason.HostWithoutImage, error.Reason);
        Assert.Empty(_server.To(HttpMethod.Post, "host/5/task"));
    }

    [Fact]
    public async Task CreateTask_DisabledImage_IsRejectedBeforePost()
    {
        HostWithImage(imageEnabled: false);
        using var client = Client();

        var error = await Assert.ThrowsAsync<FogPreconditionException>(() => client.CreateDeployTaskAsync(5));

        Assert.Equal(FogPreconditionReason.ImageDisabled, error.Reason);
        Assert.Empty(_server.To(HttpMethod.Post, "host/5/task"));
    }

    [Fact]
    public async Task CreateTask_MissingImageOrHost_IsRejectedBeforePost()
    {
        _server.OnJson(HttpMethod.Get, "host/5", """{"id":5,"name":"PC05","imageID":9}""");
        using var client = Client();

        var missingImage = await Assert.ThrowsAsync<FogPreconditionException>(() => client.CreateDeployTaskAsync(5));
        var missingHost = await Assert.ThrowsAsync<FogPreconditionException>(() => client.CreateDeployTaskAsync(6));

        Assert.Equal(FogPreconditionReason.ImageNotFound, missingImage.Reason);
        Assert.Equal(FogPreconditionReason.HostNotFound, missingHost.Reason);
        Assert.DoesNotContain(_server.Requests, r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task CreateTask_HostWithActiveTask_IsRejectedBeforePost()
    {
        HostWithImage(activeTasks: """{"data":[{"id":40,"hostID":5,"stateID":2},{"id":39,"hostID":5,"stateID":4}]}""");
        using var client = Client();

        var error = await Assert.ThrowsAsync<FogPreconditionException>(() => client.CreateDeployTaskAsync(5));

        Assert.Equal(FogPreconditionReason.HostHasActiveTask, error.Reason);
        Assert.Equal(40, error.ActiveTaskId);
        Assert.Contains("enregistrée", error.Message, StringComparison.Ordinal);
        Assert.Empty(_server.To(HttpMethod.Post, "host/5/task"));
    }

    [Fact]
    public async Task CreateTask_WithoutImageUse_SkipsImageChecks()
    {
        _server.OnJson(HttpMethod.Get, "host/5", """{"id":5,"name":"PC05"}""")
               .OnJson(HttpMethod.Get, "task/current", """{"data":[]}""")
               .OnJson(HttpMethod.Post, "host/5/task", """{"tasks":[{"id":50}]}""", HttpStatusCode.Created);
        using var client = Client();

        var id = await client.CreateHostTaskAsync(5, new FogTaskRequest { TaskTypeId = FogTaskTypes.HardwareInventory });

        Assert.Equal(50, id);
        Assert.DoesNotContain(_server.Requests, r => r.Route.StartsWith("image", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeployToGroup_ChecksGroupAndImage()
    {
        _server.OnJson(HttpMethod.Get, "group/2", """{"id":2,"name":"Salle A","hostcount":"0"}""")
               .OnJson(HttpMethod.Get, "group/3", """{"id":3,"name":"Salle B","hostcount":"12"}""")
               .OnJson(HttpMethod.Get, "image/3", """{"id":3,"name":"Win11","isEnabled":true}""")
               .OnJson(HttpMethod.Post, "group/3/task", """{"tasks":[{"id":60},{"id":61}]}""", HttpStatusCode.Created);
        using var client = Client();

        var empty = await Assert.ThrowsAsync<FogPreconditionException>(() => client.DeployToGroupAsync(2, new FogGroupTaskRequest()));
        var missing = await Assert.ThrowsAsync<FogPreconditionException>(() => client.DeployToGroupAsync(4, new FogGroupTaskRequest()));
        var ids = await client.DeployToGroupAsync(3, new FogGroupTaskRequest { ImageId = 3, Wol = true });

        Assert.Equal(FogPreconditionReason.GroupEmpty, empty.Reason);
        Assert.Equal(FogPreconditionReason.GroupNotFound, missing.Reason);
        Assert.Equal([60, 61], ids);
        using var body = JsonDocument.Parse(_server.To(HttpMethod.Post, "group/3/task").Single().Body!);
        Assert.Equal("exclude", body.RootElement.GetProperty("conflicts").GetString());
        Assert.Equal(3, body.RootElement.GetProperty("imageID").GetInt32());
    }

    [Fact]
    public async Task Cancel_ReturnsFalseOnConflict()
    {
        _server.OnJson(HttpMethod.Delete, "task/7/cancel", "{}")
               .On(HttpMethod.Delete, "host/5/cancel", _ => FakeFogServer.Problem(HttpStatusCode.Conflict, FogProblemCodes.RequestConflict, "Conflict"))
               .OnJson(HttpMethod.Delete, "group/3/cancel", "{}");
        using var client = Client();

        Assert.True(await client.CancelTaskAsync(7));
        Assert.False(await client.CancelHostTaskAsync(5));
        Assert.True(await client.CancelGroupTasksAsync(3));
    }

    [Fact]
    public async Task WaitForTask_ReportsProgressUntilCompletion()
    {
        _server.OnSequence(
            HttpMethod.Get,
            "task/41",
            () => FakeFogServer.Json("""{"id":41,"stateID":"1"}"""),
            () => FakeFogServer.Json("""{"id":41,"stateID":"3","pct":"42","bpm":"1.5 GiB","timeElapsed":"00:02:00","timeRemaining":"00:03:00"}"""),
            () => FakeFogServer.Json("""{"id":41,"stateID":"4","pct":"100"}"""));
        using var client = Client();
        var reports = new List<FogTaskProgress>();

        var result = await client.WaitForTaskAsync(41, new SynchronousProgress<FogTaskProgress>(reports.Add), TimeSpan.FromSeconds(10), TimeSpan.FromHours(1));

        Assert.Equal(FogTaskOutcome.Completed, result.Outcome);
        Assert.Equal([FogTaskStates.Queued, FogTaskStates.InProgress, FogTaskStates.Complete], reports.Select(r => r.StateId ?? 0));
        Assert.Equal(42, reports[1].Percent);
        Assert.Equal([TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10)], _delays);
    }

    [Theory]
    [InlineData(5, FogTaskOutcome.Cancelled)]
    [InlineData(6, FogTaskOutcome.Failed)]
    public async Task WaitForTask_ReportsTerminalStates(int state, FogTaskOutcome expected)
    {
        _server.OnJson(HttpMethod.Get, "task/41", $$"""{"id":41,"stateID":{{state}}}""");
        using var client = Client();

        var result = await client.WaitForTaskAsync(41);

        Assert.Equal(expected, result.Outcome);
        Assert.Empty(_delays);
    }

    [Fact]
    public async Task WaitForTask_TimesOutAtDeadline()
    {
        _server.OnJson(HttpMethod.Get, "task/41", """{"id":41,"stateID":3,"pct":10}""");
        using var client = Client();

        var result = await client.WaitForTaskAsync(41, pollInterval: TimeSpan.FromSeconds(10), timeout: TimeSpan.FromSeconds(25));

        Assert.Equal(FogTaskOutcome.TimedOut, result.Outcome);
        Assert.Equal(FogTaskStates.InProgress, result.LastState?.StateId);
        Assert.Equal([TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5)], _delays);
        Assert.Equal(4, _server.Requests.Count);
    }

    [Fact]
    public async Task WaitForTask_MissingTask_IsNotFound()
    {
        using var client = Client();

        var result = await client.WaitForTaskAsync(99);

        Assert.Equal(FogTaskOutcome.NotFound, result.Outcome);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.WaitForTaskAsync(99, pollInterval: TimeSpan.Zero));
    }

    [Fact]
    public async Task WaitForTask_HonoursCancellation()
    {
        _server.OnJson(HttpMethod.Get, "task/41", """{"id":41,"stateID":3}""");
        using var client = Client();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.WaitForTaskAsync(41, cancellationToken: cancellation.Token));
    }

    // ----- Snapins et menu iPXE -----

    [Fact]
    public async Task UploadSnapin_SendsMultipartWithSnapinFileField()
    {
        _server.OnJson(HttpMethod.Post, "snapin/createwithfile", """{"id":8,"name":"NTLike-7zip"}""", HttpStatusCode.Created);
        using var client = Client();
        using var content = new MemoryStream(Encoding.ASCII.GetBytes("PK-fake-zip"));

        var snapin = await client.UploadSnapinAsync(
            new FogSnapinUpload
            {
                Name = "NTLike-7zip",
                Description = "7-Zip",
                IsPack = true,
                RunWith = "cmd.exe",
                RunWithArgs = "/c \"[FOG_SNAPIN_PATH]\\install.cmd\"",
                TimeoutSeconds = 1800,
                Action = "reboot",
                BeforeSoftware = true,
                ReturnCodes = FogSnapinReturnCodes.FromSuccessCodes([0, 3010, 1641, 2]),
            },
            content,
            "NTLike-7zip.zip");

        Assert.Equal(8, snapin.Id);
        var request = _server.Requests.Single();
        Assert.StartsWith("multipart/form-data", request.Header("Content-Type"), StringComparison.Ordinal);
        Assert.Contains("Content-Disposition: form-data; name=\"snapinfile\"; filename=\"NTLike-7zip.zip\"\r\n", request.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("filename*", request.Body, StringComparison.Ordinal);
        Assert.Contains("PK-fake-zip", request.Body, StringComparison.Ordinal);
        foreach (var (field, value) in new[] { ("snapin", "NTLike-7zip"), ("description", "7-Zip"), ("packtype", "1"), ("rw", "cmd.exe"), ("rwa", "/c \"[FOG_SNAPIN_PATH]\\install.cmd\""), ("timeout", "1800"), ("action", "reboot"), ("beforeSoftware", "1"), ("isEnabled", "1"), ("toReplicate", "1"), ("os", "windows"), ("returnCodes", "0=success\n2=success\n1618=retry\n1641=reboot\n3010=reboot") })
        {
            Assert.Contains($"Content-Disposition: form-data; name=\"{field}\"\r\n\r\n{value}\r\n", request.Body, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("name=\"args\"", request.Body, StringComparison.Ordinal);
        Assert.True(content.CanRead, "Le flux de l'appelant ne doit pas être fermé.");
    }

    [Fact]
    public async Task UploadSnapin_OmitsTheFlagsThatAreOff_BecauseFogOnlyTestsTheirPresence()
    {
        _server.OnJson(HttpMethod.Post, "snapin/createwithfile", """{"id":8}""", HttpStatusCode.Created);
        using var client = Client();
        using var content = new MemoryStream([1]);

        await client.UploadSnapinAsync(new FogSnapinUpload { Name = "S", Enabled = false, Replicate = false, OperatingSystem = null }, content, "s.cmd");

        var body = _server.Requests.Single().Body;
        Assert.All(new[] { "isEnabled", "toReplicate", "beforeSoftware", "os", "returnCodes" }, f => Assert.DoesNotContain($"name=\"{f}\"", body, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(new int[0], "1618=retry")]
    [InlineData(new[] { 0 }, "0=success\n1618=retry")]
    [InlineData(new[] { 0, 1618, -1 }, "-1=success\n0=success\n1618=success")]
    public void SnapinReturnCodes_FollowTheClassesOfFog(int[] codes, string expected) =>
        Assert.Equal(expected, FogSnapinReturnCodes.FromSuccessCodes(codes));

    [Fact]
    public async Task UploadSnapin_RetriesWithRewoundStream()
    {
        _server.OnSequence(
            HttpMethod.Post,
            "snapin/createwithfile",
            () => FakeFogServer.Problem(HttpStatusCode.ServiceUnavailable, FogProblemCodes.ServerBusy, "Busy"),
            () => FakeFogServer.Json("""{"id":9}""", HttpStatusCode.Created));
        using var client = Client();
        using var content = new MemoryStream(Encoding.ASCII.GetBytes("payload"));

        await client.UploadSnapinAsync(new FogSnapinUpload { Name = "S" }, content, "s.cmd");

        Assert.Equal(2, _server.Requests.Count);
        Assert.All(_server.Requests, r => Assert.Contains("payload", r.Body, StringComparison.Ordinal));
        await Assert.ThrowsAsync<ArgumentException>(() => client.UploadSnapinAsync(new FogSnapinUpload { Name = "S" }, content, "dossier\\s.cmd"));
    }

    [Fact]
    public async Task UpsertPxeMenuEntry_UpdatesExistingEntryByName()
    {
        _server.OnJson(HttpMethod.Get, "pxemenuoptions?filter=name=ntlike.winpe", """{"data":[{"id":12,"name":"ntlike.winpe"}]}""")
               .OnJson(HttpMethod.Put, "pxemenuoptions/12", """{"id":12,"name":"ntlike.winpe"}""");
        using var client = Client();

        var entry = await client.UpsertPxeMenuEntryAsync(new FogPxeMenuEntryDefinition
        {
            Name = "ntlike.winpe",
            Description = "NTLike WinPE",
            Params = FogIpxe.WimbootScript(),
        });

        Assert.Equal(12, entry.Id);
        using var body = JsonDocument.Parse(_server.To(HttpMethod.Put, "pxemenuoptions/12").Single().Body!);
        Assert.EndsWith("boot || goto MENU\n", body.RootElement.GetProperty("params").GetString(), StringComparison.Ordinal);
        Assert.Equal(FogPxeMenuVisibility.AllHosts, body.RootElement.GetProperty("regMenu").GetInt32());
    }

    [Fact]
    public async Task UpsertPxeMenuEntry_CreatesMissingEntry()
    {
        _server.OnJson(HttpMethod.Get, "pxemenuoptions?filter=name=ntlike.winpe", """{"data":[]}""")
               .OnJson(HttpMethod.Post, "pxemenuoptions", """{"id":13,"name":"ntlike.winpe"}""", HttpStatusCode.Created);
        using var client = Client();

        var entry = await client.UpsertPxeMenuEntryAsync(new FogPxeMenuEntryDefinition { Name = "ntlike.winpe", Params = FogIpxe.WimbootScript() });

        Assert.Equal(13, entry.Id);
    }

    [Theory]
    [InlineData("MENU", "kernel x\nboot || goto MENU")]
    [InlineData("ntlike winpe", "kernel x\nboot || goto MENU")]
    [InlineData("ntlike.winpe", "kernel x\nboot")]
    public async Task PxeMenuEntry_InvalidDefinition_IsRejectedBeforeAnyRequest(string name, string script)
    {
        using var client = Client();

        await Assert.ThrowsAsync<ArgumentException>(() => client.CreatePxeMenuEntryAsync(new FogPxeMenuEntryDefinition { Name = name, Params = script }));

        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task CreateImage_ValidatesDefinition_AndPostsExactFields()
    {
        _server.OnJson(HttpMethod.Post, "image", """{"id":21,"name":"NTLike Win11"}""", HttpStatusCode.Created);
        using var client = Client();

        await Assert.ThrowsAsync<ArgumentException>(() => client.CreateImageAsync(new FogImageDefinition { Name = "Sans chemin" }));
        var definition = FogImageDefinition.FromOptions(new FogOptions { ImageName = "NTLike Win11", StorageGroupId = 1 }, "preset", build: 26200);
        var image = await client.CreateImageAsync(definition);

        Assert.Equal(21, image.Id);
        var request = Assert.Single(_server.Requests);
        using var body = JsonDocument.Parse(request.Body!);
        var root = body.RootElement;
        Assert.Equal("NTLike-Win11", root.GetProperty("path").GetString());
        Assert.Equal(FogOperatingSystems.Windows11, root.GetProperty("osID").GetInt32());
        Assert.Equal(FogImageTypes.SingleDiskResizable, root.GetProperty("imageTypeID").GetInt32());
        Assert.Equal(FogImagePartitionTypes.Everything, root.GetProperty("imagePartitionTypeID").GetInt32());
        Assert.Equal("5", root.GetProperty("format").GetString());
        Assert.Equal([1], root.GetProperty("storagegroups").EnumerateArray().Select(e => e.GetInt32()));
    }

    [Fact]
    public async Task ReferenceLists_AreReadFromTheirRoutes()
    {
        _server.OnJson(HttpMethod.Get, "os", """{"data":[{"id":10,"name":"Windows 11"}]}""")
               .OnJson(HttpMethod.Get, "imagetype", """{"data":[{"id":1,"name":"Single Disk - Resizable","type":"n"}]}""")
               .OnJson(HttpMethod.Get, "imagepartitiontype", """{"data":[{"id":1,"name":"Everything","type":"all"}]}""")
               .OnJson(HttpMethod.Get, "tasktype", """{"data":[{"id":1,"name":"Deploy"}]}""")
               .OnJson(HttpMethod.Get, "taskstate", """{"data":[{"id":4,"name":"Complete"}]}""")
               .OnJson(HttpMethod.Get, "storagegroup", """{"data":[{"id":1,"name":"default"}]}""")
               .OnJson(HttpMethod.Get, "storagenode", """{"data":[{"id":1,"name":"DefaultMember","isMaster":"1","storagegroupID":"1"}]}""")
               .OnJson(HttpMethod.Get, "snapin", """{"data":[{"id":2,"name":"7zip","packtype":"1","size":"12345678901"}]}""");
        using var client = Client();

        Assert.Equal("Windows 11", (await client.ListOperatingSystemsAsync()).Data.Single().Name);
        Assert.Equal("n", (await client.ListImageTypesAsync()).Data.Single().Type);
        Assert.Equal("all", (await client.ListImagePartitionTypesAsync()).Data.Single().Type);
        Assert.Equal("Deploy", (await client.ListTaskTypesAsync()).Data.Single().Name);
        Assert.Equal(4, (await client.ListTaskStatesAsync()).Data.Single().Id);
        Assert.Equal("default", (await client.ListStorageGroupsAsync()).Data.Single().Name);
        Assert.True((await client.ListStorageNodesAsync()).Data.Single().IsMaster);
        Assert.Equal(12345678901L, (await client.ListSnapinsAsync()).Data.Single().Size);
    }

    [Theory]
    [InlineData("SALLE-01")]
    [InlineData("aa:bb:cc")]
    public async Task Search_IsDoneByTheServer_WhenThePathNeedsNoEncoding(string term)
    {
        _server.OnJson(HttpMethod.Get, "host/search/" + term, """{"data":[{"id":1,"name":"SALLE-01"}]}""");
        using var client = Client();

        var hosts = await client.SearchHostsAsync($" {term} ");

        Assert.Single(hosts.Data);
        Assert.EndsWith("/host/search/" + term, _server.Requests.Single().Uri.AbsoluteUri, StringComparison.Ordinal);
    }

    /// <summary>Le routeur de FOG 1.8 ne décode pas le chemin : « salle%20a » n'y trouve rien (constaté sur un vrai serveur).</summary>
    [Theory]
    [InlineData("salle a")]
    [InlineData("SALLE A")]
    public async Task Search_IsDoneLocally_WhenThePathWouldBeEncoded(string term)
    {
        _server.OnJson(HttpMethod.Get, "host", """{"data":[{"id":1,"name":"Salle A 01"},{"id":2,"name":"PC-2","primac":"00:11:22:33:44:55"}]}""");
        using var client = Client();

        var hosts = await client.SearchHostsAsync(term);

        Assert.Equal(1, Assert.Single(hosts.Data).Id);
        Assert.EndsWith("/host", _server.Requests.Single().Uri.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidIdempotencyKey_IsRejected()
    {
        using var client = new FogApiClient(Options(null) with { IdempotencyKeyFactory = () => "clé invalide" }, _server, disposeHandler: false);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.RegisterHostAsync(new FogHostRegistration { Name = "PC01", Macs = ["00:11:22:33:44:55"] }));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void ParseList_AcceptsEnvelopeArrayOrEmptyBody()
    {
        Assert.Equal(2, FogApiClient.ParseList<FogHost>("""[{"id":1},{"id":2}]""").Data.Count);
        var page = FogApiClient.ParseList<FogHost>("""{"data":[{"id":1}],"page":{"start":"0","length":"50","returned":"1"},"links":{"next":null,"prev":null}}""");
        Assert.Equal(50, page.Page?.Length);
        Assert.Null(page.Links?.Next);
        Assert.Empty(FogApiClient.ParseList<FogHost>("").Data);
        Assert.Empty(FogApiClient.ParseList<FogHost>("""{"data":null}""").Data);
    }

    [Fact]
    public void FromPreset_BuildsClientOptions()
    {
        var options = FogApiClientOptions.FromPreset(new FogOptions
        {
            ServerUrl = "fog.example.test",
            ApiToken = SecretValue.FromPlain(Token),
            CaFingerprint = "SHA256:" + new string('A', 64),
        });

        Assert.Equal("https://fog.example.test/fog/api/v1/", options.Server.ApiBaseUri.ToString());
        Assert.IsType<FogBearerTokenCredentials>(options.Credentials);
        Assert.Equal(new string('a', 64), options.PinnedCaFingerprint);
        Assert.Equal(options.PinnedCaFingerprint, options.EffectivePinnedFingerprint);
    }

    [Fact]
    public void FromPreset_MissingCaFile_IsReported()
    {
        var error = Assert.Throws<FogCertificateException>(() => FogApiClientOptions.FromPreset(new FogOptions
        {
            ServerUrl = "https://fog.example.test/fog",
            CaCertificatePath = Path.Combine(Path.GetTempPath(), "ntlike-absent-" + Guid.NewGuid().ToString("N"), "ca.cert.der"),
        }));
        Assert.Contains("ca.cert.der", error.Message, StringComparison.Ordinal);
    }

    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
