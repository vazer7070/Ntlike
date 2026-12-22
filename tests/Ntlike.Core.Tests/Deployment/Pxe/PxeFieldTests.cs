using System.Security.Cryptography;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Inventory;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Deployment.Pxe;

/// <summary>Étape du réseau d'essai de <c>tests/EndToEnd/fog/pxe</c> : ignorée hors de ce réseau.</summary>
public sealed class PxeFieldFactAttribute : FactAttribute
{
    public PxeFieldFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NTLIKE_PXE_FIELD")))
        {
            Skip = "Réseau d'essai absent (voir tests/EndToEnd/fog/pxe/README.md).";
        }
    }
}

/// <summary>
/// Ce que NTLike fait pendant l'essai du démarrage réseau. <c>essai.sh</c> lance ces étapes une par une, et des postes QEMU
/// entre elles ; <c>NTLIKE_PXE_FIELD</c> est le dossier de travail.
/// </summary>
public sealed class PxeFieldTests(ITestOutputHelper output)
{
    private static string Work => Environment.GetEnvironmentVariable("NTLIKE_PXE_FIELD")!;

    private static string Variable(string name) => Environment.GetEnvironmentVariable("NTLIKE_FOG_" + name) ?? string.Empty;

    private static FogApiClientOptions Options => new()
    {
        Server = FogServerAddress.Parse(Variable("URL")),
        Credentials = new FogBearerTokenCredentials { Token = SecretValue.FromPlain(Variable("TOKEN")) },
        PinnedCaFingerprint = Variable("CA_FINGERPRINT"),
    };

    private static Preset Preset()
    {
        var preset = new Preset { Name = "ntlike-essai" };
        var deployment = preset.Deployment;
        deployment.Fog.Enabled = true;
        deployment.Fog.ServerUrl = Variable("URL");
        deployment.Fog.ApiToken = SecretValue.FromPlain(Variable("TOKEN"));
        deployment.Fog.CaFingerprint = Variable("CA_FINGERPRINT");
        deployment.Fog.Publish.UserName = Variable("WEB_USER");
        deployment.Fog.Publish.Password = SecretValue.FromPlain(Variable("WEB_PASSWORD"));
        deployment.Fog.Ssh.Enabled = true;
        deployment.Fog.Ssh.UserName = Variable("SSH_USER");
        deployment.Fog.Ssh.Password = SecretValue.FromPlain(Variable("SSH_PASSWORD"));
        deployment.Pxe.Enabled = true;
        deployment.Pxe.DhcpServers = DhcpServerKinds.Isc | DhcpServerKinds.Kea | DhcpServerKinds.DnsmasqProxy;
        deployment.Pxe.UefiX86BootFile = "i386-efi/snponly.efi";
        deployment.Pxe.Subnet = "10.77.0.0";
        deployment.Pxe.RangeStart = "10.77.0.100";
        deployment.Pxe.RangeEnd = "10.77.0.200";
        deployment.Pxe.Gateway = "10.77.0.1";
        deployment.Pxe.HttpBootUrl = "http://10.77.0.1/boot";
        return preset;
    }

    /// <summary>Écrit dans <c>pxe</c> les fichiers DHCP que la construction met dans <c>{output}\PXE</c>.</summary>
    [PxeFieldFact]
    public void Dhcp_FilesAreWritten()
    {
        var plan = PxePlanner.CreateArtifacts(Deploy.Global(Preset())).ToList();
        var files = plan.SelectMany(s => s.Actions).OfType<WriteTextFileAction>().ToList();
        Assert.Equal(["dhcpd.conf", "kea-dhcp4.conf", "dnsmasq-proxy.conf"], files.Select(f => f.Path.Split('\\')[^1]));
        foreach (var file in files)
        {
            File.WriteAllText(Path.Combine(Work, "pxe", file.Path.Split('\\')[^1]), file.Content);
        }
    }

    /// <summary>Diagnostic depuis un autre poste du réseau : chaque type de poste, chaque fichier, la page de FOG.</summary>
    [PxeFieldFact]
    public async Task Probe_AgreesWithTheMachines()
    {
        var options = PxeProbeOptions.FromPreset(Preset().Deployment);
        var report = await new PxeProbe(options).RunAsync();
        foreach (var check in report.Checks)
        {
            output.WriteLine($"{check.Status} {check.Subject} : {check.Message} {check.Remedy}");
        }

        Assert.True(report.Succeeded);
    }

    /// <summary>Envoi du WinPE, puis publication sans changement, puis un seul fichier remplacé.</summary>
    [PxeFieldFact]
    public async Task WinPE_IsStoredOnce()
    {
        var preset = Preset();
        var fog = preset.Deployment.Fog;
        fog.Publish.CreateImage = false;
        fog.Publish.UploadWinPE = true;
        fog.Menu.Enabled = true;
        fog.Menu.TimeoutSeconds = 8;
        fog.Menu.DefaultEntry = fog.IpxeMenuEntryName;
        using var client = await FogApiClient.CreateAsync(Options);

        await PublishAsync(client, preset);
        Assert.False((await PublishAsync(client, preset)).HasChanges);

        var entry = await client.FindPxeMenuEntryAsync(fog.IpxeMenuEntryName);
        Assert.True(entry!.WinpeId > 0);
        await CheckServedAsync(entry.WinpeId!.Value);

        var bcd = Path.Combine(Work, "media", "Boot", "BCD");
        await File.AppendAllTextAsync(bcd, "suite");
        var third = await PublishAsync(client, preset);
        Assert.Equal(["BCD"], third.Items.Where(i => i.Outcome == FogPublishOutcome.Updated).SelectMany(i => i.Changes).Select(c => c.Label));
        await CheckServedAsync(entry.WinpeId!.Value);
    }

    /// <summary>Ruches du Windows factice que capture FOS : les clés que ses outils et NTLike modifient.</summary>
    [PxeFieldFact]
    public void Windows_HivesAreWritten()
    {
        var system = new HiveBuilder();
        system.Key(@"ControlSet001\Control\ComputerName\ComputerName").Set("ComputerName", "MODELE");
        system.Key(@"ControlSet001\Services\Tcpip\Parameters").Set("Hostname", "MODELE").Set("NV Hostname", "MODELE");
        system.Key("MountedDevices").Raw(@"\DosDevices\C:", 3, new byte[12]);
        system.Key("Select").Set("Current", 1).Set("Default", 1);
        system.Save(Path.Combine(Work, "windows", "System32", "config", "SYSTEM"));

        var software = new HiveBuilder();
        software.Key(@"Microsoft\Windows\CurrentVersion").Set("DevicePath", RegistryValueType.ExpandString, FogModelDriversPlanner.DevicePath);
        software.Save(Path.Combine(Work, "windows", "System32", "config", "SOFTWARE"));
    }

    /// <summary>Envoi des pilotes par SSH et installation du script de FOS avec le mot de passe de sudo, puis une seconde fois.</summary>
    [PxeFieldFact]
    public async Task Drivers_ArePublished()
    {
        var preset = Preset();
        foreach (var (model, match, file) in new[] { ("Latitude Essai", FogModelMatch.Prefix, "reseau.inf"), ("OptiPlex Essai 7010", FogModelMatch.Exact, "autre.inf") })
        {
            var folder = Path.Combine(Work, "drivers", model);
            Directory.CreateDirectory(Path.Combine(folder, "net"));
            await File.WriteAllTextAsync(Path.Combine(folder, "net", file), "[Version]\r\nSignature=\"$Windows NT$\"\r\n");
            preset.Deployment.Fog.ModelDrivers.Models.Add(new FogModelDrivers { Model = model, Match = match, Path = folder });
        }

        var ssh = FogSshSettings.FromPreset(preset.Deployment.Fog)!;
        ssh = ssh with { HostKeyFingerprint = await FogServerShell.ReadHostKeyAsync(ssh.Host, ssh.Port) };
        var action = new PublishFogDriversAction(FogDriverKit.FromPreset(preset.Deployment.Fog.ModelDrivers), ssh, Deploy.Global(preset).Secrets) { KitDirectory = Work };

        var first = new Context(output);
        await action.RunAsync(first, default);
        var second = new Context(output);
        await action.RunAsync(second, default);

        Assert.Empty(first.Warnings);
        Assert.Empty(second.Warnings);
        Assert.StartsWith("0 fichiers envoyés", second.Messages[^1], StringComparison.Ordinal);
    }

    /// <summary>Mot de passe de jonction envoyé dans les réglages et sur un hôte ; <c>ad-password.php</c> lit ce que FOG en fait.</summary>
    [PxeFieldFact]
    public async Task AdPassword_IsSent()
    {
        // « | » et un texte lisible en base64 sont les deux cas que FOG transforme quand il lit un mot de passe brut.
        var password = $"é|{Guid.NewGuid():N}";
        await File.WriteAllTextAsync(Path.Combine(Work, "run", "ad-password"), password);
        var preset = Preset();
        preset.Deployment.Fog.Publish.CreateImage = false;
        preset.Deployment.Fog.Publish.ActiveDirectoryDefaults = true;
        preset.Domain.Mode = DomainJoinMode.FogClient;
        preset.Domain.Domain = "essai.test";
        preset.Domain.Username = "jonction";
        preset.Domain.Password = SecretValue.FromPlain(password);
        using var client = await FogApiClient.CreateAsync(Options);
        await PublishAsync(client, preset);

        if (await client.FindHostByNameAsync("NTLIKE-AD") is { Id: { } known })
        {
            await client.DeleteHostAsync(known);
        }

        await client.RegisterHostAsync(new FogHostRegistration
        {
            Name = "NTLIKE-AD",
            Macs = ["52:54:00:77:00:03"],
            UseAd = true,
            AdDomain = "essai.test",
            AdUser = "jonction",
            AdPassword = SecretValue.FromPlain(password),
        });
    }

    /// <summary>Capture suivie jusqu'au bout ; le poste démarre quand le dossier de travail contient <c>run/machine</c>.</summary>
    [PxeFieldFact]
    public async Task Capture_IsFollowedToTheEnd()
    {
        var context = new Context(output);

        await CaptureAction().RunAsync(context, default);

        Assert.Empty(context.Warnings);
        Assert.Contains(context.Percents, p => p is > 0 and < 100);
        using var client = await FogApiClient.CreateAsync(Options);
        Assert.NotNull(await client.FindImageByNameAsync(ImageName));
        Assert.Null(await client.FindHostByNameAsync(CaptureHost));
    }

    /// <summary>Annulation pendant la capture : la tâche est annulée et l'hôte retiré.</summary>
    [PxeFieldFact]
    public async Task Capture_IsCancelled()
    {
        using var stop = new CancellationTokenSource();
        var context = new Context(output) { OnMessage = m => { if (m.Contains("en cours", StringComparison.OrdinalIgnoreCase)) { stop.Cancel(); } } };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CaptureAction().RunAsync(context, stop.Token));

        Assert.Empty(context.Warnings);
        using var client = await FogApiClient.CreateAsync(Options);
        Assert.Null(await client.FindHostByNameAsync(CaptureHost));
        Assert.Empty(await client.ListActiveTasksAsync());
    }

    /// <summary>Poste enregistré par NTLike, puis déploiement suivi jusqu'au bout.</summary>
    [PxeFieldFact]
    public async Task Deployment_IsFollowedToTheEnd()
    {
        using var client = await FogApiClient.CreateAsync(Options);
        var image = await client.FindImageByNameAsync(ImageName);
        if (await client.FindHostByNameAsync(DeployedHost) is { Id: { } known })
        {
            await client.CancelHostTaskAsync(known);
            await client.DeleteHostAsync(known);
        }

        var host = await client.RegisterHostAsync(new FogHostRegistration { Name = DeployedHost, Macs = ["52:54:00:77:00:02"], ImageId = image!.Id });
        var task = await client.CreateDeployTaskAsync(host.Id!.Value, deploySnapins: false, shutdown: true, wol: false);
        var context = new Context(output);
        context.Start();
        var result = await client.WaitForTaskAsync(task, new Steps(p => context.Report($"{p.State} {p.Percent} % {p.DataCopied}/{p.DataTotal} {p.TimeRemaining}")), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(30));

        Assert.Equal(FogTaskOutcome.Completed, result.Outcome);
    }

    private const string ImageName = "ntlike-essai";

    private const string CaptureHost = "NTLIKE-CAPTURE";

    private const string DeployedHost = "NTLIKE-POSTE";

    private static FogCaptureAction CaptureAction()
    {
        var preset = Preset();
        preset.Deployment.Fog.ImageName = ImageName;
        preset.Deployment.Fog.Capture.Enabled = true;
        preset.Deployment.Fog.Capture.TimeoutMinutes = 30;
        return FogCapturePlanner.CreateAction(Deploy.Global(preset));
    }

    private sealed class Steps(Action<FogTaskProgress> report) : IProgress<FogTaskProgress>
    {
        public void Report(FogTaskProgress value) => report(value);
    }

    /// <summary>Exécution réelle, sauf la machine Hyper-V, que <c>essai.sh</c> remplace par QEMU.</summary>
    private sealed class Context(ITestOutputHelper output) : IHostedActionContext
    {
        public List<string> Messages { get; } = [];

        public List<string> Warnings { get; } = [];

        public List<double> Percents { get; } = [];

        public Action<string>? OnMessage { get; init; }

        public IProcessRunner Processes => new FakeProcessRunner()
            .On("-Action State", FakeProcessRunner.Ok("525400770001 Off\r\n"))
            .OnAsync(r => r.Arguments.EndsWith("Start", StringComparison.Ordinal), (_, _, _) =>
            {
                Start();
                return Task.FromResult(FakeProcessRunner.Ok());
            });

        public IFileSystem Files { get; } = new InMemoryFileSystem();

        public IToolLocator Tools => DefaultToolLocator.Instance;

        public T? GetService<T>()
            where T : class => null;

        public void Start() => File.WriteAllText(Path.Combine(Work, "run", "machine"), string.Empty);

        public void Report(string message)
        {
            Messages.Add(message);
            output.WriteLine($"{DateTime.Now:HH:mm:ss} {message}");
            OnMessage?.Invoke(message);
        }

        public void ReportProgress(double percent)
        {
            Percents.Add(percent);
            output.WriteLine($"{DateTime.Now:HH:mm:ss} {percent:0} %");
        }

        public void Warn(string message)
        {
            Warnings.Add(message);
            output.WriteLine("! " + message);
        }
    }

    private async Task CheckServedAsync(int id)
    {
        using var http = new HttpClient();
        foreach (var (local, served) in new[] { ("Boot/BCD", "bcd"), ("Boot/boot.sdi", "boot.sdi"), ("sources/boot.wim", "boot.wim") })
        {
            await using var stream = await http.GetStreamAsync(new Uri($"{Variable("HTTP_URL")}/service/ipxe/winpe/{id}/{served}"));
            var remote = Convert.ToHexString(await SHA256.HashDataAsync(stream));
            Assert.Equal(Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(Work, "media", local)))), remote);
        }
    }

    private async Task<FogPublishReport> PublishAsync(FogApiClient client, Preset preset)
    {
        using var publisher = new FogPublisher(
            client,
            preset,
            new FogPublishInputs { Build = 26200, WinPEMediaDirectory = Path.Combine(Work, "media") },
            signIn: token => FogWebSession.FromPresetAsync(preset.Deployment.Fog.Publish, Options, null, token));
        var report = await publisher.PublishAsync();
        output.WriteLine($"--- {report.Summary}");
        foreach (var item in report.Items)
        {
            output.WriteLine(item + string.Concat(item.Warnings.Select(w => "\n    ! " + w)));
        }

        Assert.False(report.HasFailures);
        return report;
    }
}
