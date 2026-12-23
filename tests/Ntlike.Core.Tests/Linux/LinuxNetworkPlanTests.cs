using System.Diagnostics;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Security;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux;

/// <summary>Étapes du réseau, de la sécurité et des logiciels, et leur premier démarrage.</summary>
public sealed class LinuxNetworkPlanTests : IDisposable
{
    private const string Key = "clé du Wi-Fi";
    private const string License = "licence-secrète";
    private readonly string _directory = Directory.CreateTempSubdirectory("ntlike-linux-reseau-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Interfaces_become_quoted_arguments()
    {
        var step = Steps(Full()).Single(s => s.Name == "network");

        Assert.Equal(LinuxStage.Network, step.Stage);
        Assert.StartsWith("ntl_network_begin 'networkManager' 1\n", step.Body, StringComparison.Ordinal);
        Assert.Contains(
            "ntl_network_interface 'match=en*' 'dhcp=0' 'address=192.0.2.10/24' 'gateway=192.0.2.1' 'dns=192.0.2.53' 'search=exemple.fr' 'mtu=9000' 'vlan=12' 'wol=1'\n",
            step.Body, StringComparison.Ordinal);
        Assert.EndsWith("ntl_network_end", step.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Secrets_never_reach_scripts_titles_or_previews()
    {
        var plan = Plan(Full());
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        var preview = PlanTextRenderer.Render(plan);
        var scripts = plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().Select(a => a.Script).ToList();
        Assert.Contains(scripts, s => s.Secrets.Values.Contains(Key));

        string[] secrets = [Key, License, "p%40ss"];
        foreach (var secret in secrets)
        {
            var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(secret));
            Assert.All([preview, .. scripts.Select(s => s.Text())], text =>
            {
                Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
                Assert.DoesNotContain(encoded, text, StringComparison.Ordinal);
            });
        }
    }

    [Fact]
    public void Installed_systems_settle_their_network_after_the_installer()
    {
        var context = Context(Full());
        var settle = Steps(context, context.Targets[0]).Single(s => s.Name == "network-settle");

        Assert.Equal(LinuxMoment.FirstBoot, settle.Moment);
        Assert.Equal("ntl_network_settle '9.9.9.9' '' '192.0.2.5 serveur'", settle.Body);
        Assert.DoesNotContain(Steps(context, context.Targets[0] with { Kind = LinuxTargetKind.Live }), s => s.Name == "network-settle");
    }

    [Fact]
    public void Wifi_keys_that_cannot_work_are_reported()
    {
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Network.Wifi.Add(new LinuxWifi { Ssid = "Court", Key = SecretValue.FromPlain("abc") });
        preset.Linux.Network.Wifi.Add(new LinuxWifi { Ssid = "Lignes", Key = SecretValue.FromPlain("abcdefgh\n[connection]") });
        var context = Context(preset);
        var step = Steps(context, context.Targets[0]).Single();

        Assert.Equal(["NTL-LNET-002", "NTL-LNET-001"], context.Common.Issues.Select(i => i.Code));
        Assert.Equal(string.Empty, step.Secrets["WIFI_2"]);
    }

    [Fact]
    public void Refusals_come_before_the_ports_they_restrict()
    {
        var step = Steps(Full()).Single(s => s.Name == "security-firewall");

        Assert.Equal(
            "ntl_firewall_begin '1' 1\nntl_firewall_rule '445' '' '10.0.0.0/8' '1'\nntl_firewall_rule 'ssh' 'tcp' '' '0'\nntl_firewall_end", step.Body);
    }

    [Fact]
    public void Software_is_downloaded_once_before_the_image_is_opened()
    {
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Software.Items.Add(new LinuxSoftwareItem { Name = "Zoom", Source = "https://exemple.fr/client/zoom?format=deb" });
        var plan = Plan(preset, LinuxSamples.UbuntuServer());

        var download = Assert.Single(plan.Steps.SelectMany(s => s.Actions).OfType<LinuxDownloadAction>());
        Assert.True(plan.Steps.FindIndex(s => s.Actions.Contains(download)) < plan.Steps.FindIndex(s => s.OpensScope is not null));
        var steps = plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().Where(a => a.Script.Name.Contains("software-zoom", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, steps.Count);
        Assert.All(steps, s =>
        {
            Assert.Equal(download.Path, Assert.Single(s.Script.Inputs).HostPath);
            Assert.Contains("file=zoom.deb", s.Script.Arguments);
        });
    }

    [Fact]
    public void First_boot_carries_conditions_limits_and_restarts()
    {
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.FirstBoot.HoldLogin = false;
        preset.Linux.FirstBoot.NetworkTimeoutSeconds = 45;
        preset.Linux.FirstBoot.MaximumRestarts = 3;
        var context = Context(preset);
        var files = LinuxPayload.Files(context, [new LinuxStep
        {
            Name = "outil",
            Title = "Outil d'essai",
            Body = "true",
            Stage = LinuxStage.Software,
            NeedsNetwork = true,
            Restart = RestartBehavior.Always,
            TimeoutMinutes = 5,
            Attempts = 2,
            Conditions = new DeploymentConditions { Models = ["Latitude*", "Opti's"], ComputerKinds = [ComputerKind.Laptop], Editions = ["ubuntu-26*"] },
        }]);

        var run = files.Single(f => f.Path == "run.sh").Content!;
        Assert.Contains(
            """    step '001-outil' 'Outil d'\''essai' stop network restart=always timeout=5 attempts=2 'edition=ubuntu-26*' 'model=Latitude*' 'model=Opti'\''s' 'kind=laptop'""",
            run, StringComparison.Ordinal);
        Assert.DoesNotContain("@@", run, StringComparison.Ordinal);
        Assert.EndsWith("ntl_first_boot_enable 0", LinuxFirstBoot.Embed(context, [new LinuxStep { Name = "a", Title = "A", Body = "true" }]).Body, StringComparison.Ordinal);
    }

    [NonWindowsFact]
    public async Task Generated_scripts_are_valid_bash()
    {
        var plan = Plan(Full());
        var number = 0;
        foreach (var script in plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().Select(a => a.Script))
        {
            File.WriteAllText(Path.Combine(_directory, $"{++number}.sh"), script.Text());
        }

        foreach (var file in LinuxPayload.Files(Context(Full()), Steps(Full())).Where(f => f.Path.EndsWith(".sh", StringComparison.Ordinal)))
        {
            File.WriteAllText(Path.Combine(_directory, "charge-" + file.Path), file.Content);
        }

        var (code, text) = await Bash($"for f in '{_directory}'/*.sh; do bash -n \"$f\" || exit 1; done");
        Assert.True(code == 0, text);
    }

    /// <summary>Le vrai <c>run.sh</c>, comme snapin FOG : ordre, conditions, échecs, secrets effacés, résultats.</summary>
    [NonWindowsFact]
    public async Task Payload_runs_its_steps_and_reports_them()
    {
        if (!File.Exists("/usr/bin/bash") && !File.Exists("/bin/bash"))
        {
            return;
        }

        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.FirstBoot.NetworkTimeoutSeconds = 1;
        var files = LinuxPayload.Files(Context(preset),
        [
            new LinuxStep { Name = "un", Title = "Un", Body = "ntl_secrets_seen=1\nprintf 'mot : %s\\n' \"$MOT\"\nntl_warn 'à voir'", Secrets = new Dictionary<string, string> { ["MOT"] = "très secret" } },
            new LinuxStep { Name = "deux", Title = "Deux", Body = "echo non", Conditions = new DeploymentConditions { ComputerNames = ["aucun-poste-ainsi"] } },
            new LinuxStep { Name = "trois", Title = "Trois", Body = "ntl_fail 'raison'", Stage = LinuxStage.Software },
            new LinuxStep { Name = "quatre", Title = "Quatre", Body = "true", Stage = LinuxStage.Software },
            new LinuxStep { Name = "cinq", Title = "Cinq", Body = "true", Stage = LinuxStage.Deployment },
        ]);
        foreach (var file in files)
        {
            var path = Path.Combine(_directory, "charge", file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Content);
        }

        var (code, text) = await Bash($"NTL_MOMENT=snapin bash '{_directory}/charge/run.sh' '{_directory}/journaux'");

        Assert.True(code == 1, text);
        var results = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(_directory, "journaux", "results.json")))!;
        Assert.Equal(["ok", "skipped", "failed", "skipped", "ok"], results["steps"]!.AsArray().Select(s => (string?)s!["result"]));
        Assert.Equal("à voir", (string?)results["steps"]![0]!["message"]);
        Assert.Equal("raison", (string?)results["steps"]![2]!["message"]);
        Assert.False(Directory.Exists(Path.Combine(_directory, "charge", "secrets")));
        Assert.All(Directory.EnumerateFiles(Path.Combine(_directory, "journaux")), f => Assert.DoesNotContain("très secret", File.ReadAllText(f), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ubuntu", LinuxFamily.Debian, "24.04.5", "noble", "microsoft.asc", "https://packages.microsoft.com/ubuntu/24.04/prod")]
    [InlineData("ubuntu", LinuxFamily.Debian, "26.04.1", "resolute", "microsoft-2025.asc", "https://packages.microsoft.com/ubuntu/26.04/prod")]
    [InlineData("almalinux", LinuxFamily.RedHat, "10.0", null, "microsoft-2025.asc", "https://packages.microsoft.com/rhel/10/prod/")]
    public void Catalogue_entries_fill_the_repositories(string distribution, LinuxFamily family, string version, string? codename, string key, string url)
    {
        var image = Image(distribution, family, version, codename);
        var options = new LinuxOptions();
        var entry = LinuxSoftwareCatalog.Find("powershell")!;
        LinuxSoftwareCatalog.Add(options, entry, LinuxSoftwareMethod.Publisher, image);
        LinuxSoftwareCatalog.Add(options, entry, LinuxSoftwareMethod.Publisher, image);

        var repository = Assert.Single(options.Repositories.Add);
        Assert.Equal(url, repository.Url);
        Assert.EndsWith(key, repository.Key, StringComparison.Ordinal);
        Assert.Equal(["powershell"], options.Packages.Install);
        Assert.True(LinuxSoftwareCatalog.IsChosen(options, entry, image));
    }

    [Fact]
    public void Catalogue_entries_are_complete_and_installable()
    {
        Assert.Equal(75, LinuxSoftwareCatalog.Entries.Count);
        Assert.Equal(LinuxSoftwareCatalog.Entries.Count, LinuxSoftwareCatalog.Entries.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var repositories = LinuxSoftwareCatalog.Repositories.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        LinuxImageInfo?[] images = [null, Image("debian", LinuxFamily.Debian, "13"), Image("fedora", LinuxFamily.RedHat, "44"), Image("opensuse-leap", LinuxFamily.Suse, "16.0"), Image("arch", LinuxFamily.Arch, "")];
        Assert.All(LinuxSoftwareCatalog.Entries, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(entry.Category));
            Assert.True(entry.Repository is null || repositories.Contains(entry.Repository), entry.Id);
            var found = false;
            foreach (var image in images)
            {
                foreach (var method in LinuxSoftwareCatalog.Methods(entry, image))
                {
                    found = true;
                    var preset = new Preset { System = PresetSystem.Linux };
                    LinuxSoftwareCatalog.Add(preset.Linux, entry, method, image);
                    Assert.True(LinuxSoftwareCatalog.IsChosen(preset.Linux, entry, image), entry.Id + " " + method);
                    Assert.DoesNotContain(PresetValidator.Validate(preset), i => i.Severity == Validation.IssueSeverity.Error);
                }
            }

            Assert.True(found, entry.Id);
        });
    }

    /// <summary>Preset qui emploie chaque réglage du réseau, de la sécurité et des logiciels.</summary>
    internal static Preset Full()
    {
        var preset = new Preset { Name = "Réseau", System = PresetSystem.Linux };
        var network = preset.Linux.Network;
        network.Renderer = LinuxNetworkRenderer.NetworkManager;
        network.Interfaces.Add(new LinuxInterface
        {
            Match = "en*", Dhcp = false, Addresses = ["192.0.2.10/24"], Gateways = ["192.0.2.1"], DnsServers = ["192.0.2.53"], SearchDomains = ["exemple.fr"], Mtu = 9000, Vlan = 12, WakeOnLan = true,
        });
        network.Wifi.Add(new LinuxWifi { Ssid = "Bureau d'étude", Key = SecretValue.FromPlain(Key) });
        network.Wifi.Add(new LinuxWifi { Ssid = "Invités", Security = LinuxWifiSecurity.Open, Hidden = true, AutoConnect = false });
        network.DnsServers.Add("9.9.9.9");
        network.Hosts.Add("192.0.2.5 serveur");
        network.Proxy = new LinuxProxy { Url = "http://poste:p%40ss@proxy:3128", Exceptions = ["*.exemple.fr"] };
        var security = preset.Linux.Security;
        security.Firewall = new LinuxFirewallOptions
        {
            Enabled = true,
            Rules = [new LinuxFirewallRule { Port = "ssh", Protocol = "tcp" }, new LinuxFirewallRule { Port = "445", Source = "10.0.0.0/8", Block = true }],
        };
        security.Ssh = new LinuxSshOptions { Enabled = true, PasswordAuthentication = true, RootLogin = false, Allow = ["@admins", "alice"] };
        security.AccessControl = LinuxAccessControl.Permissive;
        preset.Linux.Software.Items.Add(new LinuxSoftwareItem
        {
            Name = "Agent d'essai", Kind = LinuxSoftwareKind.Installer, Source = "/logiciels/agent.run", Arguments = "--mode \"tout de suite\" --cle={secret}", SecretArguments = SecretValue.FromPlain(License),
            Detection = "command -v agent", SuccessExitCodes = [0, 3], Moment = LinuxMoment.FirstBoot, RestartAfter = RestartBehavior.WhenRequested,
        });
        return preset;
    }

    private static LinuxImageInfo Image(string distribution, LinuxFamily family, string version, string? codename = null) =>
        new() { Kind = LinuxImageKind.Casper, Family = family, Distribution = distribution, Version = version, Codename = codename, Architecture = "amd64" };

    private static LinuxPlanContext Context(Preset preset) => new(TestContexts.Create(preset, kind: null), LinuxSamples.UbuntuServer());

    private static IReadOnlyList<LinuxStep> Steps(Preset preset)
    {
        var context = Context(preset);
        return Steps(context, context.Targets[0]);
    }

    private static IReadOnlyList<LinuxStep> Steps(LinuxPlanContext context, LinuxTarget target) => context.PlanFor(target, LinuxModules.All);

    private static BuildPlan Plan(Preset preset, LinuxImageInfo? image = null) =>
        new PlanBuilder().Build(preset, new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image ?? LinuxSamples.UbuntuServer() });

    private static async Task<(int Code, string Text)> Bash(string command)
    {
        using var process = Process.Start(new ProcessStartInfo("bash", ["-c", command + " 2>&1"]) { RedirectStandardOutput = true, RedirectStandardInput = true })!;
        process.StandardInput.Close();
        var text = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, text);
    }
}
