using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.Unattend;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Test qui lance <c>php</c>.</summary>
public sealed class PhpFactAttribute : FactAttribute
{
    public PhpFactAttribute()
    {
        if (OperatingSystem.IsWindows() || !(Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(':').Any(d => File.Exists(Path.Combine(d, "php"))))
        {
            Skip = "php est introuvable.";
        }
    }
}

/// <summary>Extension d'inscription : contenu, calcul du nom, installation. Un vrai FOG : <see cref="FogRegistrationLiveTests"/>.</summary>
public sealed class FogRegistrationPluginTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FogServerModel _server = new();

    public void Dispose()
    {
        _server.Dispose();
        _temp.Dispose();
    }

    private static Preset Preset()
    {
        var preset = new Preset { Name = "Poste standard" };
        var fog = preset.Deployment.Fog;
        fog.Enabled = true;
        fog.ServerUrl = FakeFogServer.ServerUrl;
        fog.Publish.Enabled = true;
        fog.Ssh.Enabled = true;
        fog.Registration.Enabled = true;
        fog.Registration.NameMask = "UC{MAC:12}";
        fog.Registration.Groups.Add("Salle d'essai");
        fog.Registration.Plugin.Enabled = true;
        preset.Unattend.ComputerNameIgnoredAddresses = ["00-50-B6"];
        preset.Domain.Mode = DomainJoinMode.FogClient;
        preset.Domain.Domain = "corp.example.test";
        preset.Domain.OrganizationalUnit = @"OU=L'été\$x,DC=corp";
        preset.Domain.Username = "jonction";
        preset.Domain.Password = SecretValue.FromPlain("secret-domaine");
        return preset;
    }

    [Fact]
    public void No_file_of_the_plugin_holds_the_account_or_its_password()
    {
        var plugin = FogRegistrationPlugin.FromPreset(Preset(), "Image");
        foreach (var (name, content) in plugin.Files().Concat(plugin.Kit()))
        {
            Assert.DoesNotContain("secret-domaine", content, StringComparison.Ordinal);
            Assert.DoesNotContain("jonction\"", content, StringComparison.Ordinal);
            Assert.DoesNotContain("@@", content, StringComparison.Ordinal);
            Assert.DoesNotContain('\r', content);
            Assert.True(content.All(char.IsAscii), name);
            Assert.True(name.EndsWith(".sh", StringComparison.Ordinal) || content.StartsWith("<?php", StringComparison.Ordinal), name);
        }
    }

    [Fact]
    public void The_plan_writes_the_plugin_for_a_manual_installation()
    {
        var preset = Preset();
        var step = Assert.Single(FogRegistrationPlugin.CreateArtifacts(Deploy.Global(preset)));
        Assert.Contains(step.Actions.OfType<WriteTextFileAction>(), a => a.Path.EndsWith(@"FOG\Registration\install.sh", StringComparison.Ordinal));
        Assert.Contains(step.Actions, a => a.Description == "Règle du preset : nom UC{MAC:12} ; domaine corp.example.test");

        // Le même installateur s'obtient sans plan.
        var files = FogRegistrationPlugin.Installer(preset);
        Assert.Equal(step.Actions.OfType<WriteTextFileAction>().ToDictionary(a => WinPath.GetFileName(a.Path), a => a.Content), files);
        Assert.Contains("\"Poste standard\"", files["rule.php"], StringComparison.Ordinal);

        preset.Deployment.Fog.Registration.Plugin.Enabled = false;
        Assert.Empty(FogRegistrationPlugin.CreateArtifacts(Deploy.Global(preset)));
        Assert.Throws<InvalidOperationException>(() => FogRegistrationPlugin.Installer(preset));
        preset.Deployment.Fog.Registration.Plugin.Enabled = true;
        preset.Deployment.Fog.Registration.NameMask = "PC-**-**";
        Assert.Throws<InvalidOperationException>(() => FogRegistrationPlugin.Installer(preset));
    }

    /// <summary>Une image Linux s'inscrit de la même façon : même installateur, avec ou sans snapins.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_plan_of_a_linux_preset_writes_the_plugin_too(bool withSnapins)
    {
        var preset = Preset();
        preset.System = PresetSystem.Linux;
        preset.Deployment.Fog.GenerateSnapins = withSnapins;

        var step = Assert.Single(DeploymentPlanner.CreateArtifacts(Deploy.Global(preset)), s => s.Id.Contains(":fog-registration:", StringComparison.Ordinal));

        Assert.Contains(step.Actions.OfType<WriteTextFileAction>(), a => a.Path.EndsWith(@"FOG\Registration\install.sh", StringComparison.Ordinal));
    }

    [PhpFact]
    public void The_rule_read_by_php_is_the_preset()
    {
        var plugin = FogRegistrationPlugin.FromPreset(Preset(), "Image");
        var file = _temp.Combine("rule.php");
        File.WriteAllText(file, plugin.Rule);

        var rule = JsonNode.Parse(Php($"echo json_encode(include '{file}');"))!;

        Assert.Equal("UC{MAC:12}", rule["pattern"]!.ToString());
        Assert.Equal(@"OU=L'été\$x,DC=corp", rule["ou"]!.ToString());
        Assert.Equal("corp.example.test", rule["domain"]!.ToString());
        Assert.Equal(["Salle d'essai"], rule["groups"]!.AsArray().Select(g => g!.ToString()));
        Assert.Equal(["Image"], rule["images"]!.AsArray().Select(g => g!.ToString()));
        Assert.Equal(["0050B6"], rule["ignored"]!.AsArray().Select(g => g!.ToString()));
        Assert.Equal((true, true, false), ((bool)rule["join"]!, (bool)rule["enforce"]!, (bool)rule["strict"]!));
    }

    /// <summary>FOG ne lit au démarrage que la fiche du poste : la règle du disque et les arguments du groupe y sont écrits.</summary>
    [PhpFact]
    public void A_new_host_gets_the_disk_rule_and_the_arguments_of_its_group()
    {
        var preset = Preset();
        var publish = preset.Deployment.Fog.Publish;
        publish.TargetDisk = new() { Choice = TargetDiskChoice.Smallest };
        publish.GroupKernelArguments = "loglevel=4";
        Assert.Equal((string.Empty, "smallsize=1"), Rule());

        // Le groupe de l'inscription est un des groupes publiés.
        publish.Groups.Add("SALLE D'ESSAI");
        Assert.Equal((string.Empty, "loglevel=4 smallsize=1"), Rule());
        publish.TargetDisk = new();
        Assert.Equal((string.Empty, "loglevel=4"), Rule());
        publish.TargetDisk = new() { Choice = TargetDiskChoice.Only, SerialNumbers = ["S64D", "ZN1"] };
        Assert.Equal(("S64D,ZN1", "loglevel=4"), Rule());

        // Un disque donné à l'inscription passe avant la règle.
        publish.TargetDisk = new() { Choice = TargetDiskChoice.Largest };
        preset.Deployment.Fog.Registration.Plugin.PrimaryDisk = " /dev/nvme0n1 ";
        Assert.Equal(("/dev/nvme0n1", "loglevel=4"), Rule());

        preset.Deployment.Fog.Registration.Plugin.PrimaryDisk = null;
        File.WriteAllText(_temp.Combine("hook.php"), FogRegistrationPlugin.FromPreset(preset, null).Files()["src/Hooks/NtlikeRegistration.php"]);
        File.WriteAllText(_temp.Combine("rule.php"), FogRegistrationPlugin.FromPreset(preset, null).Rule);
        var written = Php($$"""
            namespace FOG\Base { class Hook { public static $requestMacs = []; public function __construct() {} public function registerInstalled($h) {} } }
            namespace {
                class Host {
                    public $set = [];
                    public function __construct(private $arguments) {}
                    public function get($k) { return $this->set[$k] ?? ['id' => 5, 'name' => '0a1b2c3d4e5f', 'kernelArgs' => $this->arguments][$k] ?? ''; }
                    public function set($k, $v) { $this->set[$k] = $v; }
                    public function getMyMacs() { return []; }
                    public function save() { return true; }
                    public function load() {}
                }
                ini_set('error_log', '/dev/null');
                require '{{_temp.Combine("hook.php")}}';
                $rule = ['id' => 'r', 'pattern' => '', 'join' => false, 'enforce' => false] + include '{{_temp.Combine("rule.php")}}';
                $hook = new \FOG\Plugins\Ntlike\Hooks\NtlikeRegistration();
                foreach (['', ' acpi=off loglevel=7  smallsize=1'] as $arguments) {
                    $host = new Host($arguments);
                    (new ReflectionMethod($hook, 'apply'))->invoke($hook, $host, $rule);
                    echo $host->set['kernelArgs'], '|', $host->set['kernelDevice'] ?? '-', "\n";
                }
            }
            """);
        Assert.Equal("loglevel=4 largesize=1|-\nacpi=off smallsize=1 loglevel=4 largesize=1|-\n", written);

        (string Disk, string Arguments) Rule()
        {
            var file = _temp.Combine("rule.php");
            File.WriteAllText(file, FogRegistrationPlugin.FromPreset(preset, "Image").Rule);
            var rule = JsonNode.Parse(Php($"echo json_encode(include '{file}');"))!;
            return (rule["disk"]!.ToString(), rule["arguments"]!.ToString());
        }
    }

    /// <summary>Même nom que sur le poste et que dans l'inventaire, pour les mêmes tirages que <see cref="ComputerNameExpectationTests"/>.</summary>
    [PhpFact]
    public void Php_and_the_expectation_give_the_same_name()
    {
        var cases = ComputerNameExpectationTests.Samples(400).ToList();
        File.WriteAllText(_temp.Combine("hook.php"), FogRegistrationPlugin.FromPreset(Preset(), null).Files()["src/Hooks/NtlikeRegistration.php"]);
        var script = new StringBuilder("namespace FOG\\Base { class Hook { public function __construct() {} public function registerInstalled($h) {} } }\nnamespace {\n")
            .AppendLine($"require '{_temp.Combine("hook.php")}';")
            .AppendLine("$hook = new \\FOG\\Plugins\\Ntlike\\Hooks\\NtlikeRegistration();")
            .AppendLine("$serial = new ReflectionMethod($hook, 'serial'); $name = new ReflectionMethod($hook, 'computeName');");
        foreach (var (rule, mac, serial) in cases)
        {
            var address = NetworkAddress.IsIgnored(mac, rule.IgnoredAddresses) ? string.Empty : NetworkAddress.Complete(mac) ?? string.Empty;
            script.AppendLine($"$_POST['sysserial'] = {FogRegistrationPlugin.PhpQuote(serial)}; echo implode('|', $name->invoke($hook, {FogRegistrationPlugin.PhpQuote(rule.Pattern)}, {(rule.IsStrict ? "true" : "false")}, {FogRegistrationPlugin.PhpQuote(address)}, $serial->invoke($hook))), \"\\n\";");
        }

        var names = Php(script.Append('}').ToString()).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(cases.Count, names.Length);
        for (var i = 0; i < cases.Count; i++)
        {
            var expected = ComputerNameExpectation.Compute(cases[i].Rule, cases[i].Mac, cases[i].Serial);
            Assert.True(names[i].Split('|')[0] == (expected.Name ?? string.Empty), $"{cases[i]} : {expected} / {names[i]}");
        }
    }

    [Theory]
    [InlineData("PC-***", true, null)]
    [InlineData("UC{MAC:12}", true, null)]
    [InlineData("UC{MAC:12}", false, "FOG")]
    [InlineData("UC{MAC:99}", true, "")]
    [InlineData("UC{MAC:6}*", true, "mélangent")]
    [InlineData("UC{MAC:6}{SYSSERIAL}", true, "mélangent")]
    public void The_words_of_windows_need_the_plugin(string mask, bool plugin, string? problem)
    {
        var registration = new FogRegistrationOptions { NameMask = mask, Plugin = { Enabled = plugin } };
        var error = FogRegistrationPlugin.MaskError(registration);
        if (problem is null)
        {
            Assert.Null(error);
        }
        else
        {
            Assert.NotNull(error);
            if (problem.Length > 3)
            {
                Assert.Contains(problem, error, StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData("a4bbcc000001", "[NTLike] a renommer : raison. Bureau", true, "Bureau")]
    [InlineData("PC-1", "[NTLike] a renommer : raison. ", false, "")]
    [InlineData("a4bbcc000001", "Bureau. Salle", false, "Bureau. Salle")]
    public void A_host_waits_for_its_name_until_someone_gives_it(string name, string description, bool waits, string rest)
    {
        Assert.Equal(waits, FogRegistrationPlugin.IsToRename(new FogHost { Name = name, Description = description }));
        Assert.Equal(rest, FogRegistrationPlugin.WithoutMark(description));
    }

    /// <summary>Le vrai installateur, sur un dossier : deux presets partagent l'extension, qui part avec le dernier.</summary>
    [NonWindowsFact]
    public async Task Each_preset_keeps_its_own_rule()
    {
        var root = RootedFogShell.Prepare(_temp.Combine("server"));
        var cache = Directory.CreateDirectory(Path.Combine(root, "base", "cache")).FullName;
        var target = Path.Combine(root, "base", "plugins", "ntlike");
        using var shell = new RootedFogShell(root);
        var server = new FogPluginServer(shell, null);
        var (first, second) = (Preset(), Preset());
        (first.Deployment.Fog.Registration.Slug, second.Deployment.Fog.Registration.Slug) = ("un", "deux");
        Assert.Empty(await server.ReadAsync(default));

        await server.InstallAsync(FogRegistrationPlugin.FromPreset(first, "A"), default);
        File.WriteAllText(Path.Combine(cache, "pluginsrc.1.json"), "{}");
        await server.InstallAsync(FogRegistrationPlugin.FromPreset(second, "B"), default);
        Assert.Equal(4, (await server.ReadAsync(default)).Count);
        Assert.Empty(Directory.EnumerateFiles(cache));
        Assert.Empty(Directory.EnumerateFiles(target, "*.ntlike", SearchOption.AllDirectories));

        Assert.False(await server.RemoveAsync("un", default));
        Assert.Equal(["deux.php"], Directory.EnumerateFiles(Path.Combine(target, "config", "rules")).Select(Path.GetFileName));
        Assert.True(await server.RemoveAsync("deux", default));
        Assert.False(Directory.Exists(target));
    }

    /// <summary>Deux presets d'un même groupe : le poste suit celui dont FOG lui a donné l'image, quel que soit l'ordre des identifiants.</summary>
    [PhpFact]
    public void The_preset_of_the_image_comes_before_the_presets_of_the_group()
    {
        var root = _temp.Combine("ntlike");
        foreach (var (slug, image, more) in new[] { ("a", "Image A", "Autre"), ("b", "Image B", null), ("c", "Image C", "Image D") })
        {
            var preset = Preset();
            preset.Deployment.Fog.Registration.Slug = slug;
            preset.Deployment.Fog.Registration.Plugin.Images = more is null ? [] : [more, "Image B"];
            foreach (var (name, content) in FogRegistrationPlugin.FromPreset(preset, image).Files())
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, name))!);
                File.WriteAllText(Path.Combine(root, name), content);
            }
        }

        var chosen = Php($$"""
            namespace FOG\Base { class Hook { public function __construct() {} public function registerInstalled($h) {} } }
            namespace FOG\Items { class Group { public function __construct($id) {} public function get($k) { return "salle D'ESSAI"; } } }
            namespace {
                class Host {
                    public function __construct(private $image, private $groups) {}
                    public function get($k) { return $k === 'groups' ? $this->groups : ('' === $this->image ? 0 : 5); }
                    public function getImageName() { return $this->image; }
                }
                require '{{root}}/src/Hooks/NtlikeRegistration.php';
                $hook = new \FOG\Plugins\Ntlike\Hooks\NtlikeRegistration();
                $find = new ReflectionMethod($hook, 'ruleFor');
                foreach ([['image b', [1]], ['Image D', [1]], ['Inconnue', [1]], ['', [1]], ['Inconnue', []]] as [$image, $groups]) {
                    echo $find->invoke($hook, new Host($image, $groups))['id'] ?? '-', ' ';
                }
            }
            """);

        Assert.Equal("b c a a -", chosen.Trim());
    }

    /// <summary>Identifiant changé : l'ancienne règle de la même image part, celle d'un preset qui ne fait que citer l'image reste.</summary>
    [NonWindowsFact]
    public async Task A_published_image_has_one_rule()
    {
        var root = RootedFogShell.Prepare(_temp.Combine("server"));
        var rules = Path.Combine(root, "base", "plugins", "ntlike", "config", "rules");
        Directory.CreateDirectory(Path.Combine(root, "base"));
        _server.Add("plugin", new JsonObject { ["name"] = "ntlike", ["state"] = "0", ["installed"] = "0" });
        var (other, preset) = (Preset(), Preset());
        other.Name = "Autre";
        other.Deployment.Fog.Registration.Slug = "autre";
        other.Deployment.Fog.Registration.Plugin.Images = ["L'été d'essai"];
        preset.Name = "L'été d'essai";
        preset.Deployment.Fog.Registration.Slug = "ancien";
        await RunAsync(other, true);
        await RunAsync(preset, true);
        preset.Deployment.Fog.Registration.Slug = "nouveau";
        preset.Domain.OrganizationalUnit = "OU=Neuve";

        Assert.Contains(new FogPublishChange("règle ancien", "en place", "retirée"), await RunAsync(preset, false));
        Assert.Equal(["ancien.php", "autre.php"], Names());

        Assert.Contains(new FogPublishChange("règle ancien", "en place", "retirée"), await RunAsync(preset, true));
        Assert.Equal(["autre.php", "nouveau.php"], Names());
        Assert.Empty(await RunAsync(preset, true));

        IEnumerable<string?> Names() => Directory.EnumerateFiles(rules).Select(Path.GetFileName).Order(StringComparer.Ordinal);

        async Task<IReadOnlyList<FogPublishChange>> RunAsync(Preset published, bool apply)
        {
            using var client = _server.Client();
            using var publisher = new FogPublisher(client, published, new FogPublishInputs { Build = 26200 }, openShell: _ => Task.FromResult<IFogServerShell?>(new RootedFogShell(root)));
            var report = apply ? await publisher.PublishAsync() : await publisher.PreviewAsync();
            Assert.False(report.HasFailures, string.Join('\n', report.Items));
            return report.Items.Single(i => i.Kind == FogPublishKind.Plugin).Changes;
        }
    }

    [NonWindowsFact]
    public async Task A_publication_installs_and_starts_the_plugin_once_then_removes_it()
    {
        var root = RootedFogShell.Prepare(_temp.Combine("server"));
        var target = Path.Combine(root, "base", "plugins", "ntlike");
        Directory.CreateDirectory(Path.Combine(root, "base"));
        _server.Add("plugin", new JsonObject { ["name"] = "ntlike", ["state"] = "0", ["installed"] = "0" });
        var preset = Preset();

        var preview = await RunAsync(false);
        Assert.False(Directory.Exists(target));
        Assert.Empty(_server.Writes);
        var item = Item(preview);
        Assert.Equal(FogPublishOutcome.Created, item.Outcome);
        Assert.Contains("nom UC{MAC:12}", item.Notes);
        Assert.Contains("domaine corp.example.test", item.Notes);

        var published = await RunAsync(true);
        Assert.False(published.HasFailures, string.Join('\n', published.Items));
        Assert.Equal("1", _server.Named("plugin", "ntlike")["installed"]!.ToString());
        Assert.Equal("1", _server.Setting("FOG_PLUGINSYS_ENABLED"));
        Assert.Contains(_server.All("regprofile").Select(p => p["nameMask"]?.ToString()).Append(_server.Setting("FOG_QUICKREG_SYS_NAME")), m => m == "MAC");
        Assert.Equal(FogPublishOutcome.Unchanged, Item(await RunAsync(true)).Outcome);

        preset.Domain.OrganizationalUnit = "OU=Autre";
        Assert.Equal("règle " + preset.Deployment.Fog.Registration.Slug, Assert.Single(Item(await RunAsync(true)).Changes).Label);

        preset.Deployment.Fog.Registration.Plugin.Enabled = false;
        preset.Deployment.Fog.Registration.NameMask = "MAC";
        Assert.False((await RunAsync(true)).HasFailures);
        Assert.False(Directory.Exists(target));
        Assert.Equal("0", _server.Named("plugin", "ntlike")["state"]!.ToString());

        async Task<FogPublishReport> RunAsync(bool apply)
        {
            using var client = _server.Client();
            using var publisher = new FogPublisher(client, preset, new FogPublishInputs { Build = 26200 }, openShell: _ => Task.FromResult<IFogServerShell?>(new RootedFogShell(root)));
            return apply ? await publisher.PublishAsync() : await publisher.PreviewAsync();
        }

        static FogPublishItem Item(FogPublishReport report) => report.Items.Single(i => i.Kind == FogPublishKind.Plugin);
    }

    [Fact]
    public async Task Without_ssh_nothing_is_registered_under_a_wrong_name()
    {
        using var client = _server.Client();
        using var publisher = new FogPublisher(client, Preset(), new FogPublishInputs { Build = 26200 });

        var item = Assert.Single((await publisher.PublishAsync()).Items);

        Assert.Equal((FogPublishKind.Plugin, FogPublishOutcome.Failed), (item.Kind, item.Outcome));
        Assert.Empty(_server.Writes);
    }

    /// <summary>Installée à la main avec le kit : FOG la connaît, active ou non.</summary>
    [Theory]
    [InlineData("1")]
    [InlineData("0")]
    public async Task Without_ssh_a_plugin_installed_by_hand_is_enough(string active)
    {
        _server.Add("plugin", new JsonObject { ["name"] = "ntlike", ["state"] = active, ["installed"] = active });
        _server.Named("setting", "FOG_AD_DEFAULT_USER")["value"] = "compte-fog";
        using var client = _server.Client();
        using var publisher = new FogPublisher(client, Preset(), new FogPublishInputs { Build = 26200 });
        var problems = new List<string>();
        await publisher.CheckAsync(problems.Add, _ => { });
        Assert.Empty(problems);
        Assert.Empty(_server.Writes);

        var report = await publisher.PublishAsync();

        Assert.False(report.HasFailures, string.Join('\n', report.Items));
        var item = report.Items.Single(i => i.Kind == FogPublishKind.Plugin);
        Assert.Contains("non comparée", Assert.Single(item.Warnings), StringComparison.Ordinal);
        Assert.Equal(active == "0", item.Changes.Any(c => c.Label == "extension"));
        Assert.Equal(("1", "1"), (_server.Named("plugin", "ntlike")["state"]!.ToString(), _server.Named("plugin", "ntlike")["installed"]!.ToString()));
        Assert.Equal("1", _server.Setting("FOG_PLUGINSYS_ENABLED"));
    }

    /// <summary>L'extension sert à un autre preset : retirer une ancienne règle de celui-ci n'est qu'un ménage.</summary>
    [Fact]
    public async Task An_unavailable_ssh_password_does_not_stop_a_preset_without_the_plugin()
    {
        _server.Add("plugin", new JsonObject { ["name"] = "ntlike", ["state"] = "1", ["installed"] = "1" });
        var preset = WithoutPlugin();
        using var client = _server.Client();
        using var publisher = new FogPublisher(client, preset, new FogPublishInputs { Build = 26200 }, openShell: _ => throw new SecretResolutionException("Saisie impossible."));
        var problems = new List<string>();
        await publisher.CheckAsync(problems.Add, _ => { });
        Assert.Empty(problems);

        var item = (await publisher.PublishAsync()).Items.Single(i => i.Kind == FogPublishKind.Plugin);
        Assert.Equal(FogPublishOutcome.Skipped, item.Outcome);
        Assert.Contains("Saisie impossible", Assert.Single(item.Warnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_ssh_password_typed_for_a_build_also_serves_to_remove_the_rule(bool isTyped)
    {
        var preset = WithoutPlugin();
        preset.Deployment.Fog.Ssh.Password = SecretValue.PromptAtBuild();
        var context = Deploy.Global(preset, secrets: new SecretResolver(prompt: isTyped ? _ => "tapé" : null));

        var secrets = FogResolvedSecrets.Collect(context, []);

        Assert.Empty(context.Issues);
        Assert.Equal(isTyped ? 1 : 0, secrets.Used.Count(s => s.Path == "deployment.fog.ssh.password"));
        if (isTyped)
        {
            Assert.Equal("tapé", secrets.Resolve(preset.Deployment.Fog.Ssh.Password, "SSH"));
        }
    }

    /// <summary>Le compte vient des réglages de FOG, ou du preset s'il les publie.</summary>
    [Theory]
    [InlineData("", false, true)]
    [InlineData("compte-fog", false, false)]
    [InlineData("", true, false)]
    public async Task A_domain_without_any_join_account_is_said(string account, bool publishes, bool warns)
    {
        _server.Add("plugin", new JsonObject { ["name"] = "ntlike", ["state"] = "1", ["installed"] = "1" });
        _server.Named("setting", "FOG_AD_DEFAULT_USER")["value"] = account;
        var preset = Preset();
        preset.Deployment.Fog.Publish.ActiveDirectoryDefaults = publishes;
        using var client = _server.Client();
        using var publisher = new FogPublisher(client, preset, new FogPublishInputs { Build = 26200 });

        var report = await publisher.PreviewAsync();

        Assert.False(report.HasFailures, string.Join('\n', report.Items));
        Assert.Equal(warns, report.Items.Single(i => i.Kind == FogPublishKind.Plugin).Warnings.Any(w => w.Contains("compte de jonction", StringComparison.Ordinal)));
    }

    private static Preset WithoutPlugin()
    {
        var preset = Preset();
        preset.Deployment.Fog.Registration.Plugin.Enabled = false;
        preset.Deployment.Fog.Registration.NameMask = "MAC";
        return preset;
    }

    private string Php(string code)
    {
        var file = _temp.Combine("run.php");
        File.WriteAllText(file, "<?php\n" + code);
        using var process = Process.Start(new ProcessStartInfo("php", ["-d", "display_errors=stderr", file]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0 && errors.Result.Length == 0, errors.Result + output);
        return output;
    }
}
