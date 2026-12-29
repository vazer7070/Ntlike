using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Tests.Linux.Install.LinuxAnswerTexts;

namespace Ntlike.Core.Tests.Linux.Install;

public sealed class LinuxInstallModuleTests
{
    /// <summary>Anaconda et YaST mettent le chargeur sur chaque disque du RAID, même quand le preset en désigne un.</summary>
    [Theory]
    [InlineData("alma", "/dev/sdb", LinuxFirmware.Automatic, false)]
    [InlineData("alma", "sda", LinuxFirmware.Uefi, false)]
    [InlineData("alma", "/dev/sdc", LinuxFirmware.Automatic, true)]
    [InlineData("leap15", "/dev/sda", LinuxFirmware.Bios, false)]
    [InlineData("leap16", "/dev/sda", LinuxFirmware.Uefi, true)]
    [InlineData("debian", "/dev/sda", LinuxFirmware.Automatic, true)]
    [InlineData("debian", "/dev/sda", LinuxFirmware.Uefi, false)]
    [InlineData("arch", "/dev/sda", LinuxFirmware.Bios, true)]
    public void Loader_on_one_disk_of_a_raid_is_said_only_when_true(string name, string place, LinuxFirmware firmware, bool isWarned)
    {
        var image = name switch
        {
            "alma" => LinuxSamples.AlmaLinux(), "leap15" => LinuxSamples.Leap15(), "leap16" => LinuxSamples.Leap16(), "debian" => LinuxSamples.DebianInstaller(), _ => LinuxSamples.Arch(),
        };
        var preset = new Preset { System = PresetSystem.Linux };
        var install = preset.Linux.Install;
        (install.Enabled, install.Raid, install.Disk, install.Bootloader, install.Firmware) = (true, LinuxRaid.Raid1, "/dev/sda", place, firmware);
        install.MoreDisks.Add("/dev/sdb");
        Assert.Equal(isWarned, PresetValidator.Validate(preset, new PresetValidationContext { LinuxImage = image }).Any(i => i.Code == "NTL-LINS-127"));
    }

    [Fact]
    public void Disk_secrets_never_reach_a_command()
    {
        var steps = LinuxPlans.Steps(new LinuxInstallModule(), o =>
        {
            o.Install.Enabled = true;
            o.Install.DiskPassphrase = Plain("phrase");
            o.Install.RecoveryPassphrase = Plain("secours");
            o.Install.Tpm = true;
            o.Install.RemovableBootloader = true;
        });
        Assert.Equal(["disk-recovery", "boot-removable", "disk-tpm"], steps.OrderBy(s => s.Moment).ThenBy(s => s.Stage).Select(s => s.Name));
        Assert.All(steps, s => Assert.DoesNotContain("phrase", s.Body + string.Join(' ', s.Lines), StringComparison.Ordinal));
        Assert.Equal("secours", steps.Single(s => s.Name == "disk-recovery").Secrets["RECOVERY"]);
    }

    /// <summary>Le grub-install d'Ubuntu n'a pas l'option que l'installeur Debian lui passerait.</summary>
    [Fact]
    public void Removable_bootloader_is_a_step_for_the_debian_installer_too()
    {
        var steps = LinuxPlans.Steps(new LinuxInstallModule(), o => { o.Install.Enabled = true; o.Install.RemovableBootloader = true; }, LinuxSamples.UbuntuLegacy());
        Assert.Contains(steps, s => s.Name == "boot-removable");
        Assert.Contains("grub-installer/force-efi-extra-removable boolean false\n", Of(LinuxSamples.UbuntuLegacy(), o => o.Install.RemovableBootloader = true));
    }

    /// <summary>Sans miroir, l'installeur Debian ne laisse que son support : le poste reçoit les dépôts de sa distribution.</summary>
    [Fact]
    public void Installed_computer_has_the_repositories_of_its_distribution()
    {
        static LinuxStep Step(LinuxImageInfo image) => LinuxPlans.Steps(new LinuxInstallModule(), o =>
        {
            o.Install.Enabled = true;
            o.Repositories.Suites.AddRange(["backports", "updates"]);
            o.Repositories.Components.Add("contrib");
        }, image).Single(s => s.Name == "installed-repositories");

        Assert.Equal(
            [
                "http://archive.ubuntu.com/ubuntu focal main restricted universe multiverse contrib",
                "http://archive.ubuntu.com/ubuntu focal-updates main restricted universe multiverse contrib",
                "http://security.ubuntu.com/ubuntu focal-security main restricted universe multiverse contrib",
                "http://archive.ubuntu.com/ubuntu focal-backports main restricted universe multiverse contrib",
            ],
            Step(LinuxSamples.UbuntuLegacy()).Arguments);
        Assert.Equal("http://deb.debian.org/debian trixie main non-free-firmware contrib", Step(LinuxSamples.DebianInstaller()).Arguments[0]);
        Assert.DoesNotContain(LinuxPlans.Steps(new LinuxInstallModule(), o => o.Install.Enabled = true, LinuxSamples.UbuntuServer()), s => s.Name == "installed-repositories");
    }

    /// <summary>Un volume nouveau est toujours chiffré ; celui que l'on garde, jamais : le chiffrer l'effacerait.</summary>
    [Theory]
    [InlineData(LinuxInstaller.Subiquity, false)]
    [InlineData(LinuxInstaller.Anaconda, false)]
    [InlineData(LinuxInstaller.DebianInstaller, true)]
    [InlineData(LinuxInstaller.Ubiquity, true)]
    public void Encryption_covers_every_new_volume(LinuxInstaller installer, bool inGroup)
    {
        var options = new LinuxInstallOptions { DiskPassphrase = Plain("phrase"), Layout = LinuxDiskLayout.Custom, BootMegabytes = 1000 };
        options.Partitions.AddRange([new() { Mount = "/", Megabytes = 9000 }, new() { Mount = "/srv", Lvm = false }, new() { Mount = "/neuf", Device = "4" }, new() { Mount = "/home", Device = "3", Keep = true }]);
        var volumes = LinuxStorage.Of(options, installer).Volumes;
        Assert.Equal(["/", "/neuf", "/srv"], volumes.Where(v => v.IsEncrypted).Select(v => v.Mount).Order(StringComparer.Ordinal));
        Assert.Equal(inGroup, volumes.Single(v => v.Mount == "/srv").IsLogical);
    }

    /// <summary>Dans chaque format : le volume nouveau hors du groupe est chiffré, celui que l'on garde ne l'est pas.</summary>
    [Fact]
    public void Every_format_encrypts_what_is_out_of_the_group()
    {
        static string Text(LinuxImageInfo image, bool keep) => string.Concat(Content(image, o =>
        {
            Account(o);
            o.Install.DiskPassphrase = Plain("phrase");
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.Add(new() { Mount = "/", Megabytes = 9000, Lvm = false });
            o.Install.Partitions.Add(new() { Mount = "/srv", Megabytes = 7000, Lvm = false, Device = keep ? "5" : null, Keep = keep });
        }).Files.Select(f => f.Content));

        Assert.Matches(@"part /srv .*--size=7000 .*--encrypted", Text(LinuxSamples.AlmaLinux(), false));
        Assert.Matches(@"part /srv --onpart=\S+ --noformat *\n", Text(LinuxSamples.AlmaLinux(), true));
        Assert.Matches(@"ntl_storage_volume 'data' '/srv' '7000' 'ext4' '' '1'", Text(LinuxSamples.Arch(), false));
        foreach (var (image, mark) in new[] { (LinuxSamples.Leap15(), "crypt_key"), (LinuxSamples.Leap16(), "\"luks2\"") })
        {
            Assert.Equal((2, 1), (Text(image, false).Split(mark == "crypt_key" ? "<crypt_key" : mark).Length - 1, Text(image, true).Split(mark == "crypt_key" ? "<crypt_key" : mark).Length - 1));
        }

        Assert.Matches(@"lv_name\{ srv \}", Text(LinuxSamples.DebianInstaller(), false));
        Assert.Matches(@"lv_name\{ srv \}", Text(LinuxSamples.Mint(), false));
    }

    [Fact]
    public void Nothing_is_planned_when_disabled() =>
        Assert.Empty(LinuxPlans.Steps(new LinuxInstallModule(), o => { o.Install.DiskPassphrase = Plain("phrase"); o.Install.Tpm = true; o.Install.RemovableBootloader = true; }));

    /// <summary>Étapes de fin d'installation : dans l'installeur si NTLike écrit les réponses, au premier démarrage sinon.</summary>
    [Theory]
    [InlineData(false, true, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, true, true)]
    public void Install_steps_are_never_lost(bool enabled, bool keepManual, bool inInstaller, bool atFirstBoot)
    {
        var work = Collect(LinuxSamples.UbuntuServer(), o => { Script(o); o.Install.Enabled = enabled; o.Install.KeepManual = keepManual; });
        Assert.Equal(inInstaller, work.Install.Any(s => s.Name.StartsWith("script", StringComparison.Ordinal)));
        var first = work.Targets.SelectMany(t => t.Steps).FirstOrDefault(s => s.Name == "first-boot");
        Assert.Equal(atFirstBoot, first is not null);
    }

    /// <summary>
    /// Chaque installation peut avoir les réponses de NTLike ou celles de l'utilisateur, qui ne lancent pas les étapes : le compte reste hors
    /// de l'image dès qu'un installeur le crée, et ce que le fichier de l'utilisateur ne fait pas se fait au premier démarrage.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Each_installation_may_have_the_answers_of_the_user(bool main, bool profile)
    {
        void Change(LinuxOptions o)
        {
            Account(o);
            Script(o);
            o.Identity.HostName = "poste";
            o.Install.Enabled = true;
            o.Install.KeepManual = false;
            o.Install.AnswerFile = main ? "/preset/a.yaml" : null;
            o.Install.Profiles.Add(new() { Name = "Salle", AnswerFile = profile ? "/preset/b.yaml" : null });
        }

        const string Useradd = "ntl_identity_account 'paul'";
        var work = Collect(LinuxSamples.UbuntuServer(), Change);
        var image = work.Targets[0].Steps;
        var first = image.SingleOrDefault(s => s.Name == "first-boot")?.Body ?? string.Empty;
        Assert.Equal(main && profile, image.Any(s => s.Name == "accounts" && s.Body.Contains(Useradd, StringComparison.Ordinal)));
        Assert.Equal(!main || !profile, work.Install.Any(s => s.Body.Contains(Useradd, StringComparison.Ordinal)));
        Assert.Equal(main || profile, first.Contains("script-01.sh", StringComparison.Ordinal));
        Assert.Equal(main != profile, first.Contains(Useradd.Replace("'", "'\\''", StringComparison.Ordinal), StringComparison.Ordinal));

        // Compte, nom et script : une installation automatique a pu les faire.
        Assert.Equal(main != profile ? 3 : 0, first.Split('\n').Count(l => l.StartsWith("    step ", StringComparison.Ordinal) && l.Split(' ').Contains("installed")));

        // Sans système racine, l'installeur lance toujours les étapes du support.
        work = Collect(LinuxSamples.UbuntuLegacy(), Change);
        Assert.Contains(work.Targets[0].Steps, s => s.Body.Contains(Useradd, StringComparison.Ordinal));
        Assert.Contains(work.Install, s => s.Name == "script-01");
        Assert.DoesNotContain(work.Targets[0].Steps, s => s.Name == "first-boot");
    }

    [Fact]
    public void Installers_without_root_always_run_the_steps()
    {
        var work = Collect(LinuxSamples.UbuntuLegacy(), Script);
        Assert.Contains(work.Install, s => s.Name.StartsWith("script", StringComparison.Ordinal));
        Assert.DoesNotContain(work.Targets[0].Steps, s => s.Name == "first-boot");
    }

    [Fact]
    public void Debian_installer_media_is_rebuilt()
    {
        var plan = Plan(LinuxSamples.UbuntuLegacy(), o =>
        {
            Account(o);
            o.Install.Enabled = true;
            o.Install.RemoveFromMedia.Add("samba*");
            o.Packages.Install.Add("jq");
            o.Files.Write.Add(new() { Path = "/etc/motd", Content = "x\n" });
        });
        Assert.Equal(["linux-open", "linux-media", "linux-initrd", "linux-pool", "linux-iso", "linux-check", "linux-close"], plan.Steps.Select(s => s.Id.Split(':')[1]));
        var scripts = plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().Select(a => a.Script).ToList();
        Assert.Contains(" '/install/initrd.gz'", scripts[1].Body);
        Assert.Contains("ntl_initrd_answers", scripts[1].Body);
        Assert.Contains("'source' 'http://archive.ubuntu.com/ubuntu focal main restricted universe multiverse'", scripts[2].Body);
        Assert.Contains("'package' 'jq' 'remove' 'samba*'", scripts[2].Body);
        Assert.Contains("ntl_write '/ntlike/install.sh' 0755", scripts[0].Body);
        Assert.Contains("ntl_write '/ntlike/auto.cfg' 0644 \"$FILE_", scripts[0].Body);
    }

    /// <summary>Les réponses appellent ce lanceur « s'il est sur le support » : son absence ferait perdre les étapes sans un mot.</summary>
    [Fact]
    public void Live_media_carries_the_launcher_that_the_answers_call()
    {
        foreach (var image in new[] { LinuxSamples.UbuntuServer(), LinuxSamples.UbuntuDesktop() })
        {
            var plan = Plan(image, o =>
            {
                Account(o);
                o.Install.Enabled = true;
                Script(o);
            });
            var scripts = plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().Select(a => a.Script.Body).ToList();
            Assert.Contains(scripts, b => b.Contains("ntl_write '/ntlike/install.sh' 0755", StringComparison.Ordinal) && b.Contains("ntl_write '/ntlike/run.sh'", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Packages_only_removed_from_the_media_leave_before_the_iso()
    {
        var plan = Plan(LinuxSamples.UbuntuLegacy(), o => o.Install.RemoveFromMedia.Add("samba*"));

        Assert.Equal(["linux-open", "linux-pool", "linux-iso", "linux-check", "linux-close"], plan.Steps.Select(s => s.Id.Split(':')[1]));
    }

    /// <summary>Un support qui porte ses paquets en prend aussi sur le réseau quand c'est demandé.</summary>
    [Fact]
    public void Network_packages_join_those_of_the_media()
    {
        static void Change(LinuxOptions o) { Account(o); o.Install.Offline = false; }
        var alma = Of(LinuxSamples.AlmaLinux(), Change);
        Assert.Contains("repo --name=ntlike-baseos --mirrorlist=https://mirrors.almalinux.org/mirrorlist/10/baseos\n", alma, StringComparison.Ordinal);
        Assert.Contains("https://download.opensuse.org/update/leap/15.6/sle/", Of(LinuxSamples.Leap15(), Change), StringComparison.Ordinal);
        Assert.Contains(Content(LinuxSamples.Leap16(), Change).Entries.SelectMany(e => e.Parameters), p => p.StartsWith("inst.install_url=https://download.opensuse.org/distribution/leap/16.1/", StringComparison.Ordinal));
    }

    /// <summary>Un miroir de construction n'est ni dans les réponses, ni au démarrage, ni dans une étape faite sur le poste.</summary>
    [Fact]
    public void Build_mirror_never_reaches_the_computer()
    {
        Assert.All(EveryImage(), image =>
        {
            void Change(LinuxOptions o)
            {
                Account(o);
                o.Install.Enabled = true;
                o.Install.Updates = true;
                o.Install.Offline = false;
                o.Repositories.Mirror = "http://miroir.lan/depot/";
                o.Repositories.SecurityMirror = "http://miroir.lan/securite";
                o.Repositories.MirrorBuildOnly = true;
            }

            var work = Collect(image, Change);
            var steps = work.Install.Concat(work.Targets.SelectMany(t => t.Steps).Where(s => !image.HasRoot || s.Name == "first-boot"));
            var texts = work.Content.Files.Select(f => f.Content).Concat(work.Content.Entries.SelectMany(e => e.Parameters)).Concat(steps.SelectMany(s => s.Arguments.Append(s.Body)));
            Assert.All(texts, t => Assert.DoesNotContain("miroir.lan", t ?? string.Empty, StringComparison.Ordinal));
        });
        var options = new LinuxOptions();
        options.Repositories.Mirror = "http://miroir.lan/ubuntu";
        options.Repositories.MirrorBuildOnly = true;
        Assert.StartsWith("http://miroir.lan/ubuntu focal", LinuxInstallSources.Of(LinuxSamples.UbuntuLegacy(), options)[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Untouched_pool_is_left_alone()
    {
        var plan = Plan(LinuxSamples.UbuntuLegacy(), o => o.Files.Write.Add(new() { Path = "/etc/motd", Content = "x\n" }));
        Assert.DoesNotContain(plan.Steps, s => s.Id.Contains("linux-pool", StringComparison.Ordinal));
        Assert.Contains(plan.Steps, s => s.Id.Contains("linux-initrd", StringComparison.Ordinal));
        plan = Plan(LinuxSamples.UbuntuLegacy(), o => { o.Packages.Install.Add("jq"); o.Media.EmbedPackages = false; });
        Assert.DoesNotContain(plan.Steps, s => s.Id.Contains("linux-pool", StringComparison.Ordinal));
    }

    [Fact]
    public void Own_mirror_serves_every_suite_of_ubuntu()
    {
        var options = new LinuxOptions();
        options.Install.Mirror = "http://miroir/ubuntu/";
        Assert.All(LinuxInstallSources.Of(LinuxSamples.UbuntuLegacy(), options), l => Assert.StartsWith("http://miroir/ubuntu focal", l, StringComparison.Ordinal));
        Assert.StartsWith("http://security.debian.org/debian-security ", LinuxInstallSources.Of(LinuxSamples.DebianInstaller(), options)[2], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/sortie/demande.iso", "/sortie/preset.iso", "/sortie/demande.iso")]
    [InlineData(null, "/sortie/preset", "/sortie/preset.iso")]
    [InlineData(null, "/sortie/", "/sortie/Essai d'été.iso")]
    [InlineData(null, @"D:\Sorties\", @"D:\Sorties\Essai d'été.iso")]
    [InlineData(null, null, @"\travail\Output\Essai d'été.iso")]
    public void The_iso_takes_the_path_asked_or_the_name_of_the_preset(string? asked, string? path, string expected)
    {
        var preset = new Preset { Name = "Essai d'été", System = PresetSystem.Linux };
        preset.Linux.Output.Iso.Path = path;
        var plan = new PlanBuilder().Build(preset, new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = LinuxSamples.UbuntuLegacy(), IsoOutputPath = asked });
        var iso = plan.Steps.Single(s => s.Id.Contains("linux-iso", StringComparison.Ordinal)).Actions.OfType<LinuxScriptAction>().Single().Script;
        Assert.Equal(expected, iso.HostPaths["OUTPUT"]);
    }

    private static void Script(LinuxOptions options) => options.Scripts.Items.Add(new() { Name = "fin", Moment = LinuxScriptMoment.Install, Content = "echo fin" });

    private static BuildPlan Plan(LinuxImageInfo image, Action<LinuxOptions> change)
    {
        var plan = LinuxStepTrial.Plan(change, image);
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        return plan;
    }

    private static LinuxWork Collect(LinuxImageInfo image, Action<LinuxOptions> change)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        change(preset.Linux);
        var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image };
        var common = new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), new SecretResolver(), new DefaultToolLocator(), new NoPlanInputs());
        return LinuxPlanBuilder.Collect(new LinuxPlanContext(common, image), LinuxModules.All);
    }
}
