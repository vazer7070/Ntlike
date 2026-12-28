using System.Text.Json;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Capture automatique : plan, script de la machine contre des cmdlets Hyper-V simulées, suivi dans FOG.</summary>
public sealed class FogCaptureTests
{
    private const string Mac = "00155DAABBCC";

    [Fact]
    public void Nothing_without_the_option() => Assert.Empty(FogCapturePlanner.Capture(Deploy.Global(Preset(p => p.Deployment.Fog.Capture.Enabled = false))));

    [Fact]
    public void Plan_builds_the_disk_then_captures_and_removes_everything()
    {
        var context = Deploy.Global(Preset());
        var steps = FogCapturePlanner.Capture(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Empty(context.Issues);
        Assert.Equal(["fog-capture-check", "fog-capture-disk", "fog-capture"], steps.Names());
        Assert.All(steps, s => Assert.Equal(PlanPhase.Publish, s.Phase));
        Assert.Contains("-Action Check", steps[0].Actions.OfType<RunProcessAction>().Single().Arguments);
        Assert.Contains(@"'C:\NTLike\Capture\NTLIKE-CAPTURE.vhdx'", steps[1].Actions.OfType<PowerShellAction>().Last().Script);
        Assert.EndsWith("-Action Create", steps[2].Actions.OfType<RunProcessAction>().Single().Arguments);
        var action = Assert.IsType<FogCaptureAction>(steps[2].Actions[^1]);
        Assert.Equal("fog capture", action.Command);
        Assert.DoesNotContain("jeton-secret", action.ToString() + string.Join('\n', action.Details));
        Assert.EndsWith("-Action Remove", Assert.IsType<RunProcessAction>(steps[2].Finally[0]).Arguments);
        Assert.Equal(@"C:\NTLike\Capture", Assert.IsType<DeletePathAction>(steps[2].Finally[1]).Path);
        Deploy.AssertPowerShell51(("machine", steps.ActionsOf<WriteTextFileAction>().Single().Content));

        Assert.Empty(FogCapturePlanner.Capture(Deploy.Global(Preset(p => p.Deployment.Fog.Capture.RemoveWhenDone = false))).Last().Finally);
    }

    [Fact]
    public void Capture_can_be_run_alone_after_the_build()
    {
        var plan = new PlanBuilder().Build(Preset(), TestContexts.IsoRequest(1));
        Assert.Equal(["fog-capture-check", "fog-capture-disk", "fog-capture"], FogCapturePlanner.CaptureOnly(plan).Steps.Names());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Direct_image_comes_from_the_virtual_disk(bool produced)
    {
        var preset = Preset(p =>
        {
            p.Deployment.Fog.Capture.Method = FogCaptureMethod.Direct;
            p.Deployment.Fog.ImageCompression = 12;
            p.Output.VirtualDisk.Enabled = produced;
            (p.Deployment.Fog.Ssh.Enabled, p.Deployment.Fog.Ssh.UserName, p.Deployment.Fog.Ssh.Password) = (true, "fog", SecretValue.FromPlain("mot-secret"));
        });
        var plan = new PlanBuilder().Build(preset, TestContexts.IsoRequest(1));

        // Le disque que le preset produit déjà sert tel quel ; sinon, un disque provisoire.
        Assert.Equal(produced ? ["fog-image-save", "fog-image-publish"] : ["fog-image-disk", "fog-image-save", "fog-image-publish"], FogCapturePlanner.CaptureOnly(plan).Steps.Names());
        var save = plan.Steps.SelectMany(s => s.Actions).OfType<SaveFogWindowsImageAction>().Single();
        Assert.Equal((!produced, 12), (save.Disk == @"C:\NTLike\Capture\NTLIKE-CAPTURE.vhdx", save.Level));
        var disks = plan.Steps.SelectMany(s => s.Actions).OfType<PowerShellAction>().Where(a => a.Script.Contains("NtlDiskPath", StringComparison.Ordinal)).ToList();
        Assert.Contains($"'{save.Disk}'", Assert.Single(disks).Script);
        var step = plan.Steps.Single(s => s.Actions.Contains(save));
        Assert.Equal(produced ? [] : [@"C:\NTLike\Capture"], step.Finally.Cast<DeletePathAction>().Select(a => a.Path));

        var script = save.Script();
        Assert.Contains("qemu-img convert -f vhdx", script.Body);
        Assert.Contains("ntl_fog_image \"$raw\" \"$OUTPUT\" 12", script.Body);
        Assert.Equal((save.Disk, save.Folder), (script.HostPaths["DISK"], script.HostPaths["OUTPUT"]));
        Assert.All(SaveFogWindowsImageAction.Tools, t => Assert.Contains(t, LinuxTools.Programs));

        var send = plan.Steps.SelectMany(s => s.Actions).OfType<PublishFogImageAction>().Single();
        Assert.Equal((save.Folder, 1, "5"), (send.Folder, send.Image.ImageTypeId, send.Image.Format));
        Assert.Contains("fog capture --no-send", new PowerShellScriptExporter().Export(plan));
    }

    [Theory]
    [InlineData("NTLIKE-CAPTURE", "NTLIKE-CAPTURE")]
    [InlineData("salle 12 / poste de capture", "salle12postedec")]
    [InlineData("", "NTLIKE-CAPTURE")]
    [InlineData("---", "NTLIKE-CAPTURE")]
    public void Host_name_is_a_netbios_name(string configured, string expected) => Assert.Equal(expected, FogCapturePlanner.HostName(configured));

    [Theory]
    [InlineData("Probe", "", "External", 0, "Commutateur : FOG")]
    [InlineData("Probe", "", "External", 0, "MAC : 00155D")]
    [InlineData("Probe", "Autre", "External", 1, "MAC : 00155D")]
    [InlineData("Probe", "Autre", "External", 1, "Commutateur virtuel « Autre » introuvable.")]
    [InlineData("Check", "", "External", 0, "Commutateur : FOG")]
    [InlineData("Check", "FOG", "Internal", 0, "AVERTISSEMENT : « FOG » n'est pas externe : la machine n'atteindra que ce qui est sur ce commutateur.")]
    [InlineData("Check", "Autre", "External", 1, "« Autre » introuvable")]
    [InlineData("Check", "", "Internal", 1, "Aucun commutateur virtuel externe")]
    [InlineData("Check", "FOG", "Internal", 0, "n'est pas externe")]
    [InlineData("Create", "", "External", 0, "Machine virtuelle créée : NTLIKE-CAPTURE")]
    [InlineData("State", "", "External", 0, "00155D")]
    public void Machine_script_drives_hyper_v(string action, string virtualSwitch, string type, int code, string expected)
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = Machine(action, virtualSwitch, type, "NTLike : capture FOG");
        Assert.True(result.ExitCode == code, result.Output);
        Assert.Contains(expected, result.Output);
        Assert.Equal(action is "Check" or "Create" && code == 0, result.Output.Contains("ANCIENNE SUPPRIMEE", StringComparison.Ordinal));
        if (action == "Create")
        {
            Assert.Contains("ANCIENNE SUPPRIMEE", result.Output);
            Assert.Contains("MEMOIRE 4294967296 GENERATION 2 FOG", result.Output);
            Assert.Contains("SECUREBOOT Off DEMARRAGE carte", result.Output);
            Assert.Matches("MAC 00155D[0-9A-F]{6}", result.Output);
        }
    }

    [Theory]
    [InlineData("Remove")]
    [InlineData("State")]
    [InlineData("Start")]
    public void Machine_of_somebody_else_is_left_alone(string action)
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = Machine(action, "", "External", "à moi");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("autre machine virtuelle", result.Output);
        Assert.DoesNotContain("ANCIENNE SUPPRIMEE", result.Output);
        Assert.DoesNotContain("DEMARRAGE VM", result.Output);
    }

    /// <summary>L'API de FOG capture dans une image protégée sans rien dire : seule son interface web refuse.</summary>
    [Fact]
    public async Task Protected_image_is_refused_before_the_build_and_before_any_write()
    {
        var server = Server([4], existingHost: true, image: """{"id":7,"name":"Poste NTLike","osID":10,"protected":1}""");
        var context = new HostedContext(server);

        await Action().CheckAsync(context, default);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Action().RunAsync(context, default));

        Assert.Equal("L'image FOG « Poste NTLike » est protégée contre l'écrasement.", error.Message);
        Assert.Contains(error.Message, context.Problems);
        Assert.DoesNotContain("Start", context.Verbs);
        Assert.DoesNotContain(server.Requests, r => r.Method != HttpMethod.Get && r.Body != "[]");
    }

    [Fact]
    public async Task Disabled_image_is_reported_before_the_build()
    {
        var context = new HostedContext(Server([4], existingHost: true, image: """{"id":7,"name":"Poste NTLike","osID":10,"isEnabled":0}"""));

        await Action().CheckAsync(context, default);

        Assert.Contains("L'image FOG « Poste NTLike » est désactivée.", context.Problems);
    }

    /// <summary>FOG capture dans le groupe principal de l'image, et met d'abord une nouvelle image dans son groupe par défaut.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Image_is_captured_in_the_chosen_storage_group(bool known)
    {
        var groups = new SortedDictionary<int, bool>();
        if (known)
        {
            groups[1] = true;
        }

        string? atTask = null;
        string Rows() => string.Join(',', groups.Select(g => $$"""{"id":{{70 + g.Key}},"imageID":7,"storagegroupID":{{g.Key}},"primary":{{(g.Value ? "true" : "false")}}}"""));
        const string Poste = """{"id":7,"name":"Poste NTLike","osID":10}""";
        var server = Groups(new FakeFogServer(), """{"id":2,"storagegroupID":3,"isMaster":"1","isEnabled":"1","path":"/images"}""")
            .On(HttpMethod.Get, "imageassociation", _ => FakeFogServer.Json($$"""{"data":[{{Rows()}}]}"""))
            .On(HttpMethod.Post, "image", r =>
            {
                Assert.Contains("\"storagegroups\":[3]", r.Body);
                (groups[1], groups[3]) = (true, false);
                return FakeFogServer.Json(Poste);
            })
            .OnJson(HttpMethod.Put, "image/7", Poste)
            .On(HttpMethod.Put, "image/join", _ =>
            {
                groups[3] = false;
                return new HttpResponseMessage(System.Net.HttpStatusCode.Accepted);
            })
            .On(HttpMethod.Post, "host/5/task", _ =>
            {
                atTask = Rows();
                return FakeFogServer.Json("""{"tasks":[{"id":9}]}""");
            });
        foreach (var group in new[] { 1, 3 })
        {
            server.On(HttpMethod.Put, $"imageassociation/{70 + group}", r =>
            {
                groups[group] = JsonDocument.Parse(r.Body!).RootElement.GetProperty("primary").GetInt32() == 1;
                return FakeFogServer.Json("{}");
            });
        }

        Server([4], image: known ? Poste : null, server: server);
        var action = Action(p => p.Deployment.Fog.StorageGroupId = 3);
        await action.RunAsync(new HostedContext(server), default);

        Assert.Equal("""{"id":71,"imageID":7,"storagegroupID":1,"primary":false},{"id":73,"imageID":7,"storagegroupID":3,"primary":true}""", atTask);
    }

    [Fact]
    public async Task Check_reports_a_storage_group_without_node()
    {
        var server = Server([4], server: Groups(new FakeFogServer(), """{"id":1,"storagegroupID":1,"isMaster":"1","isEnabled":"1","path":"/images"}"""));
        var context = new HostedContext(server);

        await Action(p => p.Deployment.Fog.StorageGroupId = 3).CheckAsync(context, default);

        Assert.Equal(["Aucun nœud de stockage actif dans le groupe n° 3 : les postes ne trouveront pas l'image."], context.Problems);
    }

    [Fact]
    public async Task Capture_creates_what_is_missing_and_cleans_up()
    {
        var server = Server(taskStates: [1, 3, 4]).OnJson(HttpMethod.Post, "image", """{"id":7,"name":"Poste NTLike"}""");
        var context = new HostedContext(server);

        await Action().RunAsync(context, default);

        Assert.Equal(["image", "host", "host/5/task"], server.Requests.Where(r => r.Method == HttpMethod.Post).Select(r => r.Route));
        var host = JsonDocument.Parse(server.To(HttpMethod.Post, "host").Single().Body!).RootElement;
        Assert.Equal("NTLIKE-CAPTURE", host.GetProperty("name").GetString());
        Assert.Contains("00:15:5d:aa:bb:cc", host.ToString(), StringComparison.OrdinalIgnoreCase);
        var task = JsonDocument.Parse(server.To(HttpMethod.Post, "host/5/task").Single().Body!).RootElement;
        Assert.Equal(2, task.GetProperty("taskTypeID").GetInt32());
        Assert.Equal(["State", "Start"], context.Verbs);
        Assert.Single(server.To(HttpMethod.Delete, "host/5"));
        Assert.Empty(server.To(HttpMethod.Delete, "task/9/cancel"));
        Assert.Contains("Image « Poste NTLike » capturée.", context.Messages);
        Assert.Contains(42, context.Percents);
        Assert.Empty(context.Warnings);
    }

    [Theory]
    [InlineData(5, "annulée")]
    [InlineData(6, "l'échec")]
    public async Task Failed_capture_is_reported_and_cleaned(int state, string expected)
    {
        var server = Server(taskStates: [state]).OnJson(HttpMethod.Post, "image", """{"id":7,"name":"Poste NTLike"}""");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Action().RunAsync(new HostedContext(server), default));
        Assert.Contains(expected, error.Message);
        Assert.Single(server.To(HttpMethod.Delete, "task/9/cancel"));
        Assert.Single(server.To(HttpMethod.Delete, "host/5"));
    }

    /// <summary>FOG ajoute « - hôte date » au nom de la tâche ; la capture interrompue pouvait viser une autre image.</summary>
    [Theory]
    [InlineData("Poste NTLike")]
    [InlineData("Autre image")]
    public async Task Interrupted_capture_is_resumed_with_its_host(string image)
    {
        var active = $$"""{"data":[{"id":8,"hostID":5,"typeID":2,"stateID":1,"imageID":7,"name":"Capture NTLike : {{image}} - NTLIKE-CAPTURE 2026-12-28 09:00:00"}]}""";
        var server = Server(taskStates: [4], existingHost: true, active: active).OnJson(HttpMethod.Post, "image", """{"id":7,"name":"Poste NTLike"}""");
        await Action().RunAsync(new HostedContext(server), default);

        Assert.Empty(server.To(HttpMethod.Post, "host"));
        Assert.Empty(server.To(HttpMethod.Delete, "host/5/cancel"));
        Assert.Single(server.To(HttpMethod.Delete, "task/8/cancel"));
        Assert.Contains("\"imageID\":7", server.To(HttpMethod.Put, "host/5").Single().Body!.Replace(" ", "", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("PC-DIRECTION", "Poste du parc")]
    [InlineData("NTLIKE-CAPTURE", "Poste du parc")]
    [InlineData("AUTRE-CAPTURE", "Machine de capture NTLike")]
    public async Task A_mac_alone_never_authorizes_reusing_a_host(string name, string description)
    {
        var server = Server([4], existingHost: true, hostDetail: $$"""{"id":5,"name":"{{name}}","description":"{{description}}","imageID":7}""")
            .OnJson(HttpMethod.Post, "image", """{"id":7,"name":"Poste NTLike"}""");
        var context = new HostedContext(server);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Action().RunAsync(context, default));

        Assert.Equal(["State"], context.Verbs);
        Assert.All(server.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Theory]
    [InlineData("""{"hostID":5,"mac":"00:15:5d:aa:bb:cc","pending":1}""")]
    [InlineData("""{"hostID":5,"mac":"00:15:5d:aa:bb:cc"},{"hostID":8,"mac":"00155DAABBCC"}""")]
    [InlineData("""{"hostID":5,"mac":"00:15:5d:aa:bb:cc","imageIgnore":true}""")]
    [InlineData("""{"hostID":5}""")]
    public async Task Ambiguous_or_unverified_associations_stop_capture_before_writes(string rows)
    {
        var server = Server([4], associations: $$"""{"data":[{{rows}}]}""")
            .OnJson(HttpMethod.Post, "image", """{"id":7,"name":"Poste NTLike"}""");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Action().RunAsync(new HostedContext(server), default));

        Assert.All(server.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Fact]
    public async Task A_capture_host_with_another_mac_is_not_removed()
    {
        var server = Server([4], hosts: """{"data":[{"id":3,"name":"NTLIKE-CAPTURE","description":"Machine de capture NTLike"}]}""")
            .OnJson(HttpMethod.Post, "image", """{"id":7,"name":"Poste NTLike"}""");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Action().RunAsync(new HostedContext(server), default));

        Assert.All(server.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Theory]
    [InlineData("""{"id":8,"hostID":5,"typeID":1,"name":"Capture NTLike : Poste NTLike - NTLIKE-CAPTURE 2026-12-28 09:00:00"}""")]
    [InlineData("""{"id":8,"hostID":5,"typeID":2,"name":"Capture - NTLIKE-CAPTURE 2026-12-28 09:00:00"}""")]
    [InlineData("""{"id":8,"hostID":5,"typeID":2,"name":"Capture NTLike : A - NTLIKE-CAPTURE 2026-12-28 09:00:00"},{"id":9,"hostID":5,"typeID":2,"name":"Capture NTLike : B - NTLIKE-CAPTURE 2026-12-28 09:00:00"}""")]
    public async Task Capture_leaves_a_different_task_in_place(string tasks)
    {
        var server = Server([4], existingHost: true, active: $$"""{"data":[{{tasks}}]}""");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Action().RunAsync(new HostedContext(server), default));

        Assert.Contains("autre tâche", error.Message);
        Assert.All(server.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Fact]
    public async Task Cleanup_keeps_the_host_if_its_identity_changed()
    {
        var current = """{"id":5,"name":"NTLIKE-CAPTURE","description":"Machine de capture NTLike","imageID":7}""";
        var server = Server([4], currentHost: () => current).OnJson(HttpMethod.Post, "image", """{"id":7,"name":"Poste NTLike"}""");
        var context = new HostedContext(server)
        {
            OnStart = () =>
            {
                current = """{"id":5,"name":"PC-DIRECTION","description":"Poste du parc","imageID":7}""";
                return Task.CompletedTask;
            },
        };

        await Action().RunAsync(context, default);

        Assert.Contains("Nettoyage interrompu", Assert.Single(context.Warnings));
        Assert.Empty(server.To(HttpMethod.Delete, "host/5"));
    }

    [Theory]
    [InlineData("000000000000")]
    [InlineData("FFFFFFFFFFFF")]
    [InlineData("00155DAABBCC 00155DAABBCD")]
    public async Task Invalid_vm_addresses_stop_before_contacting_fog(string address)
    {
        var server = Server([4]);
        var context = new HostedContext(server) { Address = address };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Action().RunAsync(context, default));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task Host_of_somebody_else_is_kept()
    {
        var server = Server(taskStates: [4], hosts: """{"data":[{"id":3,"name":"NTLIKE-CAPTURE","description":"poste de Léa"}],"_links":{}}""")
            .OnJson(HttpMethod.Post, "image", """{"id":7,"name":"Poste NTLike"}""");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Action().RunAsync(new HostedContext(server), default));
        Assert.Contains("existe déjà", error.Message);
        Assert.DoesNotContain(server.Requests, r => r.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task Check_reports_hyper_v_the_host_name_and_the_rights_together()
    {
        var server = Server(taskStates: [4], hosts: """{"data":[{"id":3,"name":"NTLIKE-CAPTURE","description":"poste de Léa"}],"_links":{}}""")
            .On(HttpMethod.Post, "image", _ => FakeFogServer.Problem(System.Net.HttpStatusCode.Forbidden, "auth.forbidden", "Forbidden"))
            .On(HttpMethod.Post, "host", _ => FakeFogServer.Problem(System.Net.HttpStatusCode.BadRequest, "request.body_not_object", "Bad Request"));
        var context = new HostedContext(server) { Probe = new ProcessResult(1, "", "Hyper-V est absent : activez-le dans les fonctionnalités de Windows.\r\nAt C:\\x.ps1:1", TimeSpan.Zero) };

        await Action().CheckAsync(context, default);

        Assert.Equal(
            [
                "Hyper-V est absent : activez-le dans les fonctionnalités de Windows.",
                "L'hôte FOG « NTLIKE-CAPTURE » existe déjà : changez le nom de la machine de capture.",
                "Le compte de l'API FOG n'a pas le droit de créer des images.",
            ],
            context.Problems);
        Assert.All(server.Requests.Where(r => r.Method != HttpMethod.Get), r => Assert.Equal("[]", r.Body));
        Assert.Empty(((InMemoryFileSystem)context.Files).Files);
    }

    /// <summary>L'adresse de la machine se calcule avant sa création : un hôte laissé par un autre ordinateur est signalé avant la construction.</summary>
    [Theory]
    [InlineData(false, false, "L'hôte FOG « NTLIKE-CAPTURE » existe déjà : changez le nom de la machine de capture.")]
    [InlineData(true, true, "Une autre tâche est active sur « NTLIKE-CAPTURE ». La capture ne l’annule pas.")]
    [InlineData(true, false, null)]
    public async Task Check_reports_what_would_stop_the_capture_after_the_build(bool sameAddress, bool busy, string? expected)
    {
        var server = Server(
            [4],
            existingHost: sameAddress,
            hosts: """{"data":[{"id":5,"name":"NTLIKE-CAPTURE","description":"Machine de capture NTLike"}]}""",
            active: busy ? """{"data":[{"id":8,"hostID":5,"typeID":1,"name":"Déploiement - NTLIKE-CAPTURE 2026-12-28 09:00:00"}]}""" : null);
        var context = new HostedContext(server);

        await Action().CheckAsync(context, default);

        Assert.Equal(expected is null ? [] : [expected], context.Problems);
        Assert.All(server.Requests.Where(r => r.Method != HttpMethod.Get), r => Assert.Equal("[]", r.Body));
    }

    [LiveFogFact]
    public async Task Real_server_accepts_the_capture_and_ends_clean()
    {
        static string Variable(string name) => Environment.GetEnvironmentVariable("NTLIKE_FOG_" + name)!;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var preset = Preset(p =>
        {
            var fog = p.Deployment.Fog;
            fog.ServerUrl = Variable("URL");
            fog.ApiToken = SecretValue.FromPlain(Variable("TOKEN"));
            fog.CaFingerprint = Variable("CA_FINGERPRINT");
            fog.ImageName = "nd-capture-" + suffix;
            fog.Capture.HostName = "nd-" + suffix;
        });
        using var client = await FogApiClient.CreateAsync(FogApiClientOptions.FromPreset(preset.Deployment.Fog));
        var context = new HostedContext(null) { Address = "02155D" + suffix[..6] };
        FogHost? during = null;
        context.OnStart = async () =>
        {
            // Aucune machine ne démarre : la tâche est vérifiée puis annulée, comme depuis l'interface de FOG.
            during = await client.FindHostByNameAsync("nd-" + suffix);
            var task = Assert.Single(await client.ListActiveTasksAsync(), t => t.HostId == during!.Id);
            Assert.Equal(FogTaskTypes.Capture, task.TypeId);
            Assert.True(await client.CancelTaskAsync(task.Id!.Value));
        };
        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => FogCapturePlanner.CreateAction(Deploy.Global(preset)).RunAsync(context, default));
            Assert.Contains("annulée", error.Message);
            Assert.NotNull(during);
            Assert.Null(await client.FindHostByNameAsync("nd-" + suffix));
            Assert.Empty(context.Warnings);
        }
        finally
        {
            if (await client.FindImageByNameAsync("nd-capture-" + suffix) is { Id: { } image })
            {
                await client.DeleteImageAsync(image);
            }
        }
    }

    /// <summary>Capture tuée puis reprise pour une autre image, groupe de stockage et image protégée, sur un vrai serveur.</summary>
    [LiveFogFact]
    public async Task Real_server_resumes_a_killed_capture_in_the_chosen_group_and_keeps_a_protected_image()
    {
        static string Variable(string name) => Environment.GetEnvironmentVariable("NTLIKE_FOG_" + name)!;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var group = 0;
        FogCaptureAction Capture(string image, string? host = null) => Action(p =>
        {
            var fog = p.Deployment.Fog;
            fog.ServerUrl = Variable("URL");
            fog.ApiToken = SecretValue.FromPlain(Variable("TOKEN"));
            fog.CaFingerprint = Variable("CA_FINGERPRINT");
            fog.ImageName = $"nd-{image}-{suffix}";
            fog.StorageGroupId = group;
            fog.Capture.HostName = host ?? "nd-" + suffix;
        });
        using var client = await FogApiClient.CreateAsync(FogApiClientOptions.FromPreset(Capture("a").Fog));
        async Task<int> CreateAsync(string fogClass, System.Text.Json.Nodes.JsonObject body) => (await client.SendAsync(HttpMethod.Post, fogClass, body: body))!.Value.GetProperty("id").GetInt32();
        group = await CreateAsync("storagegroup", new() { ["name"] = "nd-groupe-" + suffix });
        var node = await CreateAsync("storagenode", new()
        {
            ["name"] = "nd-noeud-" + suffix, ["storagegroupID"] = group, ["isMaster"] = "1", ["isEnabled"] = "1", ["ip"] = "127.8." + (group % 250) + ".9", ["path"] = "/images",
            ["ftppath"] = "/images", ["user"] = "nd", ["pass"] = "nd", ["interface"] = "lo", ["maxClients"] = 10,
        });
        var address = "02155D" + suffix[..6];
        var tasks = new List<FogTask>();
        var host = 0;
        HostedContext Machine() => new(null)
        {
            Address = address,
            Probe = FakeProcessRunner.Ok("MAC : " + address),
            OnStart = async () =>
            {
                host = (await client.FindHostByNameAsync("nd-" + suffix))!.Id!.Value;
                tasks.Add(Assert.Single(await client.ListActiveTasksAsync(), t => t.HostId == host));
                await client.CancelTaskAsync(tasks[^1].Id!.Value);
            },
        };
        try
        {
            // Nouvelle image, puis la même déjà connue. L'hôte est ensuite recréé avec sa tâche, comme après une coupure.
            await Assert.ThrowsAsync<InvalidOperationException>(() => Capture("a").RunAsync(Machine(), default));
            var image = (await client.FindImageByNameAsync("nd-a-" + suffix))!.Id!.Value;
            host = (await client.RegisterHostAsync(new FogHostRegistration
            {
                Name = "nd-" + suffix, Macs = [FogMacAddress.Normalize(address)], Description = FogCaptureAction.HostDescription, ImageId = image,
            })).Id!.Value;
            var left = await client.CreateCaptureTaskAsync(host, "Capture NTLike : nd-a-" + suffix, shutdown: true, wol: false);
            var context = Machine();
            await Capture("b").CheckAsync(context, default);
            Assert.Empty(context.Problems);
            Assert.Contains("annulée", (await Assert.ThrowsAsync<InvalidOperationException>(() => Capture("b").RunAsync(context, default))).Message);
            Assert.DoesNotContain(await client.ListActiveTasksAsync(), t => t.Id == left);
            Assert.Equal([group, group], tasks.Select(t => t.StorageGroupId));
            Assert.Equal([node, node], tasks.Select(t => t.StorageNodeId));

            // Un autre ordinateur a laissé son hôte : le contrôle préalable le dit.
            host = (await client.RegisterHostAsync(new FogHostRegistration { Name = "nd-" + suffix, Macs = ["02:15:5d:00:00:01"], Description = FogCaptureAction.HostDescription })).Id!.Value;
            context = Machine();
            await Capture("a").CheckAsync(context, default);
            Assert.Contains("existe déjà", Assert.Single(context.Problems));

            await client.UpdateImageAsync(image, new FogImageDefinition { Protected = true });
            context = Machine();
            await Capture("a", "nd2-" + suffix).CheckAsync(context, default);
            Assert.Contains("protégée", Assert.Single(context.Problems));
            Assert.Contains("protégée", (await Assert.ThrowsAsync<InvalidOperationException>(() => Capture("a", "nd2-" + suffix).RunAsync(context, default))).Message);
            Assert.Null(await client.FindHostByNameAsync("nd2-" + suffix));
        }
        finally
        {
            if (await client.FindHostByNameAsync("nd-" + suffix) is { Id: { } left })
            {
                await client.DeleteHostAsync(left);
            }

            foreach (var name in new[] { "nd-a-", "nd-b-" })
            {
                if (await client.FindImageByNameAsync(name + suffix) is { Id: { } image })
                {
                    await client.UpdateImageAsync(image, new FogImageDefinition { Protected = false });
                    await client.DeleteImageAsync(image);
                }
            }

            await client.DeleteAsync("storagenode", node);
            await client.DeleteAsync("storagegroup", group);
        }
    }

    private static PwshResult Machine(string action, string virtualSwitch, string switchType, string notes)
    {
        var context = Deploy.Global(Preset(p => p.Deployment.Fog.Capture.VirtualSwitch = virtualSwitch));
        var directory = Directory.CreateTempSubdirectory("ntlike-hv-");
        try
        {
            var script = Path.Combine(directory.FullName, "machine.ps1");
            File.WriteAllText(script, FogCapturePlanner.MachineScript(context), new System.Text.UTF8Encoding(true));
            return PwshRunner.Run($$"""
                function Get-Service { [pscustomobject]@{ Status = 'Running' } }
                function Get-VMSwitch { [pscustomobject]@{ Name = 'FOG'; SwitchType = '{{switchType}}' } }
                function Get-VM { [pscustomobject]@{ Name = 'NTLIKE-CAPTURE'; Notes = '{{notes}}'; State = 'Running' } }
                function Start-VM { param($VM) Write-Host 'DEMARRAGE VM' }
                function Stop-VM { param($VM, [switch]$TurnOff, [switch]$Force) }
                function Remove-VM { param($VM, [switch]$Force) Write-Host 'ANCIENNE SUPPRIMEE' }
                function New-VM { param($Name, $Generation, $MemoryStartupBytes, $VHDPath, $SwitchName, $Path) Write-Host "MEMOIRE $MemoryStartupBytes GENERATION $Generation $SwitchName"; 'vm' }
                function Set-VM { param($VM, $Notes, [switch]$StaticMemory, $ProcessorCount, $CheckpointType, $AutomaticStartAction, $AutomaticStopAction) }
                function Get-VMNetworkAdapter { param($VM) $a = [pscustomobject]@{ MacAddress = '{{Mac}}' }; $a | Add-Member ScriptMethod ToString { 'carte' } -Force; $a }
                function Set-VMNetworkAdapter { param($VMNetworkAdapter, $StaticMacAddress) Write-Host "MAC $StaticMacAddress" }
                function Set-VMFirmware { param($VM, $EnableSecureBoot, $BootOrder) Write-Host "SECUREBOOT $EnableSecureBoot DEMARRAGE $BootOrder" }
                & '{{script}}' -Action {{action}}
                if ($LASTEXITCODE) { exit $LASTEXITCODE }
                """);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static FogCaptureAction Action(Action<Preset>? configure = null) => FogCapturePlanner.CreateAction(Deploy.Global(Preset(configure)));

    private static FakeFogServer Groups(FakeFogServer server, string node) => server
        .OnJson(HttpMethod.Get, "storagegroup", """{"data":[{"id":1,"name":"default"},{"id":3,"name":"site B"}]}""")
        .OnJson(HttpMethod.Get, "storagenode", $$"""{"data":[{{node}}]}""");

    private static FakeFogServer Server(int[] taskStates, bool existingHost = false, string? hosts = null, string? hostDetail = null, string? associations = null, string? active = null, Func<string>? currentHost = null, string? image = null, FakeFogServer? server = null)
    {
        const string Host = """{"id":5,"name":"NTLIKE-CAPTURE","description":"Machine de capture NTLike","imageID":7,"pending":false,"primac":"00:15:5d:aa:bb:cc","macs":["00:15:5d:aa:bb:cc"]}""";
        const string Empty = """{"data":[],"_links":{}}""";
        var polls = taskStates.Select(s => (Func<HttpResponseMessage>)(() => FakeFogServer.Json($$"""{"id":9,"stateID":{{s}},"pct":42,"hostID":5}"""))).ToArray();
        return (server ?? new FakeFogServer())
            .OnJson(HttpMethod.Get, "system/info", """{"version":"1.8.1"}""")
            .OnJson(HttpMethod.Get, "whoami", "{}")
            .OnJson(HttpMethod.Get, "image", image is null ? Empty : $$"""{"data":[{{image}}]}""")
            .OnJson(HttpMethod.Get, "image/7", """{"id":7,"name":"Poste NTLike","isEnabled":1}""")
            .OnJson(HttpMethod.Get, "macaddressassociation", associations ?? (existingHost ? """{"data":[{"id":1,"hostID":5,"mac":"00:15:5d:aa:bb:cc","pending":false,"primary":true,"clientIgnore":false,"imageIgnore":false}],"_links":{}}""" : Empty))
            .OnJson(HttpMethod.Get, "host", hosts ?? Empty)
            .On(HttpMethod.Get, "host/5", _ => FakeFogServer.Json(currentHost?.Invoke() ?? hostDetail ?? Host))
            .OnJson(HttpMethod.Put, "host/5", Host)
            .OnJson(HttpMethod.Post, "host", Host)
            .OnSequence(HttpMethod.Get, "task/current", () => FakeFogServer.Json(active ?? Empty), () => FakeFogServer.Json(Empty))
            .OnJson(HttpMethod.Delete, "task/8/cancel", "{}")
            .OnJson(HttpMethod.Post, "host/5/task", """{"tasks":[{"id":9}]}""")
            .OnSequence(HttpMethod.Get, "task/9", polls)
            .OnJson(HttpMethod.Delete, "host/5/cancel", "{}")
            .OnJson(HttpMethod.Delete, "task/9/cancel", "{}")
            .OnJson(HttpMethod.Delete, "host/5", "{}");
    }

    private static Preset Preset(Action<Preset>? configure = null) => Deploy.Preset(p =>
    {
        var fog = p.Deployment.Fog;
        fog.Enabled = true;
        fog.InstallClient = false;
        fog.ServerUrl = FakeFogServer.ServerUrl;
        fog.ApiToken = SecretValue.FromPlain("jeton-secret");
        fog.Capture.Enabled = true;
        configure?.Invoke(p);
    });

    private sealed class HostedContext(FakeFogServer? server) : IHostedActionContext, IFogCaptureClientFactory
    {
        private readonly FakeProcessRunner _runner = new();

        public string Address { get; init; } = Mac;

        public Func<Task>? OnStart { get; set; }

        public ProcessResult Probe { get; init; } = FakeProcessRunner.Ok("Commutateur : ABCDEF012345\r\nMAC : " + Mac + "\r\n");

        public List<string> Problems { get; } = [];

        public List<string> Messages { get; } = [];

        public List<string> Warnings { get; } = [];

        public List<double> Percents { get; } = [];

        public IEnumerable<string> Verbs => _runner.CommandLines.Select(c => c[(c.LastIndexOf(' ') + 1)..]);

        public IProcessRunner Processes
        {
            get
            {
                _runner.On("-Action Probe", Probe);
                _runner.On("-Action State", FakeProcessRunner.Ok(Address + " Off\r\n"));
                return _runner.OnAsync(r => r.Arguments.EndsWith("Start", StringComparison.Ordinal), async (_, _, _) =>
                {
                    await (OnStart?.Invoke() ?? Task.CompletedTask);
                    return FakeProcessRunner.Ok();
                });
            }
        }

        public IFileSystem Files { get; } = new InMemoryFileSystem();

        public IToolLocator Tools => DefaultToolLocator.Instance;

        public T? GetService<T>()
            where T : class => server is null ? null : this as T;

        public void Report(string message) => Messages.Add(message);

        public void ReportProgress(double percent) => Percents.Add(percent);

        public void Warn(string message) => Warnings.Add(message);

        public void Fail(string message) => Problems.Add(message);

        public Task<FogApiClient> CreateAsync(FogApiClientOptions options, CancellationToken cancellationToken) =>
            Task.FromResult(new FogApiClient(options with { Delay = (_, _) => Task.CompletedTask }, server));
    }
}
