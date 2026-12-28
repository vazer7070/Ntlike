using System.Text.RegularExpressions;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Images.Disks;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Output;

/// <summary>Disques, archives, distributions WSL et contenu d'ISO : étapes, partitions, noms des fichiers.</summary>
public sealed class LinuxOutputPlanTests
{
    [Fact]
    public void Several_results_share_the_open_system_next_to_the_iso()
    {
        var plan = Plan(LinuxSamples.UbuntuServer(), l =>
        {
            Accounts(l);
            l.Output.Variants.Add("ubuntu-server");
            (l.Output.Disk.Enabled, l.Output.Disk.Format, l.Output.Disk.MoreFormats) = (true, LinuxDiskFormat.Vhdx, [LinuxDiskFormat.Qcow2, LinuxDiskFormat.Vhdx]);
            (l.Output.Archive.Enabled, l.Output.Archive.MoreFormats) = (true, [LinuxArchiveFormat.Wsl]);
        });

        var names = Names(plan).ToList();
        var mount = names.LastIndexOf("linux-mount");
        Assert.Equal(
            ["linux-output-disk", "linux-output-boot", "linux-output-convert", "linux-output-convert", "linux-output-archive", "linux-output-save", "linux-output-wsl", "linux-output-save"],
            names.Where(n => n.StartsWith("linux-output-", StringComparison.Ordinal)));
        Assert.InRange(names.IndexOf("linux-output-disk"), mount, names.LastIndexOf("linux-pack"));
        Assert.Contains("linux-iso", names);

        var disk = Script(plan, "linux-output-disk");
        Assert.Contains("ntl_disk_make disk '' '' grow=1 <<<'bios|1||||\nesp|512|vfat|/boot/efi|", disk.Body);
        Assert.Contains("\npart||ext4|/|", disk.Body);
        Assert.Equal("ntl_disk_close disk", Script(plan, "linux-output-boot").Body.Trim());
        var saves = Scripts(plan, "linux-output-convert").ToList();
        Assert.EndsWith("Essai.vhdx", saves[0].HostPaths["OUTPUT"]);
        Assert.EndsWith("Essai.qcow2", saves[1].HostPaths["OUTPUT"]);
        Assert.DoesNotContain("rm -f", saves[0].Body);
        Assert.Contains("rm -f -- \"$NTL_SESSION/disks/disk/disk.raw\"", saves[1].Body);
        Assert.Contains("ntl_wsl_system '' '' '1' '' ''", Script(plan, "linux-output-wsl").Body.Replace("'\\''", "'", StringComparison.Ordinal));
        Assert.Contains("ntl_archive_save wsl wsl \"$OUTPUT\" \"$SOURCE\"", Scripts(plan, "linux-output-save").Last().Body);
        Assert.DoesNotContain(plan.Issues, i => i.Severity >= IssueSeverity.Warning && i.Code != "NTL-PRESET-024");
    }

    /// <summary>Le système d'une image live n'a que les modules de son noyau : le fichier est sur le support.</summary>
    [Fact]
    public void The_disk_of_a_live_image_takes_the_kernel_of_the_medium()
    {
        var script = Script(Plan(LinuxSamples.UbuntuServer(), l => l.Output.Disk.Enabled = true), "linux-output-disk");

        Assert.Matches("\nntl_disk_live_kernel disk \"\\$SOURCE\" '/?casper/[^']+'\nntl_disk_prepare disk", script.Body);
        Assert.Equal("/images/x.iso", script.HostPaths["SOURCE"]);
    }

    [Fact]
    public void Each_system_has_its_own_files()
    {
        var plan = Plan(LinuxSamples.UbuntuServer(), l =>
        {
            Accounts(l);
            l.Output.Iso.Enabled = false;
            (l.Output.Disk.Enabled, l.Output.Disk.Path) = (true, @"D:\Images\poste.qcow2");
            l.Output.Archive.Enabled = true;
        });

        Assert.Equal([@"D:\Images\poste-ubuntu-server-minimal.qcow2", @"D:\Images\poste-ubuntu-server.qcow2"], Scripts(plan, "linux-output-convert").Select(s => s.HostPaths["OUTPUT"]).OrderByDescending(p => p.Length));
        Assert.All(Scripts(plan, "linux-output-save"), s => Assert.EndsWith(".tar.gz", s.HostPaths["OUTPUT"]));
        Assert.DoesNotContain("linux-iso", Names(plan));
    }

    [Fact]
    public void Partitions_of_the_installation_are_followed_and_their_secrets_stay_secret()
    {
        var plan = Plan(LinuxSamples.UbuntuServer(), l =>
        {
            Accounts(l);
            l.Output.Variants.Add("ubuntu-server");
            l.Output.Generalize = false;
            (l.Output.Disk.Enabled, l.Output.Disk.Partitions, l.Output.Disk.Boot, l.Output.Disk.Gigabytes) = (true, LinuxDiskPartitions.Install, LinuxDiskBoot.Uefi, 40);
            l.Install.Layout = LinuxDiskLayout.Custom;
            l.Install.VolumeGroup = "postes";
            l.Install.DiskPassphrase = SecretValue.FromPlain("phrase-secrete");
            l.Install.RecoveryPassphrase = SecretValue.FromPlain("phrase-secours");
            l.Install.Partitions.AddRange([new() { Mount = "/", Megabytes = 20000 }, new() { Mount = "/srv", FileSystem = "xfs", Options = "noatime,nodev" }, new() { Mount = "swap", FileSystem = "swap", Megabytes = 2048 }, new() { Mount = "/home", Megabytes = 5000, Lvm = false }, new() { Mount = "/data", Megabytes = 1000, Keep = true, Device = "/dev/sda5" }]);
        });

        var disk = Script(plan, "linux-output-disk").Body;
        Assert.Contains("ntl_disk_make disk '' 40960 vg=postes crypt=1 grow=1", disk);

        // Hors du groupe, une partition serait en clair.
        Assert.Contains("lv|5000|ext4|/home|", disk);
        Assert.Contains("lv|1000|ext4|/data|", disk);
        Assert.Equal(2, Regex.Count(disk, @"(?<![a-z])(esp|part)\|"));
        Assert.DoesNotContain("bios|", disk);
        Assert.Contains("part|1024|ext4|/boot|", disk);
        Assert.Contains("lv|20000|ext4|/|", disk);
        Assert.Contains("lv||xfs|/srv|noatime,nodev|", disk);
        Assert.Equal("ntl_disk_close disk keep", Script(plan, "linux-output-boot").Body.Trim());
        var encrypt = Script(plan, "linux-output-encrypt");
        Assert.Equal("ntl_disk_encrypt disk \"$PASSPHRASE\" \"$RECOVERY\"", encrypt.Body.Trim());
        Assert.Equal(["phrase-secrete", "phrase-secours"], encrypt.Secrets.Values);
        Assert.DoesNotContain("phrase-sec", PlanTextRenderer.Render(plan));
    }

    [Theory]
    [InlineData(LinuxLayerFormat.Archive, "wsl", @"D:\ubuntu.wsl", "wsl", ".wsl")]
    [InlineData(LinuxLayerFormat.Archive, null, @"D:\racine.tar.xz", "tarxz", ".tar.xz")]
    [InlineData(LinuxLayerFormat.Archive, null, @"D:\racine.tar.zst", "tarzst", ".tar.zst")]
    [InlineData(LinuxLayerFormat.SquashFs, null, @"D:\racine.squashfs", "squashfs", ".squashfs")]
    [InlineData(LinuxLayerFormat.Directory, null, @"D:\racine", "folder", ".rootfs")]
    public void A_root_opened_alone_keeps_its_format(LinuxLayerFormat format, string? edition, string source, string word, string extension)
    {
        var plan = Plan(new LinuxImageInfo { Kind = LinuxImageKind.RootFileSystem, Family = LinuxFamily.Debian, Edition = edition, Layers = [new("racine", 0, 1000) { Format = format, Path = string.Empty }] }, l => l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" }), source);

        var names = Names(plan).ToList();
        Assert.Equal(format == LinuxLayerFormat.Archive, names.Contains("linux-convert"));
        Assert.True(names.IndexOf("files") < names.IndexOf("linux-output-save"));
        var save = Script(plan, "linux-output-save");
        Assert.Contains($" {word} \"$OUTPUT\" \"$SOURCE\"", save.Body);
        Assert.EndsWith("Essai" + extension, save.HostPaths["OUTPUT"]);
        Assert.Contains("mksquashfs", plan.Steps[0].Actions.OfType<OpenLinuxSessionAction>().Single().Tools);
    }

    [Fact]
    public void A_disk_is_changed_in_a_copy_that_keeps_its_partitions_and_its_format()
    {
        var plan = Plan(Disk(DiskFormat.Vmdk), l =>
        {
            Accounts(l);
            l.Image.Passphrase = SecretValue.FromPlain("ouvre-toi");
            l.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour" });
        });

        Assert.Equal(["linux-open", "linux-mount", "files", "linux-pack", "linux-output-convert", "linux-close"], Names(plan).Where(n => n.StartsWith("linux-", StringComparison.Ordinal) || n == "files"));
        var mount = Script(plan, "linux-mount");
        Assert.Equal("ntl_image_open \"$SOURCE\" '' \"$PASSPHRASE\"", mount.Body.Trim());
        Assert.Equal(["ouvre-toi"], mount.Secrets.Values);
        Assert.Equal("ntl_image_close", Script(plan, "linux-pack").Body.Trim());
        var save = Script(plan, "linux-output-convert");
        Assert.Contains("disks/image/disk.raw\" vmdk", save.Body);
        Assert.EndsWith("Essai.vmdk", save.HostPaths["OUTPUT"]);
        Assert.DoesNotContain("ouvre-toi", PlanTextRenderer.Render(plan));
    }

    [Fact]
    public void A_disk_grows_changes_its_format_or_is_made_again()
    {
        var grown = Plan(Disk(DiskFormat.Qcow2), l =>
        {
            Accounts(l);
            (l.Output.Disk.Enabled, l.Output.Disk.Format, l.Output.Disk.Gigabytes) = (true, LinuxDiskFormat.Vhdx, 30);
        });
        Assert.Contains("ntl_image_open \"$SOURCE\" 30720", Script(grown, "linux-mount").Body);
        Assert.Contains("disks/image/disk.raw\" vhdx", Script(grown, "linux-output-convert").Body);

        var made = Plan(Disk(DiskFormat.Qcow2), l =>
        {
            Accounts(l);
            (l.Output.Disk.Enabled, l.Output.Disk.Rebuild) = (true, true);
        });
        Assert.Contains("linux-output-disk", Names(made));
        Assert.Contains("ntl_image_close\nrm -f", Script(made, "linux-pack").Body);

        var archive = Plan(Disk(DiskFormat.Qcow2), l => l.Output.Archive.Enabled = true);
        Assert.DoesNotContain("linux-output-convert", Names(archive));
        Assert.Contains("linux-output-save", Names(archive));
    }

    [Fact]
    public void The_content_of_the_iso_is_delivered_with_or_without_it()
    {
        var both = Plan(LinuxSamples.UbuntuServer(), l => l.Output.Content.Enabled = true);
        var script = Script(both, "linux-check");
        Assert.Contains("ntl_content_save \"$OUTPUT\" folder \"$OUTPUT_CONTENT\" 0", script.Body);
        Assert.EndsWith("Essai-contenu", script.HostPaths["OUTPUT_CONTENT"]);

        var alone = Plan(LinuxSamples.UbuntuServer(), l =>
        {
            l.Output.Iso.Enabled = false;
            l.Output.Content = new() { Enabled = true, Format = LinuxContentFormat.TarZst, NetworkOnly = true, SplitMegabytes = 4000 };
        });
        script = Script(alone, "linux-check");
        Assert.Contains("ntl_content_save \"$NTL_SESSION/content.iso\" tarzst \"$OUTPUT_CONTENT\" 4000 '.disk'", script.Body);
        Assert.Contains("'casper'", script.Body);
        Assert.False(script.HostPaths.ContainsKey("OUTPUT"));
        Assert.EndsWith("Essai-contenu.tar.zst", script.HostPaths["OUTPUT_CONTENT"]);

        var installer = Plan(LinuxSamples.DebianInstaller(), l => l.Output.Content.Enabled = true);
        Assert.Contains("ntl_content_save", Script(installer, "linux-check").Body);
    }

    [Theory]
    [InlineData(@"D:\server", LinuxDiskFormat.Vhdx, @"D:\server.vhdx")]
    [InlineData(@"D:\server.vhdx", LinuxDiskFormat.Qcow2, @"D:\server.qcow2")]
    [InlineData(@"D:\server.VHDX", LinuxDiskFormat.Vhdx, @"D:\server.VHDX")]
    [InlineData(@"D:\server.img", LinuxDiskFormat.Raw, @"D:\server.img")]
    [InlineData(@"D:\server.img", LinuxDiskFormat.Vdi, @"D:\server.vdi")]
    [InlineData(@"D:\server.vhd", LinuxDiskFormat.VhdFixed, @"D:\server.vhd")]
    [InlineData(@"D:\ubuntu-24.04", LinuxDiskFormat.Qcow2, @"D:\ubuntu-24.04.qcow2")]
    [InlineData(@"D:\dossier\", LinuxDiskFormat.Raw, @"D:\dossier\Essai.raw")]
    public void The_extension_of_a_disk_follows_its_format(string path, LinuxDiskFormat format, string expected)
    {
        var plan = Plan(LinuxSamples.UbuntuServer(), l => (l.Output.Iso.Enabled, l.Output.Disk.Enabled, l.Output.Disk.Path, l.Output.Disk.Format, l.Image.Variants) = (false, true, path, format, ["ubuntu-server"]));
        Assert.Equal(expected, Assert.Single(Scripts(plan, "linux-output-convert")).HostPaths["OUTPUT"]);
    }

    [Theory]
    [InlineData(@"D:\ubuntu.tar.gz", LinuxArchiveFormat.Wsl, @"D:\ubuntu.wsl")]
    [InlineData(@"D:\ubuntu.tgz", LinuxArchiveFormat.TarGz, @"D:\ubuntu.tgz")]
    [InlineData(@"D:\ubuntu.txz", LinuxArchiveFormat.TarXz, @"D:\ubuntu.txz")]
    [InlineData(@"D:\ubuntu.sfs", LinuxArchiveFormat.SquashFs, @"D:\ubuntu.sfs")]
    [InlineData(@"D:\ubuntu.tar", LinuxArchiveFormat.TarZst, @"D:\ubuntu.tar.zst")]
    [InlineData(@"D:\racine", LinuxArchiveFormat.Folder, @"D:\racine")]
    public void The_extension_of_an_archive_follows_its_format(string path, LinuxArchiveFormat format, string expected)
    {
        var plan = Plan(LinuxSamples.UbuntuServer(), l => (l.Output.Iso.Enabled, l.Output.Archive.Enabled, l.Output.Archive.Path, l.Output.Archive.Format, l.Image.Variants) = (false, true, path, format, ["ubuntu-server"]));
        Assert.Equal(expected, Assert.Single(Scripts(plan, "linux-output-save")).HostPaths["OUTPUT"]);
    }

    [Theory]
    [InlineData(@"D:\contenu", LinuxContentFormat.Folder, @"D:\contenu")]
    [InlineData(@"D:\contenu-24.04", LinuxContentFormat.Folder, @"D:\contenu-24.04")]
    [InlineData(@"D:\contenu-24.04", LinuxContentFormat.Zip, @"D:\contenu-24.04.zip")]
    [InlineData(@"D:\contenu.zip", LinuxContentFormat.TarZst, @"D:\contenu.tar.zst")]
    [InlineData(@"D:\contenu.tgz", LinuxContentFormat.TarGz, @"D:\contenu.tgz")]
    public void The_extension_of_the_content_follows_its_format(string path, LinuxContentFormat format, string expected)
    {
        var plan = Plan(LinuxSamples.UbuntuServer(), l => (l.Output.Iso.Path, l.Output.Content.Enabled, l.Output.Content.Path, l.Output.Content.Format) = (@"D:\ubuntu-24.04", true, path, format));
        var paths = Script(plan, "linux-check").HostPaths;
        Assert.Equal(expected, paths["OUTPUT_CONTENT"]);
        Assert.Contains(@"D:\ubuntu-24.04.iso", paths.Values);
    }

    [Fact]
    public void Paths_and_names_are_quoted()
    {
        const string Name = "a'b$(touch /tmp/x)";
        var plan = Plan(LinuxSamples.UbuntuServer(), l =>
        {
            l.Output.Variants.Add("ubuntu-server");
            (l.Output.Archive.Enabled, l.Output.Archive.Format) = (true, LinuxArchiveFormat.Wsl);
            (l.Output.Archive.Wsl.Name, l.Output.Archive.Wsl.User) = (Name, Name);
        });

        if (LinuxStepTrial.IsAvailable)
        {
            var command = Script(plan, "linux-output-wsl").Body.Split("<<<", 2)[1];
            var text = LinuxStepTrial.Bash($"ntl_wsl_system() {{ printf '%s|' \"$@\"; }}\neval {command}").Text;
            Assert.StartsWith($"{Name}|{Name}|1|", text);
        }
    }

    /// <summary>Le 10_linux de GRUB rend un menu sans noyau quand la racine est /dev/loop0 à loop9.</summary>
    [Fact]
    public void Root_never_has_a_short_loop_name()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        const string Tools = """
            n=$(mktemp)
            losetup() { if [ "$1" = -d ]; then printf 'rendues : %s\n' "${*:2}"; return 0; fi; echo x >>"$n"; printf '/dev/loop%s\n' $((7 + $(wc -l <"$n"))); }
            """;
        // Par un fichier : les fonctions dépassent la longueur d'un argument.
        var file = Path.GetTempFileName();
        File.WriteAllText(file, $"{LinuxShell.Host()}\n{Tools}\nntl_loop disque 0 512; echo \"$NTL_LOOP\"; rm -f \"$n\"\n");
        var text = LinuxStepTrial.Bash($"bash '{file}'").Text;
        File.Delete(file);
        Assert.Equal("rendues : /dev/loop8 /dev/loop9\n/dev/loop10\n", text);
    }

    private static void Accounts(LinuxOptions linux) => linux.Identity.Accounts.Add(new() { Name = "marie", Password = SecretValue.FromPlain("essai") });

    private static LinuxImageInfo Disk(DiskFormat format) => new()
    {
        Kind = LinuxImageKind.Disk,
        Family = LinuxFamily.Debian,
        Disk = new LinuxDiskInfo(format, 4L << 30) { Partitions = [new DiskPartition(1, 1 << 20, 3L << 30)] },
    };

    /// <summary>« --iso » avec une source qui ne peut pas en donner : une erreur, comme pour Windows.</summary>
    [Theory]
    [InlineData(LinuxImageKind.RootFileSystem, true)]
    [InlineData(LinuxImageKind.Disk, true)]
    [InlineData(LinuxImageKind.Casper, false)]
    public void An_iso_asked_for_this_build_needs_a_media(LinuxImageKind kind, bool isRefused)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Output.Iso.Enabled = false;
        var plan = new PlanBuilder().Build(preset, new BuildRequest
        {
            SourcePath = "/images/source",
            WorkspaceRoot = "/travail",
            IsoOutputPath = "/srv/x.iso",
            LinuxImage = new LinuxImageInfo { Kind = kind, Family = LinuxFamily.Debian, Layers = [new LinuxLayer("minimal", 2048, 4096)] },
        });

        var issue = plan.Issues.SingleOrDefault(i => i.Code == "NTL-ISO-001");
        Assert.Equal(isRefused ? "Pas d'ISO possible : source n'est pas un support complet." : null, issue?.Message);
        Assert.Equal(isRefused, plan.HasErrors);
        if (!isRefused)
        {
            Assert.Equal("/srv/x.iso", Script(plan, "linux-iso").HostPaths["OUTPUT"]);
        }
    }

    /// <summary>Un chemin relatif part du dossier du preset, jamais de la racine ; une adresse et un paquet restent ce qu'ils sont.</summary>
    [Theory]
    [InlineData("/home/marie/presets", @"\home\marie\presets\")]
    [InlineData(@"D:\Presets", @"D:\Presets\")]
    [InlineData(null, @"\travail\")]
    public void A_relative_path_starts_from_the_folder_of_the_preset(string? directory, string expected)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Files.Copy.Add(new() { Source = "sous/a.txt", Path = "/etc/a.txt" });
        preset.Linux.Repositories.Add.Add(new() { Name = "outil", Url = "https://exemple.org/deb", Key = "cles/outil.asc", Fingerprint = new string('A', 40) });
        preset.Linux.Media.Packages.AddRange(["paquets/outil.deb", "htop"]);
        (preset.Linux.Output.Archive.Enabled, preset.Linux.Output.Archive.Path) = (true, "../out/x");
        preset.Linux.Output.Iso.Path = "sortie/";
        var plan = new PlanBuilder().Build(preset, new BuildRequest
        {
            SourcePath = "/images/x.iso",
            WorkspaceRoot = "/travail",
            PresetDirectory = directory,
            LinuxImage = LinuxSamples.UbuntuServer(),
            BuildsOnWindows = directory?.StartsWith('D') ?? false,
        });

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        var paths = plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().SelectMany(a => a.Script.HostPaths.Values.Concat(a.Script.Inputs.Select(i => i.HostPath))).ToList();
        foreach (var path in new[] { @"sous\a.txt", @"cles\outil.asc", @"paquets\outil.deb", @"..\out\x-ubuntu-server.tar.gz", @"sortie\Essai.iso" })
        {
            Assert.Contains(expected + path, paths);
        }

        Assert.All(paths, p => Assert.True(WinPath.IsRooted(p), p));
    }

    [Theory]
    [InlineData(@"D:\out\x", false, true)]
    [InlineData(@"\\srv\images\x", false, true)]
    [InlineData("/srv/x", false, false)]
    [InlineData(@"D:\out\x", true, false)]
    [InlineData(@"D:\out\x", null, false)]
    public void A_path_of_windows_is_refused_for_a_result_elsewhere(string path, bool? isWindows, bool isRefused)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        (preset.Linux.Output.Archive.Enabled, preset.Linux.Output.Archive.Path) = (true, path);
        var plan = new PlanBuilder().Build(preset, new BuildRequest
        {
            SourcePath = "/images/racine.tar.gz", WorkspaceRoot = "/travail", BuildsOnWindows = isWindows,
            LinuxImage = new LinuxImageInfo { Kind = LinuxImageKind.RootFileSystem, Family = LinuxFamily.Debian, Layers = [new LinuxLayer("racine", 2048, 4096)] },
        });

        var issue = plan.Issues.SingleOrDefault(i => i.Code == "NTL-LIN-003");
        Assert.Equal(isRefused ? $"Chemin de Windows, impossible sur cet ordinateur : {path}.tar.gz" : null, issue?.Message);
        Assert.Equal(isRefused ? "linux.output.archive.path" : null, issue?.Path);
    }

    private static BuildPlan Plan(LinuxImageInfo image, Action<LinuxOptions> change, string source = "/images/x.iso")
    {
        var plan = LinuxStepTrial.Plan(change, image, source);
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        return plan;
    }

    private static string Name(PlanStep step) => step.Id.Split(':')[1];

    private static IEnumerable<string> Names(BuildPlan plan) => plan.Steps.Select(Name);

    private static IEnumerable<LinuxScript> Scripts(BuildPlan plan, string name) => plan.Steps.Where(s => Name(s) == name).SelectMany(s => s.Actions).OfType<LinuxScriptAction>().Select(a => a.Script);

    private static LinuxScript Script(BuildPlan plan, string name) => Scripts(plan, name).First();
}
