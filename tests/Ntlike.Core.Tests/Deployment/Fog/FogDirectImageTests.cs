using System.Diagnostics;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Image FOG d'un système Linux faite sans FOS : plan, envoi par SSH, définition.</summary>
public sealed class FogDirectImageTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("ntlike-fog-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Plan_makes_the_disk_and_the_image_while_the_system_is_open_then_sends_it()
    {
        var plan = Plan(p =>
        {
            // Le compte de l'installeur n'est pas dans l'image : l'image FOG le reçoit des étapes de fin d'installation.
            p.Linux.Install.Enabled = true;
            p.Linux.Identity.Accounts.Add(new() { Name = "marie", Administrator = true, Password = SecretValue.FromPlain("mot de passe de marie") });
        });

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        var names = plan.Steps.Select(Name).ToList();
        Assert.Equal(
            ["fog-image-disk", "fog-image-install", "fog-image-boot", "fog-image-save", "linux-pack"],
            names.SkipWhile(n => n != "fog-image-disk").Take(5));
        Assert.Single(names, n => n == "fog-image-save");
        Assert.True(names.IndexOf("linux-close") < names.IndexOf("fog-image-publish"));

        Assert.Equal("ntl_disk_open fog '' '' ext4 0\nntl_disk_do fog <<<ntl_disk_system", Script(plan, "fog-image-disk").Body.Trim());
        var install = Script(plan, "fog-image-install");
        Assert.Contains("ntl_disk_install fog", install.Body);
        Assert.DoesNotContain("mot de passe de marie", install.Body + string.Join('\n', plan.Steps.SelectMany(s => s.Actions).OfType<HostedAction>().SelectMany(a => a.Details)));
        Assert.Contains(install.Secrets.Values, v => v.StartsWith("$6$", StringComparison.Ordinal));
        var save = Script(plan, "fog-image-save");
        Assert.Contains("ntl_fog_image \"$NTL_SESSION/disks/fog/disk.raw\" \"$OUTPUT\" 6", save.Body);
        Assert.EndsWith(@"FOG\Images\Postes-Linux", save.HostPaths["OUTPUT"]);
        var tools = plan.Steps.SelectMany(s => s.Actions).OfType<OpenLinuxSessionAction>().Single().Tools;
        Assert.Contains("partclone.extfs", tools);
        Assert.All(tools, t => Assert.Contains(t, LinuxTools.Programs));

        var send = plan.Steps.SelectMany(s => s.Actions).OfType<PublishFogImageAction>().Single();
        Assert.Equal("fog capture", send.Command);
        Assert.Equal((FogOperatingSystems.Linux, 1, "5", "Postes-Linux"), (send.Image.OsId, send.Image.ImageTypeId, send.Image.Format, send.Image.Path));
        Assert.DoesNotContain("mot-secret", send.ToString() + string.Join('\n', send.Details), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Chosen_variant_disk_and_compression_are_followed()
    {
        var plan = Plan(p =>
        {
            p.Deployment.Fog.ImageCompression = 19;
            (p.Deployment.Fog.Capture.Variant, p.Deployment.Fog.Capture.FileSystem, p.Deployment.Fog.Capture.SwapMb) = ("ubuntu-server", "xfs", 2048);
        });

        Assert.Contains("ntl_disk_open fog '' '' xfs 2048", Script(plan, "fog-image-disk").Body);
        Assert.Contains("\"$OUTPUT\" 19", Script(plan, "fog-image-save").Body);
        Assert.Equal("Ubuntu Server", plan.Steps.Single(s => Name(s) == "fog-image-save").TargetLabel);
    }

    [Fact]
    public void Machine_captures_the_same_disk_with_fos()
    {
        var plan = Plan(p => p.Deployment.Fog.Capture.Method = FogCaptureMethod.Machine);

        var names = plan.Steps.Select(Name).ToList();
        Assert.Contains("fog-image-convert", names);
        Assert.DoesNotContain("fog-image-save", names);
        Assert.Equal(["fog-capture-check", "fog-capture"], names.TakeLast(2));
        Assert.Contains("ntl_disk_open fog \"$NTL_SESSION/fog.raw\" 40960 ext4 0", Script(plan, "fog-image-disk").Body);
        Assert.EndsWith(@"Capture\NTLIKE-CAPTURE.vhdx", Script(plan, "fog-image-convert").HostPaths["OUTPUT"]);
        Assert.Equal(FogOperatingSystems.Linux, plan.Steps[^1].Actions.OfType<FogCaptureAction>().Single().Image.OsId);
    }

    [Fact]
    public void Missing_variant_and_missing_access_are_said()
    {
        var absent = Plan(p => p.Deployment.Fog.Capture.Variant = "bureau");
        Assert.Contains(absent.Issues, i => i.Code == "NTL-FOG-038");
        Assert.DoesNotContain(absent.Steps, s => Name(s).StartsWith("fog-image", StringComparison.Ordinal));

        var local = Plan(p => p.Deployment.Fog.Ssh.Enabled = false);
        Assert.Contains(local.Issues, i => i is { Code: "NTL-FOG-037", Severity: IssueSeverity.Info });
        Assert.Contains(local.Steps, s => Name(s) == "fog-image-save");
        Assert.DoesNotContain(local.Steps, s => Name(s) == "fog-image-publish");
    }

    /// <summary>L'image vient de l'étape d'avant : le contrôle ne l'attend pas déjà dans FOG, sauf si rien n'est envoyé.</summary>
    [Theory]
    [InlineData(FogCaptureMethod.Direct, true, true)]
    [InlineData(FogCaptureMethod.Machine, true, true)]
    [InlineData(FogCaptureMethod.Direct, false, false)]
    public async Task Registration_is_checked_against_the_image_that_the_plan_makes(FogCaptureMethod method, bool hasAccess, bool isExpected)
    {
        using var server = new FogServerModel();
        var plan = Plan(p =>
        {
            var fog = p.Deployment.Fog;
            (fog.Capture.Method, fog.Ssh.Enabled) = (method, hasAccess);
            (fog.Publish.Enabled, fog.Publish.CreateImage, fog.Registration.Enabled) = (true, false, true);
        });
        var names = plan.Steps.Select(Name).ToList();
        Assert.Equal(isExpected, names.Exists(n => n is "fog-image-publish" or "fog-capture"));
        Assert.Equal("fog-publish", names[^1]);
        var publish = plan.Steps[^1].Actions.OfType<FogPublishAction>().Single();
        var context = new Context(server, Images());

        await publish.CheckAsync(context, default);

        Assert.Equal(isExpected ? 0 : 1, context.Problems.Count);
        Assert.Empty(server.Writes);

        // L'étape d'avant a échoué : l'inscription reste refusée, et rien n'est créé.
        await Assert.ThrowsAsync<InvalidOperationException>(() => publish.RunAsync(context, default));
        Assert.Empty(server.Writes);

        server.Add("image", new() { ["name"] = "Postes Linux" });
        await publish.RunAsync(context, default);
        Assert.NotEmpty(server.Setting("FOG_QUICKREG_IMG_ID"));
    }

    [Fact]
    public async Task New_image_is_sent_then_defined()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var server = new FogServerModel();
        var context = new Context(server, Images());
        await Action(Local("a")).RunAsync(context, default);

        Assert.Equal(["d1.mbr", "d1.partitions", "d1p4.img"], Directory.EnumerateFiles(Images() + "/Postes-Linux").Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Images() + "/dev"));
        var image = server.Named("image", "Postes Linux");
        Assert.Equal(("50", "1", "5", "1000:2000:", "512"), (Text(image, "osID"), Text(image, "imageTypeID"), Text(image, "format"), Text(image, "size"), Text(image, "sectorsize")));
        Assert.Contains("Image « Postes Linux » prête à déployer.", context.Messages);
        Assert.Equal(100, context.Percents[^1]);
    }

    [Fact]
    public async Task New_image_is_attached_to_the_requested_group_before_reporting_success()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var server = new FogServerModel();
        server.Add("storagegroup", new() { ["name"] = "site B" }, id: 2);
        server.Add("storagenode", new() { ["name"] = "site B", ["storagegroupID"] = 2, ["ip"] = "127.0.0.1" }, id: 2);
        var context = new Context(server, Images());
        var action = Action(Local("new-group"));
        action.Fog.StorageGroupId = 2;

        await action.RunAsync(context, default);

        var association = Assert.Single(server.All("imageassociation"));
        Assert.Equal(Text(server.Named("image", "Postes Linux"), "id"), Text(association, "imageID"));
        Assert.Equal("2", Text(association, "storagegroupID"));
        Assert.Equal("1", Text(association, "primary"));
        Assert.Contains("Image « Postes Linux » prête à déployer.", context.Messages);
    }

    [Fact]
    public async Task Known_image_keeps_its_folder_and_loses_its_old_files()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var server = new FogServerModel();
        server.Add("image", new() { ["name"] = "Postes Linux", ["path"] = "salle12", ["osID"] = "9", ["imageTypeID"] = "2", ["format"] = "0", ["generation"] = "3" }, id: 7);
        Directory.CreateDirectory(Images() + "/salle12");
        File.WriteAllText(Images() + "/salle12/d1p9.img", "ancien");

        // Envoi interrompu : un fichier déjà là, un autre qui n'a plus lieu d'être.
        var local = Local("b");
        var staging = Directory.CreateDirectory(Images() + "/dev/ntlike-salle12").FullName;
        File.Copy(local + "/d1p4.img", staging + "/d1p4.img");
        File.SetLastWriteTimeUtc(staging + "/d1p4.img", File.GetLastWriteTimeUtc(local + "/d1p4.img"));
        File.WriteAllText(staging + "/d1p8.img", "reste");

        var context = new Context(server, Images());
        await Action(local).RunAsync(context, default);

        Assert.Equal(["d1.mbr", "d1.partitions", "d1p4.img"], Directory.EnumerateFiles(Images() + "/salle12").Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(staging + "/d1p4.img", context.Shell!.Uploaded);
        var image = server.Named("image", "Postes Linux");
        Assert.Equal(("salle12", "50", "1", "5", "3"), (Text(image, "path"), Text(image, "osID"), Text(image, "imageTypeID"), Text(image, "format"), Text(image, "generation")));
    }

    [Fact]
    public async Task Protected_image_is_never_replaced()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var server = new FogServerModel();
        server.Add("image", new() { ["name"] = "Postes Linux", ["path"] = "salle12", ["protected"] = "1" }, id: 7);
        var context = new Context(server, Images());

        await Action(Local("c")).CheckAsync(context, default);
        Assert.Contains("L'image FOG « Postes Linux » est protégée contre l'écrasement.", context.Problems);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Action(Local("c")).RunAsync(context, default));
    }

    /// <summary>L'image va où les postes la liront : le nœud maître de son groupe, par son propre accès si c'est une autre machine.</summary>
    [Fact]
    public async Task Image_goes_to_the_node_of_its_storage_group()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var server = new FogServerModel();
        server.Add("storagegroup", new() { ["name"] = "site B" }, id: 2);
        server.Add("storagenode", new() { ["name"] = "nas-b", ["isMaster"] = "1", ["isEnabled"] = "1", ["storagegroupID"] = 2, ["ip"] = "203.0.113.7" }, id: 2);
        server.Add("image", new() { ["name"] = "Postes Linux", ["path"] = "salle12" }, id: 7);
        server.Add("imageassociation", new() { ["imageID"] = 7, ["storagegroupID"] = 1, ["primary"] = "1" }, id: 70);
        var local = Local("n");
        var action = Action(local);

        // Sans accès au nœud, rien ne part ailleurs, et rien n'est dit prêt.
        action.Fog.StorageGroupId = 2;
        var context = new Context(server, Images());
        await action.CheckAsync(context, default);
        Assert.Equal(["Image à envoyer au nœud de stockage « nas-b » (203.0.113.7) : indiquez son accès SSH."], context.Problems);
        await Assert.ThrowsAsync<InvalidOperationException>(() => action.RunAsync(context, default));
        Assert.Empty(server.Writes);
        Assert.False(Directory.Exists(Images() + "/salle12"));

        var plan = Plan(p =>
        {
            p.Deployment.Fog.StorageGroupId = 2;
            p.Deployment.Fog.Capture.Ssh = new() { Enabled = true, Port = 2222, UserName = "stockage", Password = SecretValue.FromPlain("mot-du-noeud") };
        });
        action = plan.Steps.SelectMany(s => s.Actions).OfType<PublishFogImageAction>().Single() with { Folder = local };
        context = new Context(server, Images());
        await action.CheckAsync(context, default);
        await action.RunAsync(context, default);
        Assert.Empty(context.Problems);
        Assert.All(context.Connections, c => Assert.Equal(("203.0.113.7", 2222, "stockage", "Mot de passe SSH du nœud de stockage FOG"), (c.Host, c.Port, c.UserName, c.Purpose)));
        Assert.True(File.Exists(Images() + "/salle12/d1p4.img"));
        Assert.Contains("Image « Postes Linux » prête à déployer.", context.Messages);
        Assert.Equal(["1:0", "2:1"], server.All("imageassociation").Select(a => a["storagegroupID"] + ":" + a["primary"]).Order(StringComparer.Ordinal));

        // Sans groupe dans le preset, une image connue reste où elle est.
        action.Fog.StorageGroupId = null;
        context = new Context(server, Images());
        await action.RunAsync(context, default);
        Assert.Equal("203.0.113.7", context.Connections[^1].Host);

        // Un autre hôte que le nœud, choisi par l'utilisateur, est employé ; l'image n'est pas dite prête.
        action.Fog.Capture.Ssh.Host = "192.0.2.9";
        context = new Context(server, Images());
        action = action with { Ssh = FogSshSettings.ForImages(action.Fog)! };
        await action.CheckAsync(context, default);
        await action.RunAsync(context, default);
        Assert.Empty(context.Problems);
        Assert.Contains("Les postes liront l'image sur le nœud « nas-b » (203.0.113.7), et non sur 192.0.2.9.", context.Messages);
        Assert.DoesNotContain(context.Messages, m => m.Contains("prête", StringComparison.Ordinal));
    }

    /// <summary>FOG connaît son propre nœud par une autre adresse que celle de l'accès SSH : c'est la même machine.</summary>
    [Fact]
    public async Task Server_is_known_by_any_of_its_addresses()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        foreach (var address in new[] { "127.0.0.1", System.Net.Dns.GetHostName(), FakeFogServer.ServerUrl.Split('/')[2] })
        {
            var server = new FogServerModel();
            server.Named("storagenode", "principal")["ip"] = address;
            var context = new Context(server, Images());
            await Action(Local("s")).CheckAsync(context, default);
            Assert.True(context.Problems.Count == 0, address + " : " + string.Join('\n', context.Problems));
        }
    }

    [Fact]
    public async Task Unknown_ssh_destination_never_receives_the_image_by_default()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var server = new FogServerModel();
        server.Named("storagenode", "principal")["ip"] = "203.0.113.7";
        var tools = LocalShell.FakeTools(_directory);
        foreach (var command in new[] { "ip", "hostname" })
        {
            File.WriteAllText(tools + "/" + command, "#!/bin/sh\nexit 1\n");
            File.SetUnixFileMode(tools + "/" + command, (UnixFileMode)0x1ED);
        }

        var context = new Context(server, Images()) { Programs = tools };
        var action = Action(Local("no-address"));
        await action.CheckAsync(context, default);
        Assert.Contains("203.0.113.7", Assert.Single(context.Problems));
        await Assert.ThrowsAsync<InvalidOperationException>(() => action.RunAsync(context, default));
        Assert.Empty(context.Shell!.Uploaded);
        Assert.Empty(server.Writes);
        Assert.DoesNotContain(context.Messages, m => m.Contains("prête", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Old_primary_stays_if_fog_does_not_confirm_the_new_group(bool missing)
    {
        using var server = new FogServerModel();
        server.Add("imageassociation", new() { ["imageID"] = 7, ["storagegroupID"] = 1, ["primary"] = "1" }, id: 70);
        if (!missing)
        {
            server.Add("imageassociation", new() { ["imageID"] = 7, ["storagegroupID"] = 2, ["primary"] = "0" }, id: 71);
        }

        // L’API accepte l’écriture mais son inventaire ne change pas.
        server.Intercept = request => request.Method == HttpMethod.Put && !request.RequestUri!.AbsolutePath.EndsWith("/70", StringComparison.Ordinal)
            ? new HttpResponseMessage(System.Net.HttpStatusCode.Accepted)
            : null;
        using var client = server.Client();

        await Assert.ThrowsAsync<InvalidOperationException>(() => FogImageDestination.AttachAsync(client, 7, 2, default));

        Assert.Equal("1", server.All("imageassociation")[0]["primary"]!.ToString());
        Assert.DoesNotContain("PUT imageassociation/70", server.Writes);
    }

    [Fact]
    public async Task Group_without_a_node_stops_before_opening_ssh()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var server = new FogServerModel();
        server.Add("storagegroup", new() { ["name"] = "site B" }, id: 2);
        var context = new Context(server, Images());
        server.Add("storagenode", new() { ["name"] = "sans groupe", ["isMaster"] = "1" });
        var action = Action(Local("g"));
        action.Fog.StorageGroupId = 2;
        await action.CheckAsync(context, default);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => action.RunAsync(context, default));
        Assert.Equal("Aucun nœud de stockage actif dans le groupe n° 2 : les postes ne trouveront pas l'image.", Assert.Single(context.Problems));
        Assert.Equal(context.Problems[0], error.Message);
        Assert.Empty(context.Connections);
        Assert.Empty(server.Writes);
    }

    /// <summary>Seul ce qui manque compte pour la place : un envoi coupé reprend, une image à refaire repart entière.</summary>
    [Theory]
    [InlineData(false, 1, 0)]
    [InlineData(true, 1, 1)]
    [InlineData(false, 0, 1)]
    public async Task Resumed_sending_only_needs_room_for_the_rest(bool isRebuilt, int freeKb, int problems)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var local = Local("e");
        File.WriteAllText(local + "/d1p4.img", new string('x', 5_000_000));
        var staging = Directory.CreateDirectory(Images() + "/dev/ntlike-Postes-Linux").FullName;
        File.Copy(local + "/d1p4.img", staging + "/d1p4.img");
        File.SetLastWriteTimeUtc(staging + "/d1p4.img", File.GetLastWriteTimeUtc(local + "/d1p4.img"));
        var context = new Context(new FogServerModel(), Images()) { Programs = LocalShell.FakeFree(_directory, freeKb) };

        await (Action(local) with { IsRebuilt = isRebuilt }).CheckAsync(context, default);
        Assert.Equal(problems, context.Problems.Count);

        // Un reste d'envoi, effacé avant la suite, rend sa place.
        File.WriteAllText(staging + "/d1p4.img.ntlike-part", new string('x', 6_000_000));
        context.Problems.Clear();
        await (Action(local) with { IsRebuilt = isRebuilt }).CheckAsync(context, default);
        Assert.Empty(context.Problems);
    }

    [Fact]
    public async Task Check_says_when_the_folder_is_missing()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var context = new Context(new FogServerModel(), _directory + "/absent");
        await Action(Local("d")).CheckAsync(context, default);
        Assert.Equal([_directory + "/absent n'existe pas sur le serveur FOG."], context.Problems);
    }

    private static string? Text(System.Text.Json.Nodes.JsonObject item, string name) => item[name]?.ToString();

    private string Images() => Directory.CreateDirectory(_directory + "/images/dev").Parent!.FullName;

    private string Local(string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_directory, name)).FullName;
        File.WriteAllText(folder + "/d1.partitions", "label: gpt\n");
        File.WriteAllText(folder + "/d1.mbr", "table");
        File.WriteAllText(folder + "/d1p4.img", "contenu");
        File.WriteAllText(folder + "/ntlike.size", "1000:2000:");
        return folder;
    }

    private static PublishFogImageAction Action(string folder)
    {
        var plan = Plan(_ => { });
        return plan.Steps.SelectMany(s => s.Actions).OfType<PublishFogImageAction>().Single() with { Folder = folder };
    }

    private static string Name(PlanStep step) => step.Id.Split(':')[1];

    private static LinuxScript Script(BuildPlan plan, string name) => plan.Steps.Single(s => Name(s) == name).Actions.OfType<LinuxScriptAction>().Single().Script;

    private static BuildPlan Plan(Action<Preset> change)
    {
        var preset = new Preset { Name = "Postes Linux", System = PresetSystem.Linux };
        var fog = preset.Deployment.Fog;
        (fog.Enabled, fog.ServerUrl, fog.ApiToken) = (true, FakeFogServer.ServerUrl, SecretValue.FromPlain("fog_" + new string('a', 128)));
        fog.InstallClient = false;
        (fog.Ssh.Enabled, fog.Ssh.UserName, fog.Ssh.Password) = (true, "fogadmin", SecretValue.FromPlain("mot-secret"));
        fog.Capture.Enabled = true;
        change(preset);
        return new PlanBuilder().Build(preset, new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = LinuxSamples.UbuntuServer() });
    }

    /// <summary>Serveur dont les commandes s'exécutent vraiment, sur ce système ; <c>/images</c> est un dossier de l'essai.</summary>
    private sealed class Context(FogServerModel server, string images) : FogConnector, IHostedActionContext, IFogCaptureClientFactory, IFogServerShellFactory
    {
        public override Task<FogApiClient> ConnectAsync(FogApiClientOptions options, CancellationToken cancellationToken) => Task.FromResult(server.Client());

        public LocalShell? Shell { get; private set; }

        public List<FogSshSettings> Connections { get; } = [];

        /// <summary>Dossier de programmes du serveur, avant ceux du système.</summary>
        public string? Programs { get; init; }

        public List<string> Messages { get; } = [];

        public List<string> Problems { get; } = [];

        public List<double> Percents { get; } = [];

        public IProcessRunner Processes => throw new NotSupportedException();

        public IFileSystem Files => throw new NotSupportedException();

        public IToolLocator Tools => DefaultToolLocator.Instance;

        public T? GetService<T>()
            where T : class => this as T;

        public void Report(string message) => Messages.Add(message);

        public void ReportProgress(double percent) => Percents.Add(percent);

        public void Warn(string message) => Messages.Add(message);

        public void Fail(string message) => Problems.Add(message);

        public Task<FogApiClient> CreateAsync(FogApiClientOptions options, CancellationToken cancellationToken)
        {
            foreach (var node in server.All("storagenode"))
            {
                node["path"] = images;
            }

            return Task.FromResult(server.Client());
        }

        public Task<IFogServerShell> ConnectAsync(FogSshSettings settings, ISecretResolver secrets, CancellationToken cancellationToken)
        {
            Connections.Add(settings);
            var programs = Programs ?? LocalShell.FakeTools(Path.GetDirectoryName(images)!);
            return Task.FromResult<IFogServerShell>(Shell = new LocalShell { Programs = programs });
        }
    }

    internal sealed class LocalShell : IFogServerShell
    {
        public List<string> Uploaded { get; } = [];

        public string? Programs { get; init; }

        /// <summary>Dossier d'un <c>df</c> qui annonce cette place.</summary>
        public static string FakeFree(string directory, long kb)
        {
            var tools = FakeTools(directory);
            File.WriteAllText(tools + "/df", $"#!/bin/sh\necho titre\necho 'disque 9 9 {kb} 9 /'\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(tools + "/df", (UnixFileMode)0x1ED);
            }

            return tools;
        }

        public static string FakeTools(string directory)
        {
            var tools = Directory.CreateDirectory(Path.Combine(directory, "tools")).FullName;
            if (!OperatingSystem.IsWindows())
            {
                // Le vrai sudo peut remplacer PATH et appeler le df de la machine. Garder les commandes
                // de ce serveur simulé dans le dossier du test, sous le compte qui l'exécute.
                File.WriteAllText(tools + "/sudo", "#!/bin/sh\n[ \"$1\" = -n ] || exit 1\nshift\nexec \"$@\"\n");
                File.SetUnixFileMode(tools + "/sudo", (UnixFileMode)0x1ED);
            }

            return tools;
        }

        public void Dispose()
        {
        }

        public Task<IReadOnlyList<FogServerFile>> ListAsync(string directory, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<FogServerFile>>(
            Directory.Exists(directory)
                ? new DirectoryInfo(directory).GetFiles("*", SearchOption.AllDirectories).Select(f => new FogServerFile(Path.GetRelativePath(directory, f.FullName), f.Length, f.LastWriteTimeUtc)).ToList()
                : []);

        public Task CreateDirectoryAsync(string directory, CancellationToken cancellationToken) => Task.FromResult(Directory.CreateDirectory(directory));

        public async Task UploadAsync(Stream content, string path, DateTime? modifiedUtc, Action<long>? sent, CancellationToken cancellationToken)
        {
            await using (var file = File.Create(path))
            {
                await content.CopyToAsync(file, cancellationToken);
                sent?.Invoke(file.Length);
            }

            Uploaded.Add(path);
            File.SetLastWriteTimeUtc(path, modifiedUtc ?? DateTime.UtcNow);
        }

        public Task DeleteAsync(string path, CancellationToken cancellationToken)
        {
            File.Delete(path);
            return Task.CompletedTask;
        }

        public async Task<FogServerCommandResult> RunAsync(string command, string? input, CancellationToken cancellationToken)
        {
            var start = new ProcessStartInfo("sh", ["-c", command]) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            if (Programs is not null)
            {
                start.Environment["PATH"] = Programs + ":" + start.Environment["PATH"];
            }

            using var process = Process.Start(start)!;
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken) + await process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return new FogServerCommandResult(process.ExitCode, output.Trim());
        }
    }
}
