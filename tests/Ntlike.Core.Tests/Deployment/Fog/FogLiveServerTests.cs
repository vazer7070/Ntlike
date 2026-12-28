using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Test exécuté seulement si un serveur FOG d'essai est décrit par les variables <c>NTLIKE_FOG_*</c> (voir <c>tests/EndToEnd/fog</c>).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LiveFogFactAttribute : FactAttribute
{
    private bool _needsSnapinStorage;
    private bool _needsLocalServer;

    public LiveFogFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NTLIKE_FOG_URL")))
        {
            Skip = "Aucun serveur FOG d'essai (variables NTLIKE_FOG_*, voir tests/EndToEnd/fog/start-fog.sh).";
        }
    }

    /// <summary>Le serveur doit être sur cette machine, avec son dossier accessible (extensions).</summary>
    public bool NeedsLocalServer
    {
        get => _needsLocalServer;
        set
        {
            _needsLocalServer = value;
            if (value && Skip is null && !Directory.Exists(Environment.GetEnvironmentVariable("NTLIKE_FOG_BASE")))
            {
                Skip = "Le dossier du serveur FOG d'essai n'est pas accessible (NTLIKE_FOG_BASE).";
            }
        }
    }

    /// <summary>Le serveur doit pouvoir écrire sur son nœud de stockage (FOG y envoie les fichiers par SSH).</summary>
    public bool NeedsSnapinStorage
    {
        get => _needsSnapinStorage;
        set
        {
            _needsSnapinStorage = value;
            if (value && Skip is null && Environment.GetEnvironmentVariable("NTLIKE_FOG_SNAPINS") != "oui")
            {
                Skip = "Le serveur FOG d'essai n'a pas de nœud de stockage joignable par SSH (start-fog.sh lancé en root).";
            }
        }
    }
}

/// <summary>
/// Client de l'API contre un vrai serveur FOG jetable. Chaque test crée ses propres objets et les supprime :
/// ne jamais viser un serveur en production.
/// </summary>
public class FogLiveServerTests
{
    private static string Variable(string name) =>
        Environment.GetEnvironmentVariable("NTLIKE_FOG_" + name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"La variable NTLIKE_FOG_{name} manque.");

    private static string Unique(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..8];

    private static FogCredentials Bearer => new FogBearerTokenCredentials { Token = SecretValue.FromPlain(Variable("TOKEN")) };

    private static FogCredentials Legacy => new FogLegacyTokenCredentials
    {
        ApiToken = SecretValue.FromPlain(Variable("API_TOKEN")),
        UserToken = SecretValue.FromPlain(Variable("USER_TOKEN")),
    };

    private static FogCredentials OAuth(string? scope = null) => new FogOAuthClientCredentials
    {
        ClientId = Variable("CLIENT_ID"),
        ClientSecret = SecretValue.FromPlain(Variable("CLIENT_SECRET")),
        Scope = scope,
    };

    private static Task<FogApiClient> ConnectAsync(FogCredentials? credentials = null) => FogApiClient.CreateAsync(new FogApiClientOptions
    {
        Server = FogServerAddress.Parse(Variable("URL")),
        Credentials = credentials ?? Bearer,
        PinnedCaFingerprint = Variable("CA_FINGERPRINT"),
    });

    private static FogImageDefinition Image(string name) =>
        FogImageDefinition.FromOptions(new FogOptions { ImageName = name }, "essai", build: 26200);

    private static string RandomMac()
    {
        var bytes = Guid.NewGuid().ToByteArray();
        return string.Join(':', new[] { (byte)0x02 }.Concat(bytes.Take(5)).Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
    }

    [LiveFogFact]
    public async Task Connection_WorksWithEveryAuthenticationMode()
    {
        foreach (var credentials in new[] { Bearer, Legacy, OAuth(), OAuth("image.view") })
        {
            using var client = await ConnectAsync(credentials);

            var connection = await client.TestConnectionAsync();

            Assert.StartsWith("1.8", connection.Version, StringComparison.Ordinal);
            Assert.NotNull(connection.Identity);
            Assert.NotNull((await client.ListImagesAsync()).Data);
        }
    }

    [LiveFogFact]
    public async Task WrongCredentials_GiveAClearError()
    {
        var wrong = new FogBearerTokenCredentials { Token = SecretValue.FromPlain("fog_" + new string('0', 128)) };
        using var client = await ConnectAsync(wrong);
        var bearer = await Assert.ThrowsAsync<FogApiException>(() => client.TestConnectionAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, bearer.StatusCode);

        using var oauth = await ConnectAsync(new FogOAuthClientCredentials { ClientId = Variable("CLIENT_ID"), ClientSecret = SecretValue.FromPlain("faux") });
        var client401 = await Assert.ThrowsAsync<FogApiException>(() => oauth.TestConnectionAsync());
        Assert.Equal("invalid_client", client401.Code);
    }

    [LiveFogFact]
    public async Task MissingScope_IsReportedWithTheScopeName()
    {
        using var client = await ConnectAsync(OAuth("image.view"));

        var error = await Assert.ThrowsAsync<FogApiException>(() => client.CreateImageAsync(Image(Unique("refus"))));

        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.Contains("image.create", error.Message, StringComparison.Ordinal);
    }

    [LiveFogFact]
    public async Task Certificates_ArePinnedToTheAuthorityOfTheServer()
    {
        var options = new FogApiClientOptions { Server = FogServerAddress.Parse(Variable("URL")), Credentials = Bearer };

        // Autorité privée inconnue de la machine : refusée sans épinglage, refusée avec une autre empreinte, acceptée avec le certificat.
        using (var client = await FogApiClient.CreateAsync(options))
        {
            await Assert.ThrowsAnyAsync<Exception>(() => client.GetSystemInfoAsync());
        }

        await Assert.ThrowsAsync<FogCertificateException>(() => FogApiClient.CreateAsync(options with { PinnedCaFingerprint = new string('A', 64) }));

        using var authority = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(Variable("CA_CERTIFICATE"));
        using var pinned = await FogApiClient.CreateAsync(options with { PinnedCaCertificate = authority });
        Assert.NotNull((await pinned.GetSystemInfoAsync()).Version);
    }

    [LiveFogFact]
    public async Task PlainHttp_IsRefusedByTheClientThenByTheServer()
    {
        var options = new FogApiClientOptions { Server = FogServerAddress.Parse(Variable("HTTP_URL")), Credentials = Bearer };

        Assert.ThrowsAny<Exception>(() => new FogApiClient(options));

        using var insecure = new FogApiClient(options with { AllowInsecureHttp = true });
        var error = await Assert.ThrowsAsync<FogApiException>(() => insecure.ListImagesAsync());
        Assert.Equal("auth.tls_required", error.Code);
    }

    [LiveFogFact]
    public async Task Images_AreCreatedFoundUpdatedAndDeleted()
    {
        using var client = await ConnectAsync();
        var name = Unique("Image é");

        var created = await client.CreateImageAsync(Image(name));

        Assert.Equal(name, created.Name);
        Assert.Equal(FogOperatingSystems.Windows11, created.OsId);
        Assert.Equal(created.Id, (await client.FindImageByNameAsync(name))?.Id);
        Assert.Equal(created.Id, (await client.FindImageByNameAsync(name.ToUpperInvariant()))?.Id);
        Assert.Null(await client.FindImageByNameAsync(name + "-autre"));
        Assert.Contains((await client.SearchImagesAsync(name)).Data, i => i.Id == created.Id);
        Assert.Contains((await client.SearchImagesAsync(name[^8..])).Data, i => i.Id == created.Id);

        var duplicate = await Assert.ThrowsAsync<FogApiException>(() => client.CreateImageAsync(Image(name)));
        Assert.True(duplicate.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest, duplicate.Message);

        var updated = await client.UpdateImageAsync(created.Id!.Value, new FogImageDefinition { Description = "Modifiée « œ »", Compress = 11 });
        Assert.Equal("Modifiée « œ »", updated.Description);
        var read = await client.GetImageAsync(created.Id.Value);
        Assert.Equal("Modifiée « œ »", read!.Description);
        Assert.Equal(11, read.Compress);
        Assert.Equal(name, read.Name);

        await client.DeleteImageAsync(created.Id.Value);
        Assert.Null(await client.GetImageAsync(created.Id.Value));
    }

    [LiveFogFact]
    public async Task Lists_FollowEveryPage()
    {
        using var client = await ConnectAsync();
        var prefix = Unique("page");
        var ids = new List<int>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add((await client.CreateImageAsync(Image($"{prefix}-{i}"))).Id!.Value);
        }

        var page = await client.ListImagesAsync(new FogQuery { Length = 2 });

        Assert.Equal(2, page.Data.Count);
        Assert.NotNull(page.Links?.Next);
        foreach (var id in ids)
        {
            await client.DeleteImageAsync(id);
        }
    }

    [LiveFogFact]
    public async Task ReferenceData_MatchesTheConstantsOfTheClient()
    {
        using var client = await ConnectAsync();

        var systems = (await client.ListOperatingSystemsAsync()).Data.ToDictionary(o => o.Id!.Value, o => o.Name);
        Assert.Contains("Windows 11", systems[FogOperatingSystems.Windows11], StringComparison.Ordinal);
        Assert.Contains("Windows 10", systems[FogOperatingSystems.Windows10], StringComparison.Ordinal);
        Assert.Contains("Server", systems[FogOperatingSystems.WindowsServer], StringComparison.Ordinal);

        var types = (await client.ListImageTypesAsync()).Data.ToDictionary(o => o.Id!.Value, o => o.Name);
        Assert.Contains("Resizable", types[FogImageTypes.SingleDiskResizable], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Raw", types[FogImageTypes.Raw], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Everything", (await client.ListImagePartitionTypesAsync()).Data.Single(p => p.Id == FogImagePartitionTypes.Everything).Name, StringComparison.OrdinalIgnoreCase);

        var tasks = (await client.ListTaskTypesAsync()).Data.ToDictionary(o => o.Id!.Value, o => o.Name);
        Assert.Equal("Deploy", tasks[FogTaskTypes.Deploy]);
        Assert.Equal("Capture", tasks[FogTaskTypes.Capture]);
        Assert.Contains("Snapin", tasks[FogTaskTypes.AllSnapins], StringComparison.Ordinal);
        Assert.Contains("Snapin", tasks[FogTaskTypes.SingleSnapin], StringComparison.Ordinal);

        var states = (await client.ListTaskStatesAsync()).Data.ToDictionary(o => o.Id!.Value, o => o.Name);
        Assert.Contains("Queue", states[FogTaskStates.Queued], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Complete", states[FogTaskStates.Complete], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Cancel", states[FogTaskStates.Cancelled], StringComparison.OrdinalIgnoreCase);

        Assert.NotEmpty((await client.ListStorageGroupsAsync()).Data);
        Assert.NotEmpty((await client.ListStorageNodesAsync()).Data);
    }

    [LiveFogFact]
    public async Task HostsAndCaptureTask_FollowTheWholeLifeOfATask()
    {
        using var client = await ConnectAsync();
        var image = await client.CreateImageAsync(Image(Unique("capture")));
        var mac = RandomMac();
        var name = Unique("PC")[..11];

        var host = await client.RegisterHostAsync(new FogHostRegistration
        {
            Name = name,
            Macs = [mac.ToUpperInvariant().Replace(':', '-')],
            Description = "Poste d'essai é",
            ImageId = image.Id,
            UseAd = true,
            AdDomain = "exemple.local",
            AdOu = "OU=Postes,DC=exemple,DC=local",
            AdUser = "jonction",
            AdPassword = SecretValue.FromPlain("Mot de passe é€+/="),
        });

        Assert.Equal(name, host.Name);
        Assert.Equal(host.Id, (await client.FindHostByNameAsync(name))?.Id);
        var byMac = await client.FindHostByMacAsync(mac);
        Assert.Equal(host.Id, byMac?.Id);
        Assert.Null(await client.FindHostByMacAsync("02-00-00-00-00-01"));
        Assert.Contains((await client.SearchHostsAsync(mac[3..])).Data, h => h.Id == host.Id);
        var details = await client.GetHostAsync(host.Id!.Value);
        Assert.Equal(image.Id, details!.ImageId);
        Assert.Equal("exemple.local", details.AdDomain);
        Assert.Equal("OU=Postes,DC=exemple,DC=local", details.AdOu);
        Assert.Contains(mac, (details.Macs ?? []).Append(details.PrimaryMac ?? string.Empty), StringComparer.OrdinalIgnoreCase);

        var taskId = await client.CreateCaptureTaskAsync(host.Id.Value, "Capture d'essai");

        var task = await client.GetTaskAsync(taskId);
        Assert.Equal(FogTaskTypes.Capture, task!.TypeId);
        Assert.Equal(host.Id, task.HostId);
        Assert.Contains(await client.ListActiveTasksAsync(), t => t.Id == taskId);
        var busy = await Assert.ThrowsAsync<FogPreconditionException>(() => client.CreateDeployTaskAsync(host.Id.Value));
        Assert.Equal(taskId, busy.ActiveTaskId);

        Assert.True(await client.CancelTaskAsync(taskId));
        var result = await client.WaitForTaskAsync(taskId, timeout: TimeSpan.FromSeconds(30));
        Assert.Equal(FogTaskOutcome.Cancelled, result.Outcome);
        Assert.DoesNotContain(await client.ListActiveTasksAsync(), t => t.Id == taskId);

        var deployId = await client.CreateDeployTaskAsync(host.Id.Value, deploySnapins: false);
        Assert.NotEqual(taskId, deployId);
        Assert.True(await client.CancelHostTaskAsync(host.Id.Value));

        var renamed = await client.UpdateHostAsync(host.Id.Value, new FogHostUpdate { Description = "Modifié" });
        Assert.Equal("Modifié", renamed.Description);
        await client.DeleteHostAsync(host.Id.Value);
        Assert.Null(await client.GetHostAsync(host.Id.Value));
        await client.DeleteImageAsync(image.Id!.Value);
    }

    [LiveFogFact]
    public async Task HostWithoutImage_IsRefusedBeforeTheServer()
    {
        using var client = await ConnectAsync();
        var host = await client.RegisterHostAsync(new FogHostRegistration { Name = Unique("SANS")[..12], Macs = [RandomMac()] });

        await Assert.ThrowsAsync<FogPreconditionException>(() => client.CreateCaptureTaskAsync(host.Id!.Value));

        await client.DeleteHostAsync(host.Id!.Value);
    }

    [LiveFogFact]
    public async Task IpxeMenuEntry_IsCreatedThenReplaced()
    {
        using var client = await ConnectAsync();
        var name = Unique("ntlike.essai");
        var definition = new FogPxeMenuEntryDefinition { Name = name, Description = "NTLike WinPE", Params = FogIpxe.WimbootScript(), RegMenu = FogPxeMenuVisibility.AllHosts };

        var created = await client.UpsertPxeMenuEntryAsync(definition);
        var replaced = await client.UpsertPxeMenuEntryAsync(new FogPxeMenuEntryDefinition
        {
            Name = name,
            Description = "NTLike WinPE (nouvelle version)",
            Params = FogIpxe.WimbootScript("http://127.0.0.1/kit"),
        });

        Assert.Equal(created.Id, replaced.Id);
        var read = await client.FindPxeMenuEntryAsync(name);
        Assert.Equal("NTLike WinPE (nouvelle version)", read!.Description);
        Assert.Equal(FogIpxe.WimbootScript("http://127.0.0.1/kit").Trim(), read.Params?.Replace("\r\n", "\n", StringComparison.Ordinal).Trim());
        Assert.Equal(FogPxeMenuVisibility.AllHosts, read.RegMenu);

        // Menu réellement envoyé à un poste inconnu : le script est repris tel quel sous l'étiquette, avant les lignes de FOG.
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        using var parameters = new FormUrlEncodedContent(new Dictionary<string, string> { ["mac"] = RandomMac(), ["platform"] = "efi", ["arch"] = "x86_64" });
        using var response = await http.PostAsync(new Uri(Variable("HTTP_URL") + "/service/ipxe/boot.php"), parameters);
        var menu = (await response.Content.ReadAsStringAsync()).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains($"\nitem {name} NTLike WinPE (nouvelle version)\n", menu, StringComparison.Ordinal);
        Assert.Contains($"\n:{name}\n{FogIpxe.WimbootScript("http://127.0.0.1/kit")}", menu, StringComparison.Ordinal);
        Assert.Contains("\nset boot-url ", menu, StringComparison.Ordinal);
    }

    [LiveFogFact(NeedsSnapinStorage = true)]
    public async Task Snapin_IsUploadedWithItsFile()
    {
        using var client = await ConnectAsync();
        var name = Unique("Logiciel é");
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("@echo off\r\nexit /b 0\r\n"));

        var snapin = await client.UploadSnapinAsync(
            new FogSnapinUpload { Name = name, Description = "Envoyé par NTLike", RunWith = "cmd.exe", RunWithArgs = "/c \"[FOG_SNAPIN_PATH]\\essai.cmd\"", TimeoutSeconds = 600, ReturnCodes = FogSnapinReturnCodes.FromSuccessCodes([0, 3010]) },
            content,
            Unique("essai") + ".cmd");

        Assert.Equal(name, snapin.Name);
        var read = await client.FindSnapinByNameAsync(name);
        Assert.Equal(snapin.Id, read?.Id);
        Assert.Equal("cmd.exe", read!.RunWith);
        Assert.Equal("/c \"[FOG_SNAPIN_PATH]\\essai.cmd\"", read.RunWithArgs);
        Assert.Equal(600, read.Timeout);
        Assert.Equal(content.ToArray().Length, read.Size);
        Assert.True(read.IsEnabled);
        Assert.True(read.ToReplicate);
        Assert.Equal("windows", read.Os);
        Assert.Equal("0=success\n1618=retry\n3010=reboot", read.ReturnCodes);
    }

    [LiveFogFact]
    public async Task Groups_ReceiveADeploymentForEachHost()
    {
        using var client = await ConnectAsync();
        var image = await client.CreateImageAsync(Image(Unique("groupe")));
        var groupName = Unique("salle");
        var groupId = await CreateGroupAsync(groupName);
        var hosts = new List<int>();
        for (var i = 0; i < 2; i++)
        {
            var host = await client.RegisterHostAsync(new FogHostRegistration { Name = Unique("G")[..10], Macs = [RandomMac()], ImageId = image.Id, Groups = [groupId] });
            hosts.Add(host.Id!.Value);
        }

        Assert.Equal(groupId, (await client.FindGroupByNameAsync(groupName))?.Id);
        var tasks = await client.DeployToGroupAsync(groupId, new FogGroupTaskRequest { TaskName = "Salle d'essai" });

        Assert.Equal(2, tasks.Distinct().Count());
        Assert.True(await client.CancelGroupTasksAsync(groupId));
        Assert.DoesNotContain(await client.ListActiveTasksAsync(), t => hosts.Contains(t.HostId ?? 0));
        foreach (var host in hosts)
        {
            await client.DeleteHostAsync(host);
        }

        await client.DeleteImageAsync(image.Id!.Value);
    }

    /// <summary>Une image faite sans machine va au nœud de son groupe, et y devient l'image que FOG donne aux postes.</summary>
    [LiveFogFact]
    public async Task Image_MovesToTheStorageGroupOfThePreset()
    {
        using var client = await ConnectAsync();
        var image = (await client.CreateImageAsync(Image(Unique("fx-image")))).Id!.Value;
        var first = await FogImageDestination.FindAsync(client, null, image, default);
        Assert.NotNull(first.Node);

        var group = await CreateAsync(client, FogClasses.StorageGroup, new() { ["name"] = Unique("fx-groupe") });
        Assert.NotNull((await FogImageDestination.FindAsync(client, group, image, default)).Problem);
        var node = await CreateAsync(client, FogClasses.StorageNode, new()
        {
            ["name"] = Unique("fx-noeud"), ["storagegroupID"] = group, ["isMaster"] = 1, ["isEnabled"] = 1, ["ip"] = "203.0.113.7", ["path"] = "/images-b", ["ftppath"] = "/images-b", ["user"] = "essai", ["pass"] = "essai", ["maxClients"] = 1,
        });
        try
        {
            var asked = await FogImageDestination.FindAsync(client, group, image, default);
            Assert.Equal((group, node, "203.0.113.7", "/images-b"), (asked.GroupId, asked.Node?.Id, asked.Node?.Ip, asked.Root));

            for (var i = 0; i < 2; i++)
            {
                await FogImageDestination.AttachAsync(client, image, group, default);
                var rows = (await client.ListAllAsync<FogStorageAssociation>(FogClasses.ImageAssociation)).Where(a => a.ImageId == image).ToList();
                Assert.Equal([(first.GroupId, false), (group, true)], rows.Select(r => (r.StorageGroupId, r.Primary == true)).OrderBy(r => r.StorageGroupId));
            }

            Assert.Equal(node, (await FogImageDestination.FindAsync(client, null, image, default)).Node?.Id);
        }
        finally
        {
            await client.DeleteImageAsync(image);
            await client.DeleteAsync(FogClasses.StorageNode, node);
            await client.DeleteAsync(FogClasses.StorageGroup, group);
        }
    }

    private static async Task<int> CreateAsync(FogApiClient client, string fogClass, JsonObject content)
    {
        var id = (await client.SendAsync(HttpMethod.Post, fogClass, body: content))!.Value.GetProperty("id");
        return id.ValueKind == JsonValueKind.Number ? id.GetInt32() : int.Parse(id.GetString()!, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>NTLike ne crée pas de groupe : appel direct à l'API pour préparer le test.</summary>
    private static async Task<int> CreateGroupAsync(string name)
    {
        using var authority = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(Variable("CA_CERTIFICATE"));
        using var handler = FogApiClient.CreateHandler(new FogApiClientOptions { Server = FogServerAddress.Parse(Variable("URL")), PinnedCaCertificate = authority });
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Authorization = new("Bearer", Variable("TOKEN"));
        using var body = new StringContent(JsonSerializer.Serialize(new { name }), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(new Uri(Variable("URL") + "/api/v1/group"), body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("id") is { ValueKind: JsonValueKind.Number } id ? id.GetInt32() : int.Parse(JsonDocument.Parse(text).RootElement.GetProperty("id").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
    }
}
