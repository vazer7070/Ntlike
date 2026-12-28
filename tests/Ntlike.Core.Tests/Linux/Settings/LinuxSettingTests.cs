using System.Diagnostics;
using System.Text.Json.Nodes;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Services;
using Ntlike.Core.Linux.Settings;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Settings;

public sealed class LinuxSettingTests
{
    private static readonly LinuxSettingModule Module = new();

    private static readonly LinuxSettingCatalog Catalog = LinuxSettingCatalog.Default;

    [Fact]
    public void Empty_options_plan_nothing() => Assert.Empty(LinuxPlans.Steps(Module, _ => { }));

    [Fact]
    public void Catalogue_is_complete()
    {
        Assert.InRange(Catalog.Settings.Count, 250, 1000);
        Assert.Equal(Catalog.Settings.Count, Catalog.Settings.Select(s => s.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.All(Catalog.Settings, s =>
        {
            Assert.InRange(s.Name.Length, 1, 70);
            Assert.False(string.IsNullOrEmpty(s.Source), s.Id);
            Assert.True(s.Input is not { Type: LinuxSettingInputType.Choice } input || (input.Choices.Count > 1 && input.Choices.Any(c => c.Value == input.Default)), s.Id);
        });
    }

    /// <summary>Les appels de tous les réglages sont du bash valide, avec des valeurs qui contiennent des signes du langage.</summary>
    [Fact]
    public void Every_setting_gives_valid_bash()
    {
        var items = Catalog.Settings.Select(s =>
        {
            const string hostile = "a'b\"c$(d)`e`";
            return new LinuxSettingScript.Item(s, s.Input is { Type: LinuxSettingInputType.Text, Pattern: null } ? hostile : LinuxSettingCatalog.Value(s, null) ?? s.Input?.Example);
        }).ToList();
        var script = string.Join('\n', [.. LinuxSettingScript.Apply(items), LinuxSettingScript.Packages(items), .. LinuxSettingScript.FirstBoot(items)]);

        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var bash = Process.Start(new ProcessStartInfo("bash", ["-n"]) { RedirectStandardInput = true, RedirectStandardError = true })!;
        bash.StandardInput.Write(script + "\n");
        bash.StandardInput.Close();
        Assert.Equal(string.Empty, bash.StandardError.ReadToEnd());
        bash.WaitForExit();
        Assert.Equal(0, bash.ExitCode);
    }

    [Theory]
    [InlineData("a.b", "a.b", null)]
    [InlineData(" a.b=1 ", "a.b", "1")]
    [InlineData("a.b=x=y", "a.b", "x=y")]
    [InlineData("a.b=", "a.b", "")]
    public void Choices_are_read(string text, string id, string? value) => Assert.Equal(new LinuxSettingChoiceText(id, value), LinuxSettingChoiceText.Parse(text));

    [Fact]
    public void An_example_is_never_written()
    {
        var setting = LinuxSettingCatalog.Default.Find("network.proxy")!;

        Assert.Null(LinuxSettingCatalog.Value(setting, null));
        Assert.NotNull(LinuxSettingCatalog.Problem(setting, null));
        Assert.DoesNotContain(LinuxPlans.Steps(Module, l => l.Settings.Apply.Add("network.proxy")), s => s.Body.Contains("proxy.exemple", StringComparison.Ordinal));
        Assert.All(LinuxSettingCatalog.Default.Settings.Where(s => s.Recommended), s => Assert.Null(LinuxSettingCatalog.Problem(s, LinuxSettingCatalog.Value(s, null))));
    }

    [Fact]
    public void Preview_says_what_every_setting_writes()
    {
        foreach (var setting in LinuxSettingCatalog.Default.Settings)
        {
            var effects = LinuxSettingPreview.Of(setting, null, []);
            Assert.NotEmpty(effects);
            Assert.All(effects, e => Assert.False(e.Target.Length == 0 || string.IsNullOrWhiteSpace(e.Text) || e.Text.Contains("{}", StringComparison.Ordinal), setting.Id));
        }

        var length = LinuxSettingCatalog.Default.Find("security.password-length")!;
        Assert.Contains(LinuxSettingPreview.Of(length, "17", ["ubuntu", "debian"]), e => e.Text.Contains("17", StringComparison.Ordinal));

        var folder = Assert.Single(LinuxSettingPreview.Of(LinuxSettingCatalog.Default.Find("browsers.start-pages")!, "https://a/, https://b/", []));
        Assert.Equal((5, "RestoreOnStartup = 4\nRestoreOnStartupURLs = [\"https://a/\",\"https://b/\"]"), (folder.Target.Split('\n').Length, folder.Text));
    }

    [Fact]
    public void Expanded_settings_write_the_same_lines()
    {
        // Mêmes appels que ceux du réglage, comparés sur chaque distribution.
        foreach (var family in new[] { "ubuntu", "debian", "fedora", "rhel", "suse", "arch" })
        {
            foreach (var setting in LinuxSettingCatalog.Default.Settings.Where(s => s.Concerns([family])))
            {
                if (!LinuxSettingPreview.TryExpand(setting, null, [family], out var expanded))
                {
                    Assert.Empty(expanded.Values);
                    continue;
                }

                var lines = LinuxSettingPreview.Of(setting, null, [family]).SelectMany(e => e.Text.Split('\n')).Order(StringComparer.Ordinal);
                Assert.Equal(lines, expanded.Values.Select(v => (v.Section is null ? string.Empty : $"[{v.Section}] ") + v.Key + v.Separator + v.Value).Concat(expanded.Sysctl.Select(p => $"{p.Name} = {p.Value}")).Order(StringComparer.Ordinal));
            }
        }

        var other = LinuxSettingCatalog.Default.Settings.First(s => s.Operations.All(o => o.Op == LinuxSettingOperationKind.Dconf));
        Assert.False(LinuxSettingPreview.TryExpand(other, null, ["ubuntu"], out _));
    }

    [Fact]
    public void Last_value_of_a_setting_counts()
    {
        var item = Assert.Single(LinuxSettingScript.Items(["boot.menu-delay=3", "absent", "boot.menu-delay=7", "boot.menu-delay=x"]));

        Assert.Equal("7", item.Value);
    }

    [Theory]
    [InlineData(LinuxKeyFormat.Plain, "K=a \"$b\"")]
    [InlineData(LinuxKeyFormat.Shell, "K=\"a \\\"\\$b\\\"\"")]
    [InlineData(LinuxKeyFormat.Spaced, "K = a \"$b\"")]
    [InlineData(LinuxKeyFormat.Space, "K a \"$b\"")]
    [InlineData(LinuxKeyFormat.Colon, "K: a \"$b\"")]
    [InlineData(LinuxKeyFormat.Apt, "K \"a \"$b\"\";")]
    public void Lines(LinuxKeyFormat format, string expected) => Assert.Equal(expected, LinuxSettingScript.Line("K", "a \"$b\"", format));

    /// <summary>JSON : tous les réglages d'un même fichier en une écriture.</summary>
    [Fact]
    public void Settings_of_one_json_file_are_written_once()
    {
        var firefox = Catalog.Settings.Where(s => s.Id.StartsWith("firefox.", StringComparison.Ordinal)).Select(s => s.Id).ToList();
        var step = Assert.Single(LinuxPlans.Steps(Module, l => l.Settings.Apply.AddRange(firefox)), s => s.Moment == LinuxMoment.Image);

        Assert.True(firefox.Count > 5);
        Assert.Single(step.Body.Split('\n'), l => l.StartsWith("ntl_setting_json '/etc/firefox/policies/policies.json'", StringComparison.Ordinal));
    }

    /// <summary>Une liste devient un tableau JSON, ou un texte à virgules pour les stratégies qui l'attendent ; les autres valeurs gardent leur nature.</summary>
    [Fact]
    public void Browser_policies_keep_the_types_of_the_publishers()
    {
        var items = LinuxSettingScript.Items(
        [
            "browsers.start-pages=https://a.exemple/, https://b.exemple/?q='x'", "browsers.blocked-extensions", "browsers.kerberos=*.exemple.fr exemple.fr",
            "browsers.homepage=https://a.exemple/", "browsers.no-private-browsing", "browsers.search-engine=https://x.exemple/?q={searchTerms}&s=1",
            "browsers.start-pages=https://a.exemple/, https://b.exemple/",
        ]);
        var files = LinuxSettingScript.Apply(items).Where(l => l.StartsWith("ntl_setting_json", StringComparison.Ordinal))
            .Select(l => l.Split('\'')).ToDictionary(p => p[1], p => JsonNode.Parse(p[3])!.AsObject());

        Assert.Equal(["/etc/brave", "/etc/chromium", "/etc/chromium-browser", "/etc/opt/chrome", "/etc/opt/edge"], files.Keys.Select(f => f.Replace("/policies/managed/ntlike.json", string.Empty, StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        var chrome = files["/etc/opt/chrome/policies/managed/ntlike.json"];
        Assert.Equal("[\"https://a.exemple/\",\"https://b.exemple/\"]", chrome["RestoreOnStartupURLs"]!.ToJsonString());
        Assert.Equal(4, chrome["RestoreOnStartup"]!.GetValue<int>());
        Assert.Equal("[\"*\"]", chrome["ExtensionInstallBlocklist"]!.ToJsonString());
        Assert.Equal("*.exemple.fr,exemple.fr", chrome["AuthServerAllowlist"]!.GetValue<string>());
        Assert.Equal("https://x.exemple/?q={searchTerms}&s=1", chrome["DefaultSearchProviderSearchURL"]!.GetValue<string>());
        Assert.False(chrome["HomepageIsNewTabPage"]!.GetValue<bool>());
        var edge = files["/etc/opt/edge/policies/managed/ntlike.json"];
        Assert.True(edge.ContainsKey("InPrivateModeAvailability") && !edge.ContainsKey("IncognitoModeAvailability"));
        Assert.True(files["/etc/brave/policies/managed/ntlike.json"]["TorDisabled"]!.GetValue<bool>());
    }

    /// <summary>Ce que NTLike écrit dans un fichier JSON se relit avec la valeur choisie.</summary>
    [Fact]
    public void Values_of_json_files_are_read_again()
    {
        foreach (var setting in Catalog.Settings.Where(s => s.Operations.All(o => o.Op == LinuxSettingOperationKind.Json)))
        {
            var value = setting.Input is { Type: LinuxSettingInputType.List } ? (LinuxSettingCatalog.Value(setting, null) ?? setting.Input.Example) + ", " + setting.Input.Example : LinuxSettingCatalog.Value(setting, null) ?? setting.Input?.Example;
            using var root = LinuxRootSamples.Services().File("/etc/os-release", "ID=ubuntu\nID_LIKE=debian\n");
            foreach (var line in LinuxSettingScript.Apply([new(setting, value)]).Where(l => l.StartsWith("ntl_setting_json", StringComparison.Ordinal)))
            {
                var file = line.Split('\'')[1];
                root.File(file, line[(line.IndexOf(file, StringComparison.Ordinal) + file.Length + 3)..^1].Replace("'\\''", "'", StringComparison.Ordinal));
            }

            var reading = new LinuxSettingReader(root, LinuxServiceInventory.Read(root)).Read(setting);
            Assert.Equal((setting.Id, LinuxSettingState.Applied, value), (setting.Id, reading.State, reading.Value));
        }
    }

    [Fact]
    public void Free_values()
    {
        var step = Assert.Single(LinuxPlans.Steps(Module, l =>
        {
            l.Settings.Sysctl.Add(new() { Name = "vm.swappiness", Value = "10" });
            l.Settings.Environment.Add(new() { Name = "EDITOR", Value = "vim" });
            l.Settings.Limits.AddRange([new() { Item = "nofile", Value = "65536" }, new() { Domain = "@salle", Kind = LinuxLimitKind.Hard, Item = "nproc", Value = "unlimited" }]);
            l.Settings.TemporaryFiles.Add("d /srv/echange 1777 root root 7d");
            l.Settings.Values.AddRange(
            [
                new() { File = "/etc/a.ini", Section = "S", Key = "K", Value = "1" },
                new() { File = "/etc/a.ini", Section = "S", Key = "K", Value = "2" },
                new() { File = "/etc/b.conf", Key = "Port", Value = "22", Separator = " " },
                new() { File = "/etc/b.conf", Key = "Retiré", Value = null },
            ]);
        }));

        Assert.Equal(
            """
            ntl_setting_sysctl 'vm.swappiness' '10'
            ntl_setting_environment 'EDITOR' 'vim'
            ntl_write /etc/security/limits.d/zz-ntlike.conf 0644 '* - nofile 65536
            @salle hard nproc unlimited
            '
            ntl_write /etc/tmpfiles.d/zz-ntlike.conf 0644 'd /srv/echange 1777 root root 7d
            '
            ntl_value '/etc/a.ini' 'S' 'K' 'K=1
            K=2'
            ntl_value '/etc/b.conf' '' 'Port' 'Port 22'
            ntl_value '/etc/b.conf' '' 'Retiré' ''
            ntl_setting_finish
            """.ReplaceLineEndings("\n"),
            step.Body);
    }

    /// <summary>Ce que l'installeur réécrit est refait après lui ; le reste, dans l'image seulement.</summary>
    [Fact]
    public void Files_of_the_installer_are_written_again()
    {
        var steps = LinuxPlans.Steps(Module, l =>
        {
            l.Install.Enabled = true;
            l.Settings.Values.AddRange([new() { File = "/etc/fstab", Key = "tmpfs", Value = "/tmp tmpfs defaults 0 0", Separator = " " }, new() { File = "/etc/a.ini", Key = "K", Value = "1" }]);
        });

        Assert.Equal([LinuxMoment.Image, LinuxMoment.Install], steps.Select(s => s.Moment));
        Assert.Contains("/etc/a.ini", steps[0].Body, StringComparison.Ordinal);
        Assert.Contains("/etc/fstab", steps[1].Body, StringComparison.Ordinal);
        Assert.DoesNotContain("/etc/a.ini", steps[1].Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("# K=0\nK = 1\nK=2\n[S]\nK=3", null, false, "2")]
    [InlineData("K=1\n[S]\n;K=9\n K: \"trois\" \n[T]\nK=4", "S", false, "trois")]
    [InlineData("Clé \"a b\";", null, false, null)]
    [InlineData("k 1\nK 2\nMatch User x\n K 3", null, true, "1")]
    [InlineData("KK=1", null, false, null)]
    [InlineData(null, null, false, null)]
    public void Values_of_a_file(string? text, string? section, bool ssh, string? expected) => Assert.Equal(expected, LinuxConfigFile.Value(text, section, "K", ssh));

    [Fact]
    public void Value_of_apt() => Assert.Equal("a b", LinuxConfigFile.Value("APT::X \"a b\";", null, "APT::X"));

    [Fact]
    public void State_of_the_settings_is_read_in_the_image()
    {
        using var root = LinuxRootSamples.Services()
            .File("/etc/os-release", "ID=ubuntu\nID_LIKE=debian\nVERSION_ID=\"24.04\"\n")
            .File("/etc/default/grub", "GRUB_TIMEOUT=0\nGRUB_CMDLINE_LINUX_DEFAULT=\"quiet splash\"\n")
            .File("/etc/default/grub.d/zz-ntlike-settings.cfg", "GRUB_TIMEOUT=\"3\"\nntlike_sans 'splash'\nGRUB_CMDLINE_LINUX_DEFAULT=\"$GRUB_CMDLINE_LINUX_DEFAULT mitigations=off\"\n")
            .File("/usr/lib/sysctl.d/10-magic.conf", "kernel.sysrq = 176\n")
            .File("/usr/bin/gnome-shell")
            .File("/usr/share/glib-2.0/schemas/org.gnome.shell.gschema.xml", "<schemalist><schema path=\"/org/gnome/shell/\" id=\"org.gnome.shell\"></schema></schemalist>")
            .File("/etc/dconf/db/local.d/90-ntlike", "[org/gnome/shell]\ndisabled-extensions=['ding@rastersoft.com', 'x']\n");
        var reader = new LinuxSettingReader(root, LinuxServiceInventory.Read(root));

        Assert.Equal(new(LinuxSettingState.Applied, "3"), Read("boot.menu-delay"));
        Assert.Equal(new(LinuxSettingState.Applied, "176"), Read("kernel.sysrq"));
        Assert.Equal(LinuxSettingState.Applied, Read("boot.no-splash").State);
        Assert.Equal(LinuxSettingState.Applied, Read("kernel.no-mitigations").State);
        Assert.Equal(LinuxSettingState.Applied, Read("desktop.no-icons").State);
        Assert.Equal(LinuxSettingState.NotApplied, Read("dock.remove").State);
        Assert.Equal(LinuxSettingState.NotApplied, Read("network.disable-ipv6").State);
        Assert.Equal(LinuxSettingState.Unknown, Read("boot.kernel-arguments").State);
        Assert.Equal(LinuxSettingState.Irrelevant, Read("security.crypto-policy").State);

        LinuxSettingReading Read(string id) => reader.Read(Catalog.Find(id)!);
    }

    /// <summary>openSUSE : un fichier d'<c>/etc</c> remplace celui de <c>/usr/etc</c>, dont il garde donc le contenu.</summary>
    [Fact]
    public void Files_kept_in_usr_etc_are_completed()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial().WithFile("/usr/etc/login.defs", "UMASK 022\nCREATE_HOME yes\n").WithFile("/usr/etc/zypp/zypp.conf", "[main]\nmultiversion = kernel\n")
            .WithFile("/usr/etc/a.conf", "un 1\ndeux 2\n").WithFile("/usr/etc/b.conf", "un 1\n").WithFile("/etc/zypp/zypp.conf.d/x");
        trial.InRoot(string.Empty, """
            ntl_setting_key /etc/login.defs '' UMASK 'UMASK 077'
            ntl_setting_key /etc/zypp/zypp.conf main K K=1
            ntl_value /etc/a.conf '' deux 'deux 3'
            ntl_value /etc/b.conf '' absent ''
            ntl_setting_if '' '' /etc/a.conf ''
            ! ntl_setting_if '' '' /etc/c.conf ''
            """, hasTarget: true);

        Assert.Equal("UMASK 077\nCREATE_HOME yes\n", trial.Read("/etc/login.defs"));
        Assert.Equal("[main]\nK=1\n", trial.Read("/etc/zypp/zypp.conf.d/zz-ntlike.conf"));
        Assert.Equal("un 1\ndeux 3\n", trial.Read("/etc/a.conf"));
        Assert.False(File.Exists(trial.In("/etc/b.conf")) || File.Exists(trial.In("/etc/zypp/zypp.conf")));

        Directory.CreateDirectory(trial.In("/etc/login.defs.d"));
        trial.InRoot(string.Empty, "ntl_setting_key /etc/login.defs '' UMASK 'UMASK 027'", hasTarget: true);
        Assert.Equal("UMASK 027\n", trial.Read("/etc/login.defs.d/zz-ntlike.defs"));
    }

    [Fact]
    public void State_is_also_read_in_usr_etc()
    {
        using var root = LinuxRootSamples.Services().File("/etc/os-release", "ID=opensuse-leap\nID_LIKE=\"suse opensuse\"\n")
            .File("/usr/etc/login.defs", "UMASK 022\nHOME_MODE 0700\nPASS_MAX_DAYS 99999\n").File("/etc/login.defs.d/zz-ntlike.defs", "PASS_MAX_DAYS 90\nPASS_WARN_AGE 14\n");
        var reader = new LinuxSettingReader(root, LinuxServiceInventory.Read(root));

        Assert.Equal(new(LinuxSettingState.Applied, "90"), reader.Read(Catalog.Find("security.password-expiry")!));
        Assert.Equal(new(LinuxSettingState.Applied, "022"), reader.Read(Catalog.Find("security.private-new-files")!));
    }
}
