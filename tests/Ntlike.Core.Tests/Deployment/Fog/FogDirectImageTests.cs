using System.Diagnostics;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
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
    private sealed class Context(FogServerModel server, string images) : IHostedActionContext, IFogCaptureClientFactory, IFogServerShellFactory
    {
        public LocalShell? Shell { get; private set; }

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

        public Task<IFogServerShell> ConnectAsync(FogSshSettings settings, ISecretResolver secrets, CancellationToken cancellationToken) => Task.FromResult<IFogServerShell>(Shell = new LocalShell());
    }

    internal sealed class LocalShell : IFogServerShell
    {
        public List<string> Uploaded { get; } = [];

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
            using var process = Process.Start(new ProcessStartInfo("sh", ["-c", command]) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true })!;
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken) + await process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return new FogServerCommandResult(process.ExitCode, output.Trim());
        }
    }
}
