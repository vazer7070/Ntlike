using System.Diagnostics;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Install;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Tests.Linux.Install.LinuxAnswerTexts;

namespace Ntlike.Core.Tests.Linux.Install;

public sealed class PreseedWriterTests
{
    [Fact]
    public void Unattended_installation_answers_every_question()
    {
        var text = Of(LinuxSamples.UbuntuLegacy(), o =>
        {
            Account(o);
            o.Identity.HostName = "poste";
            o.Identity.Language = "fr_FR.UTF-8";
            o.Identity.KeyboardLayout = "fr";
        });
        Assert.Contains("d-i debconf/priority select critical\n", text);
        Assert.Contains("d-i debian-installer/locale select fr_FR.UTF-8\n", text);
        Assert.Contains("d-i netcfg/hostname string poste\n", text);
        Assert.Contains("d-i netcfg/no_default_route boolean true\n", text);
        Assert.Contains("d-i netcfg/get_nameservers string\n", text);
        Assert.Contains("d-i netcfg/dhcp_options select Do not configure the network at this time\n", text);
        Assert.Contains("d-i passwd/username string paul\n", text);
        Assert.Contains("d-i passwd/user-password-crypted password $6$", text);
        Assert.Contains("d-i partman-auto/method string regular\n", text);
        Assert.Contains("d-i partman/confirm boolean true\n", text);
        Assert.Contains("d-i grub-installer/bootdev string default\n", text);
        Assert.Contains("d-i apt-setup/use_mirror boolean false\n", text);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
    }

    /// <summary>Un serveur de sécurité sans réponse arrête l'installeur, même sans question.</summary>
    [Fact]
    public void Security_server_is_only_asked_with_a_mirror()
    {
        Assert.Contains("d-i apt-setup/services-select-ubuntu multiselect\n", Of(LinuxSamples.UbuntuLegacy(), Account));

        var own = Of(LinuxSamples.UbuntuLegacy(), o => { Account(o); o.Install.Mirror = "http://miroir:8080/ubuntu/"; });
        Assert.Contains("d-i apt-setup/services-select-ubuntu multiselect security\n", own);
        Assert.Contains("d-i apt-setup/backports boolean false\n", own);
        Assert.Contains("d-i apt-setup/security_host string miroir:8080\nd-i apt-setup/security_path string /ubuntu\n", own);

        var debian = Of(LinuxSamples.DebianInstaller(), o => { Account(o); o.Install.Mirror = "http://miroir/debian"; });
        Assert.Contains("d-i apt-setup/services-select multiselect security, updates\n", debian);
        Assert.DoesNotContain("security_host", debian);
    }

    /// <summary>« partman-efi/too_small_efi » et « partman-target/same_label » arrêtent l'installeur, même sans question.</summary>
    [Fact]
    public void Partitions_are_what_partman_accepts()
    {
        var text = Of(LinuxSamples.UbuntuLegacy(), o =>
        {
            Account(o);
            o.Install.EfiMegabytes = 20;
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.Add(new() { Mount = "/", Megabytes = 9000, Label = "poste" });
            o.Install.Partitions.Add(new() { Mount = "/home", Label = "poste" });
        });
        Assert.Contains("37 37 37 fat32", text);
        Assert.Equal(2, text.Split("label{ poste }").Length);
    }

    /// <summary>LVM refuse deux volumes du même nom.</summary>
    [Fact]
    public void Logical_volumes_have_different_names()
    {
        var options = new LinuxInstallOptions { Layout = LinuxDiskLayout.Custom, VolumeGroup = "vg" };
        options.Partitions.Add(new() { Mount = "/", Megabytes = 9000, Name = "a" });
        options.Partitions.Add(new() { Mount = "/home", Megabytes = 9000, Name = "a" });
        options.Partitions.Add(new() { Mount = "/var/log", Megabytes = 900 });
        options.Partitions.Add(new() { Mount = "/var-log", Megabytes = 900 });
        Assert.Equal(["a", "a-2", "var-log", "var-log-2"], LinuxStorage.Of(options).Volumes.Where(v => v.IsLogical).Select(v => v.Name));
    }

    [Theory]
    [InlineData("us", "", "us")]
    [InlineData("fr", "", "fr(latin9)")]
    [InlineData("fr", "latin9", "fr(latin9)")]
    [InlineData("fr", "oss", "fr(latin9)")]
    [InlineData("de", "nodeadkeys", "de")]
    [InlineData("ch", "fr", "ch(fr)")]
    [InlineData("xx", "yy", "xx(yy)")]
    public void Installer_keyboard_is_the_nearest_it_has(string layout, string variant, string expected) => Assert.Equal(expected, PreseedWriter.Keymap(layout, variant));

    /// <summary>ubiquity ouvre une fenêtre pour deux claviers ou une variante absente de sa liste, sauf si la réponse est déjà donnée.</summary>
    [Fact]
    public void Unlisted_keyboard_is_kept_without_a_question()
    {
        void Set(LinuxOptions o) { Account(o); (o.Identity.KeyboardLayout, o.Identity.KeyboardOptions) = ("fr,us", "grp:alt_shift_toggle"); }
        foreach (var text in new[] { Of(LinuxSamples.UbuntuLegacy(), Set), Of(LinuxSamples.Mint(), Set), Of(LinuxSamples.DebianInstaller(), Set) })
        {
            Assert.Contains("keyboard-configuration keyboard-configuration/layoutcode string fr,us\n", text, StringComparison.Ordinal);
            foreach (var question in new[] { "unsupported_layout", "unsupported_config_layout", "unsupported_options", "unsupported_config_options" })
            {
                Assert.Contains($"d-i keyboard-configuration/{question} boolean true\n", text, StringComparison.Ordinal);
                Assert.Contains($"keyboard-configuration keyboard-configuration/{question} boolean true\n", text, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Lvm_recipe_names_volumes_and_group()
    {
        var text = Of(LinuxSamples.DebianInstaller(), o =>
        {
            Account(o);
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.VolumeGroup = "systeme";
            o.Install.DiskPassphrase = Plain("phrase");
            o.Install.Partitions.Add(new() { Mount = "/", Megabytes = 20_000 });
            o.Install.Partitions.Add(new() { Mount = "/var", Name = "variable", Options = "nodev,noatime" });
        });
        Assert.Contains("d-i partman-auto/method string crypto\n", text);
        Assert.Contains("d-i partman-auto-lvm/new_vg_name string systeme\n", text);
        Assert.Contains("20972 20972 20972 ext4 method{ format } format{ } use_filesystem{ } filesystem{ ext4 } mountpoint{ / } $lvmok{ } lv_name{ root } .", text);
        Assert.Contains("mountpoint{ /var } options/nodev{ nodev } options/noatime{ noatime } $lvmok{ } lv_name{ variable } .", text);
        Assert.Contains("d-i partman-crypto/passphrase password phrase\n", text);
        Assert.Contains("d-i apt-setup/use_mirror boolean true\n", text);
    }

    /// <summary>L'installeur seul ne chiffrerait que le premier disque.</summary>
    [Fact]
    public void Every_chosen_disk_is_encrypted()
    {
        var both = Of(LinuxSamples.DebianInstaller(), o => { Account(o); o.Install.DiskPassphrase = Plain("phrase"); o.Install.Disk = "/dev/sda"; o.Install.MoreDisks.Add("/dev/sdb"); });
        Assert.Contains("d-i partman/early_command string " + PreseedStorage.EncryptEveryDisk + "; true\n", both);
        Assert.DoesNotContain("early_command", Of(LinuxSamples.DebianInstaller(), o => { Account(o); o.Install.DiskPassphrase = Plain("phrase"); o.Install.Disk = "/dev/sda"; }));
    }

    [Fact]
    public void Named_disks_need_no_command()
    {
        var text = Of(LinuxSamples.DebianInstaller(), o => { Account(o); o.Install.Disk = "/dev/sdb"; });
        Assert.Contains("d-i partman-auto/disk string /dev/sdb\n", text);
        Assert.DoesNotContain("partman/early_command", text);
        Assert.Contains("d-i partman/early_command string n=", Of(LinuxSamples.DebianInstaller(), Account));
    }

    /// <summary>La commande qui choisit les disques, avec le sh de cet ordinateur et de faux disques.</summary>
    [Theory]
    [InlineData("largest", "/dev/sdb")]
    [InlineData("smallest", "/dev/sdc")]
    [InlineData("ssd", "/dev/nvme0n1")]
    [InlineData("/dev/nvme*", "/dev/nvme0n1")]
    [InlineData("KINGSTON*", "/dev/sda")]
    [InlineData("first", "/dev/nvme0n1")]
    public void Disks_are_chosen_on_the_computer(string rule, string expected)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        Assert.Equal($"partman-auto/disk={expected}\ngrub-installer/bootdev={expected}\n", Choose(new() { Disk = rule }));
    }

    /// <summary>Suites et sections du preset s'ajoutent à celles de la distribution.</summary>
    [Fact]
    public void Suites_and_components_are_added_to_the_usual_ones()
    {
        var text = Of(LinuxSamples.UbuntuLegacy(), o =>
        {
            o.Install.Mirror = "http://miroir/ubuntu";
            o.Repositories.Suites.Add("backports");
            o.Repositories.Components.Add("universe");
        });
        Assert.Contains("d-i apt-setup/backports boolean true\n", text);
        Assert.Contains("d-i apt-setup/multiverse boolean true\n", text);
        text = Of(LinuxSamples.DebianInstaller(), o =>
        {
            o.Install.Mirror = "http://miroir/debian";
            o.Repositories.Suites.Add("backports");
            o.Repositories.Components.Add("contrib");
        });
        Assert.Contains("apt-setup/services-select multiselect security, updates, backports\n", text);
        Assert.Contains("d-i apt-setup/contrib boolean true\n", text);
        Assert.Contains("d-i apt-setup/non-free boolean false\n", text);
        Assert.Contains("d-i apt-setup/non-free-firmware boolean true\n", text);
    }

    /// <summary>Les volumes d'un groupe porté par un RAID ne sont pas aussi des partitions des disques.</summary>
    [Theory]
    [InlineData(LinuxRaid.Raid1, true)]
    [InlineData(LinuxRaid.None, false)]
    public void Volumes_of_a_raid_are_not_partitions(LinuxRaid raid, bool isIgnored) =>
        Assert.Equal(isIgnored, Of(LinuxSamples.UbuntuLegacy(), o =>
        {
            o.Install.Layout = LinuxDiskLayout.Lvm;
            o.Install.Disk = "/dev/sda";
            o.Install.MoreDisks.Add("/dev/sdb");
            o.Install.Raid = raid;
        }).Contains("mountpoint{ / } $defaultignore{ } $lvmok{ } lv_name{ root }", StringComparison.Ordinal));

    /// <summary>Fichier d'échange d'Ubuntu : aucun si le preset n'en veut pas, ni sur Btrfs qui ne peut pas s'en servir.</summary>
    [Theory]
    [InlineData(0, "ext4", true)]
    [InlineData(null, "btrfs", true)]
    [InlineData(null, "ext4", false)]
    public void Swap_file_follows_the_preset(int? swap, string fileSystem, bool isRefused) =>
        Assert.Equal(isRefused, Of(LinuxSamples.UbuntuLegacy(), o =>
        {
            o.Install.SwapMegabytes = swap;
            o.Install.FileSystem = fileSystem;
        }).Contains("partman-swapfile/size string 0\n", StringComparison.Ordinal));

    [Fact]
    public void Raid_names_the_partitions_of_every_disk()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var text = Choose(new() { Disk = "largest", MoreDisks = { "ssd" }, Raid = LinuxRaid.Raid1 });
        Assert.Contains("partman-auto/disk=/dev/sdb /dev/nvme0n1\n", text);
        Assert.Contains("grub-installer/bootdev=/dev/sdb /dev/nvme0n1\n", text);
        Assert.Contains("partman-auto-raid/recipe=1 2 0 ext4 / /dev/sdb3#/dev/nvme0n1p3 .\n", text);
    }

    [Fact]
    public void Kept_content_is_never_erased()
    {
        var alone = Of(LinuxSamples.DebianInstaller(), o => { Account(o); o.Install.KeepExisting = true; });
        Assert.Contains("d-i partman-auto/init_automatically_partition select biggest_free\n", alone);
        Assert.DoesNotContain("partman-auto/method", alone);

        // partman-auto effacerait le disque : la question reste posée.
        var asked = Of(LinuxSamples.DebianInstaller(), o => { Account(o); o.Install.KeepExisting = true; o.Install.Layout = LinuxDiskLayout.Lvm; });
        Assert.DoesNotContain("partman-auto/", asked);
        Assert.DoesNotContain("partman/confirm", asked);
    }

    [Fact]
    public void Kept_questions_are_shown_with_their_answer()
    {
        var text = Of(LinuxSamples.DebianInstaller(), o => { Account(o); o.Identity.HostName = "poste"; o.Install.Questions.Add("netcfg/get_hostname"); });
        Assert.Contains("d-i debconf/priority select high\n", text);
        Assert.Contains("d-i netcfg/get_hostname string poste\n", text);
        Assert.Contains("d-i netcfg/get_hostname seen false\n", text);
    }

    [Fact]
    public void Media_gets_one_archive_per_installation()
    {
        var media = Content(LinuxSamples.UbuntuLegacy(), o =>
        {
            Account(o);
            o.Packages.Install.Add("jq");
            o.Install.Profiles.Add(new() { Name = "Salle 2", HostName = "salle2" });
        });
        Assert.Equal(["ntlike/auto.cfg", "ntlike/auto-2.cfg", "ntlike/auto-2.host"], media.Files.Select(f => f.Path));
        Assert.Equal(["/ntlike/auto-2.gz"], media.Entries[1].Initrds);
        Assert.Contains("file=*", media.Entries[1].Without);
        Assert.Equal(["jq"], media.Packages);
        Assert.Empty(media.RemovedEntries);
    }

    [Fact]
    public void Ubiquity_starts_the_steps_itself()
    {
        var media = Content(LinuxSamples.Mint(), o => { Account(o); o.Install.Variant = "minimal"; o.Install.CommandsAfter.Add("touch /target/fait"); });
        var text = media.Files.Single(f => f.Path == "ntlike/auto.seed").Content!;
        Assert.Contains("ubiquity ubiquity/minimal_install boolean true\n", text);
        Assert.Contains("ubiquity ubiquity/success_command string if [ -f /cdrom/ntlike/install.sh ]; then sh /cdrom/ntlike/install.sh; fi; touch /target/fait; true\n", text);
        Assert.Equal(["file=/cdrom/ntlike/auto.seed", "automatic-ubiquity", "noprompt"], media.Entries[0].Parameters);
    }

    [Theory]
    [InlineData("d-i passwd/make-user\n", "incomplète")]
    [InlineData("d-i passwd/make-user boolean oui\n", "true ou false")]
    [InlineData("d-i passwd/make-user booleen true\n", "type inconnu")]
    [InlineData("d-i partman-auto/expert_recipe string a :: 1 2 ext4 .\n", "Recette")]
    [InlineData("# rien\n", "Aucune réponse")]
    public void Mistakes_are_found(string text, string word) =>
        Assert.Contains(word, Assert.Single(LinuxAnswerWriter.For(Ntlike.Core.Linux.Images.LinuxInstaller.DebianInstaller)!.Validate(text)).Message);

    /// <summary>Exécute la commande avec quatre disques : sda (Kingston, SSD), sdb (le plus grand, à plateaux), sdc (le plus petit, à plateaux), nvme0n1 (SSD).</summary>
    private static string Choose(LinuxInstallOptions options)
    {
        var storage = LinuxStorage.Of(options);

        // Les disques montés de l'ordinateur d'essai ne comptent pas.
        var command = PreseedStorage.Command(storage, true, storage.Raid == LinuxRaid.None ? null : PreseedStorage.Raid(storage).Arrays).Replace("/proc/mounts", "/dev/null", StringComparison.Ordinal);
        var programs = new Dictionary<string, string>
        {
            ["list-devices"] = "printf '/dev/%s\\n' sda sdb sdc nvme0n1",
            ["udevadm"] = "case $5 in /dev/sda) echo ID_SERIAL=KINGSTON_SA400_1234 ;; *) echo ID_SERIAL=AUTRE ;; esac",
            ["debconf-set"] = "printf '%s=%s\\n' \"$1\" \"$2\"",
            ["cat"] = "case $1 in */ro) echo 0 ;; *sda/size) echo 100 ;; *sdb/size) echo 900 ;; *sdc/size) echo 50 ;; *nvme0n1/size) echo 500 ;; *sda/*|*nvme0n1/*) echo 0 ;; *) echo 1 ;; esac",
        };
        var folder = Directory.CreateTempSubdirectory("ntlike-disques-").FullName;
        try
        {
            foreach (var (name, body) in programs)
            {
                var path = Path.Combine(folder, name);
                File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }

            using var process = Process.Start(new ProcessStartInfo("sh", ["-c", command]) { RedirectStandardOutput = true, Environment = { ["PATH"] = folder + ":/usr/bin:/bin" } })!;
            var text = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return text;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
