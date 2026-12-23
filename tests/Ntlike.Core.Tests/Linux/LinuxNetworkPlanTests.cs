using Ntlike.Core.Catalog.Linux;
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
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Linux.Hosts;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Tests.Shared;
using Xunit.Abstractions;
using LinuxProxy = Ntlike.Core.Linux.Network.LinuxProxy;

namespace Ntlike.Core.Tests.Linux;

/// <summary>Étapes du réseau, de la sécurité et des logiciels, et leur premier démarrage.</summary>
public sealed class LinuxNetworkPlanTests(ITestOutputHelper output) : IDisposable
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
        LinuxInput Input(string name)
        {
            File.WriteAllText(Path.Combine(_directory, name), "fichier " + name);
            return new LinuxInput("logiciel", Path.Combine(_directory, name));
        }

        var files = LinuxPayload.Files(Context(preset),
        [
            new LinuxStep { Name = "un", Title = "Un", Body = "ntl_secrets_seen=1\nprintf 'mot : %s\\n' \"$MOT\"\nntl_warn 'à voir'", Secrets = new Dictionary<string, string> { ["MOT"] = "très secret" } },
            new LinuxStep { Name = "deux", Title = "Deux", Body = "echo non", Conditions = new DeploymentConditions { ComputerNames = ["aucun-poste-ainsi"] } },
            new LinuxStep { Name = "trois", Title = "Trois", Body = "ntl_fail 'raison'", Stage = LinuxStage.Software },
            new LinuxStep { Name = "quatre", Title = "Quatre", Body = "true", Stage = LinuxStage.Software },
            new LinuxStep { Name = "cinq", Title = "Cinq", Body = "cat \"$NTL_DIR/inputs/logiciel\"", Stage = LinuxStage.Deployment, Inputs = [Input("cinq")] },
            new LinuxStep { Name = "six", Title = "Six", Body = "cat \"$NTL_DIR/inputs/logiciel\"", Stage = LinuxStage.Deployment, Inputs = [Input("six")] },
        ]);
        foreach (var file in files)
        {
            var path = Path.Combine(_directory, "charge", file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var content = file.Content ?? File.ReadAllText(file.Source!);

            // Un fichier confidentiel arrive dans l'image sans sa dernière fin de ligne.
            File.WriteAllText(path, file.Path.StartsWith("secrets/", StringComparison.Ordinal) ? content.TrimEnd('\n') : content);
        }

        var (code, text) = await Bash($"NTL_MOMENT=snapin bash '{_directory}/charge/run.sh' '{_directory}/journaux'");

        Assert.True(code == 1, text);
        var results = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(_directory, "journaux", "results.json")))!;
        Assert.Equal(["ok", "skipped", "failed", "skipped", "ok", "ok"], results["steps"]!.AsArray().Select(s => (string?)s!["result"]));
        Assert.Equal("à voir", (string?)results["steps"]![0]!["message"]);
        Assert.Contains("mot : ••••", File.ReadAllText(Path.Combine(_directory, "journaux", "001-un.log")), StringComparison.Ordinal);
        Assert.Equal("raison", (string?)results["steps"]![2]!["message"]);
        Assert.False(Directory.Exists(Path.Combine(_directory, "charge", "secrets")));

        // Deux étapes nomment leur fichier de la même façon : chacune lit le sien.
        Assert.Equal("fichier cinq", File.ReadAllText(Path.Combine(_directory, "journaux", "005-cinq.log")));
        Assert.Equal("fichier six", File.ReadAllText(Path.Combine(_directory, "journaux", "006-six.log")));
        Assert.All(Directory.EnumerateFiles(Path.Combine(_directory, "journaux")), f => Assert.DoesNotContain("très secret", File.ReadAllText(f), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("salle.local", "../run/systemd/resolve/stub-resolv.conf", "files myhostname mdns4_minimal dns", "../run/systemd/resolve/resolv.conf")]
    [InlineData("salle.local", "/run/connman/resolv.conf", "files myhostname mdns4_minimal dns", "/run/connman/resolv.conf")]
    [InlineData("salle.fr", "../run/systemd/resolve/stub-resolv.conf", "files myhostname mdns4_minimal [NOTFOUND=return] resolve [!UNAVAIL=return] dns", "../run/systemd/resolve/stub-resolv.conf")]
    public async Task Local_names_reach_the_servers_of_the_network(string domain, string link, string hosts, string target)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var etc = Directory.CreateDirectory(Path.Combine(_directory, "etc")).FullName;
        var file = Path.Combine(etc, "nsswitch.conf");
        File.WriteAllText(file, "passwd: files\nhosts: files myhostname mdns4_minimal [NOTFOUND=return] resolve [!UNAVAIL=return] dns\nnetworks: files\n");
        File.CreateSymbolicLink(Path.Combine(etc, "resolv.conf"), link);
        LinuxStepTrial.Functions(
            "systemctl() { return 0; }",
            $"eval \"$(declare -f ntl_network_local ntl_network_switch | sed 's|/etc/|{etc}/|g')\"\nntl_network_local {domain}\nntl_network_local {domain}");

        Assert.Equal($"passwd: files\nhosts: {hosts}\nnetworks: files\n", await File.ReadAllTextAsync(file));
        Assert.Equal(target, new FileInfo(Path.Combine(etc, "resolv.conf")).LinkTarget);
    }

    [Theory]
    [InlineData("ubuntu", LinuxFamily.Debian, "24.04.5", "noble", "microsoft.asc", "https://packages.microsoft.com/{id}/{version}/prod")]
    [InlineData("ubuntu", LinuxFamily.Debian, "26.04.1", "resolute", "microsoft-2025.asc", "https://packages.microsoft.com/{id}/{version}/prod")]
    [InlineData("almalinux", LinuxFamily.RedHat, "10.0", null, "microsoft-2025.asc", "https://packages.microsoft.com/{id}/{version}/prod/")]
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

    [Theory]
    [InlineData("powershell", "opensuse-leap", LinuxFamily.Suse, "16.0", false)]
    [InlineData("powershell", "rocky", LinuxFamily.RedHat, "9.6", true)]
    [InlineData("powershell", "ubuntu", LinuxFamily.Debian, "25.10", false)]
    [InlineData("dotnet", "opensuse-leap", LinuxFamily.Suse, "16.0", true)]
    public void Publisher_is_offered_where_its_packages_exist(string id, string distribution, LinuxFamily family, string version, bool expected) =>
        Assert.Equal(expected, LinuxSoftwareCatalog.Methods(LinuxSoftwareCatalog.Find(id)!, Image(distribution, family, version)).Contains(LinuxSoftwareMethod.Publisher));

    /// <summary>Un paquet absent d'une version arrêterait la construction : l'entrée ne le demande pas à cette version.</summary>
    [Fact]
    public void Packages_follow_the_version_of_the_image()
    {
        var vpn = LinuxSoftwareCatalog.Find("openconnect")!;
        var zabbix = LinuxSoftwareCatalog.Find("zabbix-agent")!;
        string[] shorter = ["openconnect", "openfortivpn", "network-manager-openconnect-gnome"];

        Assert.Equal(shorter, LinuxSoftwareCatalog.Packages(vpn, Image("ubuntu", LinuxFamily.Debian, "26.04")));
        Assert.Contains("network-manager-fortisslvpn-gnome", LinuxSoftwareCatalog.Packages(vpn, Image("ubuntu", LinuxFamily.Debian, "24.04")));
        Assert.Equal([LinuxSoftwareMethod.Publisher], LinuxSoftwareCatalog.Methods(zabbix, Image("ubuntu", LinuxFamily.Debian, "24.04")));
        Assert.Equal([LinuxSoftwareMethod.Publisher], LinuxSoftwareCatalog.Methods(zabbix, Image("linuxmint", LinuxFamily.Debian, "22.1")));
        Assert.Contains(LinuxSoftwareMethod.Distribution, LinuxSoftwareCatalog.Methods(zabbix, Image("ubuntu", LinuxFamily.Debian, "26.04")));
        Assert.Equal([LinuxSoftwareMethod.Distribution], LinuxSoftwareCatalog.Methods(zabbix, Image("fedora", LinuxFamily.RedHat, "44")));
        Assert.Equal([LinuxSoftwareMethod.Distribution, LinuxSoftwareMethod.Publisher], LinuxSoftwareCatalog.Methods(zabbix, null));
    }

    [Fact]
    public void Catalogue_entries_are_complete_and_installable()
    {
        Assert.Equal(75, LinuxSoftwareCatalog.Entries.Count);
        Assert.Equal(LinuxSoftwareCatalog.Entries.Count, LinuxSoftwareCatalog.Entries.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var repositories = LinuxPackageCatalog.Default.Repositories.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        LinuxImageInfo?[] images = [null, Image("debian", LinuxFamily.Debian, "13"), Image("ubuntu", LinuxFamily.Debian, "24.04"), Image("ubuntu", LinuxFamily.Debian, "26.04"), Image("fedora", LinuxFamily.RedHat, "44"), Image("opensuse-leap", LinuxFamily.Suse, "16.0"), Image("arch", LinuxFamily.Arch, "")];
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

    /// <summary>
    /// Construction réelle sur le système serveur d'une ISO d'Ubuntu (<c>NTLIKE_LINUX_ISO</c>). <c>NTLIKE_LINUX_KEEP</c> : dossier qui reçoit la
    /// couche obtenue, pour la démarrer ensuite.
    /// </summary>
    [Fact]
    public async Task Real_image_carries_its_network_security_software_and_first_boot()
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_LINUX_ISO") is not { Length: > 0 } iso)
        {
            return;
        }

        var image = LinuxImageProbe.Read(iso)!;
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Image.Variants.Add("ubuntu-server");
        Trial(preset.Linux);
        var plan = new PlanBuilder().Build(preset, new BuildRequest { SourcePath = iso, WorkspaceRoot = Path.Combine(_directory, "w"), LinuxImage = image });
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));

        await using var sessions = new LinuxSessions(new LocalLinuxHost(Path.Combine(_directory, "travail")));
        var observer = new RecordingObserver();
        var executor = new PlanExecutor(new ProcessRunner(), LocalPathFileSystem.ForThisComputer(), new FakeDismService(), services: new Services(sessions));
        var result = await executor.ExecuteAsync(plan, new ExecutionOptions(), observer, CancellationToken.None);
        output.WriteLine(string.Join('\n', [.. observer.Warnings, .. observer.Outputs]));
        Assert.True(result.Success, result.Error + string.Join('\n', observer.Outputs.TakeLast(40)));

        var layer = LinuxMachine.AddedLayer(Assert.Single(Directory.GetFiles(Path.Combine(_directory, "w", "Output"), "*.iso")), "ubuntu-server-minimal.ubuntu-server", _directory);
        var (_, list) = await Bash($"unsquashfs -ll '{layer}' | awk '{{ print $1, $2, $6 }}'");
        output.WriteLine(string.Join('\n', list.Split('\n').Where(l => l.Contains("ntlike", StringComparison.Ordinal))));
        Assert.Contains("-rw------- root/root squashfs-root/etc/netplan/90-ntlike.yaml", list, StringComparison.Ordinal);
        Assert.Contains("-rwxr-xr-x root/root squashfs-root/var/lib/ntlike/run.sh", list, StringComparison.Ordinal);
        Assert.Contains("squashfs-root/etc/systemd/system/multi-user.target.wants/ntlike-first-boot.service", list, StringComparison.Ordinal);
        Assert.Matches("-rw------- root/root squashfs-root/var/lib/ntlike/secrets/[0-9]+-software-agent", list);
        Assert.DoesNotMatch("etc/ssh/ssh_host_.*_key", list);
        Assert.Contains("squashfs-root/etc/systemd/system/multi-user.target.wants/ntlike-ssh-keys.service", list, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.GetFileName(_directory), list, StringComparison.Ordinal);
        Assert.Empty(observer.Warnings);
        if (Environment.GetEnvironmentVariable("NTLIKE_LINUX_KEEP") is { Length: > 0 } keep)
        {
            File.Copy(layer, Path.Combine(keep, "ubuntu-server.squashfs"), overwrite: true);
        }
    }

    /// <summary>Premier démarrage avec conditions, redémarrages, coupure de courant, échec, secret et téléchargement.</summary>
    private void Trial(LinuxOptions options)
    {
        string Script(string name, string text)
        {
            var path = Path.Combine(_directory, name);
            File.WriteAllText(path, text);
            return path;
        }

        options.Network.Interfaces.Add(new LinuxInterface { Match = "en*" });
        options.Network.DnsServers.Add("192.0.2.53");
        options.Network.SearchDomains.Add("exemple.fr");
        options.Network.Hosts.Add("192.0.2.5 serveur");
        options.Security.Firewall.Enabled = true;
        options.Security.Firewall.Rules.Add(new LinuxFirewallRule { Port = "2222", Protocol = "tcp" });
        options.Security.Ssh = new LinuxSshOptions { Enabled = true, Port = 2222, RootLogin = false, Allow = ["essai"] };
        options.FirstBoot.NetworkTimeoutSeconds = 60;
        void Add(string name, string body, Action<LinuxSoftwareItem>? change = null)
        {
            var item = new LinuxSoftwareItem
            {
                Name = name, Kind = LinuxSoftwareKind.Installer, Source = Script(name.Replace(' ', '-') + ".sh", "#!/bin/bash\n" + body), Moment = LinuxMoment.FirstBoot, Arguments = "x",
            };
            change?.Invoke(item);
            options.Software.Items.Add(item);
        }

        Add("dans l'image", "echo fait >/opt/image", i => i.Moment = LinuxMoment.Image);
        Add("agent", "printf '%s\\n' \"$@\" >/opt/agent; echo \"$2\"", i => { i.Arguments = "--cle {secret}"; i.SecretArguments = SecretValue.FromPlain(License); });
        Add("redemarre", "cat /proc/sys/kernel/random/boot_id >/opt/redemarre", i => i.RestartAfter = RestartBehavior.Always);
        Add("coupure", "echo essai >>/opt/coupure; sync; [ \"$(wc -l </opt/coupure)\" -gt 1 ] || { echo 1 >/proc/sys/kernel/sysrq; echo b >/proc/sysrq-trigger; sleep 60; }");
        Add("portable", "echo non", i => i.Conditions = new DeploymentConditions { ComputerKinds = [ComputerKind.Laptop] });
        Add("machine virtuelle", "cat /proc/sys/kernel/random/boot_id >/opt/vm", i => i.Conditions = new DeploymentConditions { ComputerKinds = [ComputerKind.VirtualMachine], Editions = ["ubuntu-26*"] });
        Add("en echec", "echo raison lisible; exit 7");
        Add("lent", "sleep 600", i => i.TimeoutMinutes = 1);
        Add("noyau", ": >/run/reboot-required", i => i.RestartAfter = RestartBehavior.AtEnd);
        options.Software.Items.Add(new LinuxSoftwareItem
        {
            Name = "du réseau", Kind = LinuxSoftwareKind.Package, Source = Environment.GetEnvironmentVariable("NTLIKE_LINUX_URL") ?? "http://192.0.2.1/outil.deb", Embed = false, Moment = LinuxMoment.FirstBoot,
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

    private sealed class Services(LinuxSessions sessions) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(LinuxSessions) ? sessions : null;
    }
}
