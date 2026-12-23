using System.Diagnostics;
using System.IO.Compression;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Deployment;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Deployment.Fog;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux;

/// <summary>Client FOG et snapins d'une image Linux.</summary>
public sealed class LinuxFogTests : IDisposable
{
    private const string Fingerprint = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Agent_is_in_the_image_and_waits_for_the_first_boot()
    {
        var plan = Plan(p =>
        {
            var fog = p.Deployment.Fog;
            (fog.ServerUrl, fog.ClientMsiPath, fog.CaFingerprint, fog.CaCertificatePath) = ("http://fog.exemple:8080/fog/", "/outils/fog-agent-linux-amd64", Fingerprint, "/outils/ca.der");
            fog.AgentEnrollmentToken = SecretValue.FromPlain("jeton-secret");
        });

        var step = Scripts(plan, "fog-agent").First();
        Assert.Equal(["https://fog.exemple:8080/fog", Fingerprint, "1"], step.Arguments);
        Assert.Equal([("client", "/outils/fog-agent-linux-amd64"), ("ca", "/outils/ca.der")], step.Inputs.Select(i => (i.Name, i.HostPath)));
        Assert.Equal("jeton-secret", step.Secrets["TOKEN"]);
        Assert.DoesNotContain("jeton-secret", step.Text() + string.Join('\n', step.Arguments), StringComparison.Ordinal);
        Assert.Contains(plan.Issues, i => i.Code == "NTL-FOG-015");
        Assert.DoesNotContain(plan.Issues, i => i.Code == "NTL-FOG-010");
    }

    [Fact]
    public void Agent_from_an_address_is_downloaded_before_the_image_is_opened()
    {
        var plan = Plan(p => p.Deployment.Fog.ClientDownloadUrl = "https://exemple.invalid/fog-agent-linux-amd64");

        Assert.Equal("https://exemple.invalid/fog-agent-linux-amd64", Assert.Single(plan.Steps.SelectMany(s => s.Actions).OfType<LinuxDownloadAction>()).Download.Url);
        Assert.EndsWith("fog-agent-linux-amd64", Scripts(plan, "fog-agent").First().Inputs.Single().HostPath);
        Assert.Contains(plan.Issues, i => i.Code == "NTL-FOG-010");
    }

    [Fact]
    public void Legacy_client_is_installed_by_the_computer()
    {
        var preset = Preset();
        var fog = preset.Deployment.Fog;
        (fog.Enabled, fog.ServerUrl, fog.ClientKind, fog.ClientDownloadUrl) = (true, "https://fog.exemple/fog", FogClientKind.Legacy, "https://fog.exemple/fog/client/download.php?smartinstaller");
        (fog.ClientTray, fog.DelayClientUntilSetupComplete) = (true, false);
        var context = new LinuxPlanContext(TestContexts.Create(preset, kind: null), LinuxSamples.UbuntuServer());

        var steps = context.PlanFor(context.Targets[0], [new LinuxFogClientModule()]);

        Assert.Equal([("fog-mono", LinuxMoment.Image), ("fog-client", LinuxMoment.FirstBoot)], steps.Select(s => (s.Name, s.Moment)));
        Assert.Equal(["fog.exemple", "/fog", "1", "1", "0", fog.ClientDownloadUrl, string.Empty], steps[1].Arguments);
        Assert.Empty(context.Downloads.Items);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Snapin_runs_the_installer_with_its_secret(bool isFolder)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var source = Write("Mon outil/installer.sh", "#!/bin/bash\ncp \"$2\" \"" + _temp.Combine("reçu") + "\" 2>/dev/null || printf '%s' \"$2\" > \"" + _temp.Combine("reçu") + "\"\nexit 7\n");
        Write("Mon outil/données", "fichier voisin");
        var item = new LinuxSoftwareItem
        {
            Name = "Mon [outil]", Kind = LinuxSoftwareKind.Installer, Source = source, CopyWholeFolder = isFolder,
            Arguments = "--fichier " + (isFolder ? "données" : "{secret}"), SecretArguments = isFolder ? null : SecretValue.FromPlain("clé 'à' \"part\""), SuccessExitCodes = [7], TimeoutMinutes = 1,
        };
        var package = Assert.Single(FogSnapinPackage.List(Context(item)));
        Assert.Equal(("Mon (outil)", "linux", "/bin/bash", "\"[FOG_SNAPIN_PATH]/ntlike-install.sh\""), (package.Name, package.ToUpload().OperatingSystem, package.ToUpload().RunWith, package.ToUpload().RunWithArgs));
        Assert.Equal((isFolder ? null : "arguments secrets de « Mon [outil] »", 61 * 60), (package.SecretPurpose, package.TimeoutSeconds));

        var zip = _temp.Combine("outil.zip");
        using (var content = FogSnapinContent.Find(package, package.SecretText, new FogSnapinSources(source, null, null), CancellationToken.None)!)
        {
            await content.SaveAsync(zip, null, CancellationToken.None);
        }

        // Le client FOG extrait le paquet dans un dossier au nom du snapin.
        var folder = _temp.Combine("tmp", package.Name);
        ZipFile.ExtractToDirectory(zip, folder);
        var wrapper = Path.Combine(folder, FogLinuxSnapin.WrapperFileName);
        File.WriteAllText(wrapper, File.ReadAllText(wrapper).Replace(FogLinuxSnapin.LogFolder, _temp.Combine("journaux"), StringComparison.Ordinal));
        using var process = Process.Start(new ProcessStartInfo("/bin/bash", [wrapper]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();

        Assert.True(process.ExitCode == 0, output);
        Assert.Equal(isFolder ? "fichier voisin" : "clé 'à' \"part\"", File.ReadAllText(_temp.Combine("reçu")));
        Assert.Contains("\"moment\": \"snapin\"", File.ReadAllText(_temp.Combine("journaux", "Mon-outil", "results.json")));
    }

    [Fact]
    public void Snapin_content_does_not_depend_on_the_image()
    {
        var item = new LinuxSoftwareItem { Name = "Outil", Source = "https://exemple.invalid/telecharger?format=deb", RestartAfter = RestartBehavior.Always };
        var preset = Preset(item);
        var known = Assert.Single(FogSnapinPackage.List(TestContexts.Create(preset, kind: null)));
        var later = Assert.Single(FogSnapinPackage.List(new FogPublishInputs().CreateContext(preset)));

        Assert.Equal(known.GeneratedFiles(null).Select(f => (f.Name, Convert.ToHexString(f.Content))), later.GeneratedFiles(null).Select(f => (f.Name, Convert.ToHexString(f.Content))));
        Assert.Equal(("files/001-software-outil/", "logiciel", FogSnapinActions.Reboot), (known.FilesPrefix, known.FileName, known.ToUpload().Action));
        Assert.Equal(known.Download!.Url, item.Source);
    }

    [Fact]
    public void Software_for_snapins_only_is_not_in_the_image()
    {
        var plan = Plan(p =>
        {
            p.Deployment.Fog.InstallClient = false;
            p.Deployment.Fog.GenerateSnapins = true;
            p.Linux.Software.Items.AddRange([new() { Name = "Un", Source = "/outils/un.deb", Snapin = SoftwareSnapin.Only }, new() { Name = "Deux", Source = "/outils/deux.deb", Snapin = SoftwareSnapin.Never }]);
        });

        Assert.Empty(Scripts(plan, "software-un"));
        Assert.NotEmpty(Scripts(plan, "software-deux"));
        Assert.Equal("Paquet zip du snapin « Un »", Assert.Single(plan.Steps.SelectMany(s => s.Actions).OfType<FogSnapinPackAction>()).Summary);
    }

    [Fact]
    public async Task Snapins_of_a_plan_are_written_in_the_workspace()
    {
        var source = Write("un.deb", "paquet");
        var plan = Plan(
            p =>
            {
                p.Deployment.Fog.InstallClient = false;
                p.Deployment.Fog.GenerateSnapins = true;
                p.Linux.Software.Items.Add(new() { Name = "Un", Source = source });
            },
            _temp.FullName);

        await plan.Steps.SelectMany(s => s.Actions).OfType<FogSnapinPackAction>().Single().RunAsync(new FogHostNameTests.HostedContext(new FogModelDriversTests.FakeShell()), CancellationToken.None);

        using var zip = ZipFile.OpenRead(_temp.Combine("Output", "FOG", "Snapins", "Un.zip"));
        Assert.Contains(zip.Entries, e => e.FullName == "files/001-software-un/logiciel" && e.Length == 6);
        Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains('\\'));
    }

    [Fact]
    public async Task Publishing_names_linux_and_leaves_the_type_of_a_direct_image()
    {
        using var model = new FogServerModel();
        var preset = Preset();
        var fog = preset.Deployment.Fog;
        (fog.Enabled, fog.Capture.Enabled, fog.ImageTypeId, fog.Publish.Enabled, fog.Publish.CreateImage) = (true, true, 4, true, true);

        Assert.Equal(FogOperatingSystems.Linux, new FogPublishInputs().ImageDefinition(preset).OsId);
        await Publish(model, preset);
        var image = Assert.Single(model.All("image"));
        Assert.Equal("50", image["osID"]?.ToString());
        image["imageTypeID"] = 1;
        await Publish(model, preset);
        Assert.Equal("1", image["imageTypeID"]?.ToString());

        fog.Capture.Method = FogCaptureMethod.Machine;
        await Publish(model, preset);
        Assert.Equal("4", image["imageTypeID"]?.ToString());

        static async Task Publish(FogServerModel server, Preset preset)
        {
            using var publisher = new FogPublisher(server.Client(), preset, new FogPublishInputs(), new SecretResolver());
            var report = await publisher.PublishAsync();
            Assert.False(report.HasFailures, string.Join('\n', report.Items));
        }
    }

    private static BuildPlan Plan(Action<Preset> change, string workspace = "/travail")
    {
        var preset = Preset();
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.ServerUrl = "https://fog.exemple/fog";
        change(preset);
        var plan = new PlanBuilder().Build(preset, new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = workspace, LinuxImage = LinuxSamples.UbuntuServer() });
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        return plan;
    }

    private static Preset Preset(params LinuxSoftwareItem[] items)
    {
        var preset = new Preset { Name = "Postes Linux", System = PresetSystem.Linux };
        preset.Linux.Software.Items.AddRange(items);
        return preset;
    }

    private static PlanContext Context(LinuxSoftwareItem item) => TestContexts.Create(Preset(item), kind: null);

    private static IEnumerable<LinuxScript> Scripts(BuildPlan plan, string name) =>
        plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().Select(a => a.Script).Where(s => s.Name.EndsWith("-" + name, StringComparison.Ordinal));

    private string Write(string path, string content)
    {
        var file = _temp.Combine(path.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }
}
