using System.Diagnostics;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Tests.Platform;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Tests.Linux.Install.LinuxAnswerTexts;

namespace Ntlike.Core.Tests.Linux.Install;

public sealed class KickstartWriterTests
{
    private static LinuxImageInfo Fedora(string version = "45") => LinuxSamples.AlmaLinux() with { Distribution = "fedora", Version = version, Name = "Fedora " + version, Label = "Fedora-S-dvd-x86_64-" + version };

    [Fact]
    public void Unattended_installation_answers_every_question()
    {
        var text = Of(LinuxSamples.AlmaLinux(), o =>
        {
            Account(o);
            o.Identity.HostName = "poste";
            o.Identity.Language = "fr_FR.UTF-8";
            o.Identity.Locales.Add("de_DE.UTF-8");
            o.Identity.KeyboardLayout = "fr";
            o.Identity.KeyboardVariant = "oss";
            o.Identity.TimeZone = "Europe/Paris";
            o.Identity.TimeServers.Add("ntp.exemple.fr");
        });
        Assert.StartsWith("# Langue, clavier, heure\nlang fr_FR.UTF-8 --addsupport=de_DE.UTF-8\nkeyboard --xlayouts=\"fr (oss)\"\ntimezone Europe/Paris --utc\ntimesource --ntp-server=ntp.exemple.fr\n", text);
        Assert.Contains("rootpw --lock\nuser --name=paul --gecos=\"Paul Essai\" --iscrypted --password=$6$", text);
        Assert.Contains(" --groups=wheel\n", text);
        Assert.Contains("network --hostname=poste\n", text);
        Assert.Contains("%include /tmp/ntlike-storage.ks\n", text);
        Assert.Contains("firstboot --disable\nreboot --eject\n", text);
        Assert.Contains("%packages --default\n@core\n%end\n", text);
        Assert.Contains("part pv.1", Of(LinuxSamples.AlmaLinux(), o => o.Install.Layout = LinuxDiskLayout.Lvm));
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Old_versions_keep_their_own_words()
    {
        var text = Of(LinuxSamples.AlmaLinux() with { Version = "8.10" }, o =>
        {
            o.Identity.TimeServers.Add("ntp.exemple.fr");
            o.Packages.Recommended = false;
            o.Install.Variant = "minimal-environment,development,-nano";
        });
        Assert.Contains("timezone Etc/UTC --utc --ntpservers=ntp.exemple.fr\n", text);
        Assert.Contains("%packages --excludeWeakdeps\n@^minimal-environment\n@development\n-nano\n%end\n", text);
        Assert.DoesNotContain("timesource", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Mirror_becomes_the_source_with_its_repositories()
    {
        var fedora = Of(Fedora(), o => o.Repositories.Mirror = "http://miroir/fedora/linux/");
        Assert.Contains("url --url=http://miroir/fedora/linux/releases/45/Everything/x86_64/os/\nrepo --name=ntlike-updates --baseurl=http://miroir/fedora/linux/updates/45/Everything/x86_64/\n", fedora);

        var alma = Of(LinuxSamples.AlmaLinux(), o => { o.Repositories.Mirror = "http://miroir/almalinux"; o.Install.Proxy = "http://proxy:3128"; });
        Assert.Contains("url --url=http://miroir/almalinux/10/BaseOS/x86_64/os/ --proxy=http://proxy:3128\nrepo --name=ntlike-AppStream --baseurl=http://miroir/almalinux/10/AppStream/x86_64/os/ --proxy=http://proxy:3128\n", alma);

        Assert.DoesNotContain("url --url", Of(LinuxSamples.AlmaLinux(), o => { o.Repositories.Mirror = "http://miroir/almalinux"; o.Install.Offline = true; }), StringComparison.Ordinal);
        Assert.Contains("url --url=http://miroir/arbre\n", Of(LinuxSamples.AlmaLinux(), o => o.Install.Mirror = "http://miroir/arbre"));
    }

    [Fact]
    public void Encrypted_disk_hides_its_phrase_from_the_installed_system()
    {
        var content = Content(LinuxSamples.AlmaLinux(), o => { Account(o); o.Install.DiskPassphrase = Plain("une \"phrase\""); });
        Assert.Contains("--encrypted --luks-version=luks2 --passphrase=\"une \\\"phrase\\\"\"\n", content.Files[0].Content);
        var entry = Assert.Single(content.Entries);
        Assert.Contains("inst.nosave=all_ks", entry.Parameters);
        Assert.Contains("inst.ks=hd:LABEL=AlmaLinux-10-1-x86_64-dvd:/ntlike/auto.ks", entry.Parameters);
        Assert.True(entry.IsDefault);
    }

    /// <summary>Le nouveau nom du volume est celui que GRUB et udev écrivent de la même façon.</summary>
    [Fact]
    public void Entry_follows_the_new_label()
    {
        var entry = Assert.Single(Content(LinuxSamples.AlmaLinux(), o => { o.Output.Iso.Label = "Poste salle 2"; o.Install.Unattended = false; }).Entries);
        Assert.Contains("inst.ks=hd:LABEL=Poste-salle-2:/ntlike/auto.ks", entry.Parameters);
        Assert.Contains("inst.pauseatsummary", entry.Parameters);
        Assert.False(entry.IsDefault);
    }

    [Fact]
    public void Asked_disks_leave_the_storage_screen()
    {
        var text = Of(LinuxSamples.AlmaLinux(), o => { o.Install.Layout = LinuxDiskLayout.Ask; o.Install.CommandsAfter.Add("touch /mnt/sysimage/fait"); });
        Assert.DoesNotContain("%include", text, StringComparison.Ordinal);
        Assert.DoesNotContain("%pre", text, StringComparison.Ordinal);
        Assert.Contains("%post --nochroot --interpreter=/bin/bash --log=/mnt/sysimage/var/log/ntlike-after.log\ntouch /mnt/sysimage/fait\n%end\n", text);
    }

    [Fact]
    public void Static_network_and_extra_lines_are_written()
    {
        var text = Of(LinuxSamples.AlmaLinux(), o =>
        {
            o.Network.Interfaces.Add(new() { Match = "enp1s0", Dhcp = false, Addresses = ["10.0.0.5/24"], Gateways = ["10.0.0.1"], DnsServers = ["10.0.0.2", "10.0.0.3"], Mtu = 9000 });
            o.Network.Interfaces.Add(new() { Match = "eth*" });
            o.Install.Extra = "services --enabled=sshd";
        });
        Assert.Contains("network --device=enp1s0 --bootproto=static --ip=10.0.0.5 --netmask=255.255.255.0 --gateway=10.0.0.1 --nameserver=10.0.0.2,10.0.0.3 --mtu=9000 --activate\n", text);
        Assert.DoesNotContain("eth", text, StringComparison.Ordinal);
        Assert.EndsWith("# Lignes ajoutées\nservices --enabled=sshd\n", text);
    }

    /// <summary>Le %pre, exécuté avec de faux disques, écrit les commandes du poste.</summary>
    [NonWindowsFact]
    public void Pre_script_writes_the_storage_of_the_machine()
    {
        var raid = Storage(o => { o.Install.Disk = "first"; o.Install.MoreDisks.Add("ssd"); o.Install.Raid = LinuxRaid.Raid1; }, "uefi");
        Assert.Equal(
            """
            ignoredisk --only-use=nvme0n1,sdb
            zerombr
            clearpart --all --initlabel --disklabel=gpt --drives=nvme0n1,sdb
            bootloader --boot-drive=nvme0n1
            part raid.101 --size=512 --ondisk=nvme0n1
            part raid.102 --size=512 --ondisk=sdb
            raid /boot/efi --level=RAID1 --device=boot-efi --fstype=efi raid.101 raid.102
            part raid.201 --size=1024 --grow --ondisk=nvme0n1
            part raid.202 --size=1024 --grow --ondisk=sdb
            raid / --level=RAID1 --device=root --fstype=ext4 raid.201 raid.202

            """.ReplaceLineEndings("\n"), raid);

        var kept = Storage(o =>
        {
            o.Install.Disk = "/dev/nvme*";
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.Add(new() { Mount = "/", Device = "5" });
            o.Install.Partitions.Add(new() { Mount = "/home", Device = "6", Keep = true });
        }, "uefi");
        Assert.Contains("clearpart --none\n", kept);
        Assert.Contains("part /boot/efi --onpart=nvme0n1p1 --noformat\npart / --onpart=nvme0n1p5 --fstype=ext4\npart /home --onpart=nvme0n1p6 --noformat\n", kept);

        Assert.Contains("part biosboot --fstype=biosboot --size=1 --ondisk=sda\npart / ", Storage(o => o.Install.Disk = "hdd", "bios"));
        Assert.Empty(Storage(o => o.Install.Disk = "Absent", "bios"));
    }

    /// <summary>Le disque du chargeur rejoint l'installation sans être effacé ; il porte ce dont GRUB a besoin.</summary>
    [NonWindowsFact]
    public void Boot_loader_goes_to_its_own_disk()
    {
        static Action<LinuxOptions> On(string place, Action<LinuxOptions>? more = null) => o => { o.Install.Disk = "/dev/sdb"; o.Install.Bootloader = place; more?.Invoke(o); };
        Assert.Equal(
            """
            ignoredisk --only-use=sdb,sda
            zerombr
            clearpart --all --initlabel --disklabel=gpt --drives=sdb
            bootloader --boot-drive=sda
            part biosboot --fstype=biosboot --size=1 --ondisk=sda
            part / --fstype=ext4 --size=1024 --grow --ondisk=sdb

            """.ReplaceLineEndings("\n"), Storage(On("/dev/sda"), "bios"));

        // La partition EFI déjà sur ce disque sert, sans être formatée.
        Assert.Contains("--only-use=sdb,nvme0n1\n", Storage(On("nvme0n1p1"), "uefi"), StringComparison.Ordinal);
        Assert.Contains("part /boot/efi --onpart=nvme0n1p1 --noformat\n", Storage(On("nvme0n1p1"), "uefi"), StringComparison.Ordinal);
        Assert.Contains("part /boot/efi --fstype=efi --size=512 --ondisk=sda\n", Storage(On("/dev/sda"), "uefi"), StringComparison.Ordinal);

        // Le chargeur sur le deuxième des disques choisis, puis sur un disque hors du RAID.
        var both = Storage(On("/dev/sda", o => o.Install.MoreDisks.Add("/dev/sda")), "uefi");
        Assert.Contains("ignoredisk --only-use=sdb,sda\n", both, StringComparison.Ordinal);
        Assert.Contains("--drives=sdb,sda\nbootloader --boot-drive=sda\npart /boot/efi --fstype=efi --size=512 --ondisk=sda\n", both, StringComparison.Ordinal);
        var raid = Storage(On("nvme0n1p1", o => { o.Install.MoreDisks.Add("/dev/sda"); o.Install.Raid = LinuxRaid.Raid1; }), "bios");
        Assert.Contains("--drives=sdb,sda\nbootloader --boot-drive=nvme0n1\npart biosboot --fstype=biosboot --size=1 --ondisk=nvme0n1\npart raid.", raid, StringComparison.Ordinal);
        Assert.DoesNotContain("@", raid, StringComparison.Ordinal);
        Assert.Contains("raid /boot/efi --level=RAID1", Storage(On("/dev/sda", o => { o.Install.MoreDisks.Add("/dev/sda"); o.Install.Raid = LinuxRaid.Raid1; }), "uefi"), StringComparison.Ordinal);

        Assert.Empty(Storage(On("/dev/absent"), "bios"));
        Assert.Contains("bootloader --location=none\n", Storage(On("none"), "bios"), StringComparison.Ordinal);
    }

    /// <summary>Anaconda refuse un disque de démarrage qui n'a pas la partition EFI.</summary>
    [NonWindowsFact]
    public void Boot_disk_follows_the_efi_partition()
    {
        static Action<LinuxOptions> With(LinuxPartition efi) => o =>
        {
            o.Install.Disk = "/dev/sdb";
            o.Install.MoreDisks.Add("/dev/sda");
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.Add(efi);
            o.Install.Partitions.Add(new() { Mount = "/" });
        };
        Assert.Contains("bootloader --boot-drive=sda\n", Storage(With(new() { Mount = "/boot/efi", Megabytes = 300, Disk = 2 }), "uefi"), StringComparison.Ordinal);
        Assert.Contains("bootloader --boot-drive=nvme0n1\n", Storage(With(new() { Mount = "/boot/efi", Device = "/dev/nvme0n1p1", Keep = true }), "uefi"), StringComparison.Ordinal);
        Assert.Contains("bootloader --boot-drive=nvme0n1\n", Storage(With(new() { Mount = "/boot/efi", Device = "ESP", Keep = true }), "uefi"), StringComparison.Ordinal);
    }

    /// <summary>Périphériques où Anaconda accepte son chargeur (« stage2 ») : résultat de is_valid_stage2_device des classes GRUB2 et EFIGRUB, pour chaque produit.</summary>
    private static readonly string[] Stage2 =
    [
        "partition ext2", "partition ext3", "partition ext4", "partition xfs", "btrfs", "RAID1 ext2", "RAID1 ext3", "RAID1 ext4", "RAID1 xfs", "RAID1 btrfs",
    ];

    public static TheoryData<string, string, string> Layouts()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var layout in new[] { "simple", "xfs", "btrfs", "f2fs", "lvm", "deux disques", "raid0", "raid1", "raid5", "raid10", "raid1 lvm", "raid1 f2fs", "chiffré", "chiffré raid1", "libre", "libre lvm", "libre /boot", "sans chargeur" })
        {
            foreach (var (distribution, version) in new[] { ("fedora", "45"), ("rhel", "8.10"), ("rhel", "9.8"), ("rhel", "10.2"), ("almalinux", "10.2") })
            {
                data.Add(layout, distribution, version);
            }
        }

        return data;
    }

    /// <summary>« You have not created a bootable partition » : Anaconda s'arrête si son chargeur ne lit ni /boot ni « / ».</summary>
    [Theory]
    [MemberData(nameof(Layouts))]
    public void Boot_loader_reads_its_partition(string layout, string distribution, string version)
    {
        foreach (var firmware in new[] { "bios", "uefi" })
        {
            var lines = Storage(Change, firmware, distribution, version).Split('\n');
            var start = lines.FirstOrDefault(l => l.Split(' ') is [_, "/boot", ..]) ?? lines.First(l => l.Split(' ') is [_, "/", ..]);
            if (layout == "sans chargeur")
            {
                Assert.StartsWith("logvol / ", start, StringComparison.Ordinal);
                continue;
            }

            var system = Regex.Match(start, "--fstype=(\\w+)").Groups[1].Value;
            var kind = start.StartsWith("btrfs ", StringComparison.Ordinal) ? "btrfs" : $"{(start.StartsWith("raid ", StringComparison.Ordinal) ? Regex.Match(start, "--level=(\\w+)").Groups[1].Value : start.StartsWith("part ", StringComparison.Ordinal) ? "partition" : "volume")} {system}";
            Assert.Contains(kind, Stage2.Where(s => distribution != "rhel" || !s.Contains("btrfs", StringComparison.Ordinal)));
            Assert.DoesNotContain("--encrypted", start, StringComparison.Ordinal);

            // Une partition /boot n'est ajoutée que s'il en faut une.
            Assert.Equal(layout is "simple" or "xfs" or "raid1" or "libre" || (layout == "btrfs" && distribution != "rhel"), !start.Contains(" /boot ", StringComparison.Ordinal));
        }

        void Change(LinuxOptions options)
        {
            var install = options.Install;
            install.Disk = "/dev/sda";
            install.FileSystem = layout.Split(' ')[^1] is "xfs" or "btrfs" or "f2fs" ? layout.Split(' ')[^1] : "ext4";
            if (layout.StartsWith("raid", StringComparison.Ordinal) || layout is "deux disques" or "chiffré raid1")
            {
                install.MoreDisks.AddRange(["/dev/sdb", "/dev/nvme0n1", "/dev/sdd"]);
                install.Raid = layout switch { "raid0" => LinuxRaid.Raid0, "raid5" => LinuxRaid.Raid5, "raid10" => LinuxRaid.Raid10, "deux disques" => LinuxRaid.None, _ => LinuxRaid.Raid1 };
            }

            install.Layout = layout.StartsWith("libre", StringComparison.Ordinal) ? LinuxDiskLayout.Custom : layout.EndsWith("lvm", StringComparison.Ordinal) || layout == "sans chargeur" ? LinuxDiskLayout.Lvm : LinuxDiskLayout.WholeDisk;
            install.DiskPassphrase = layout.StartsWith("chiffré", StringComparison.Ordinal) ? Plain("Phrase-2026") : null;
            install.Bootloader = layout == "sans chargeur" ? "none" : null;
            if (install.Layout == LinuxDiskLayout.Custom)
            {
                install.Partitions.AddRange([new() { Mount = "/", Megabytes = 30000, Lvm = layout == "libre lvm" }, new() { Mount = "/home" }]);
            }

            if (layout == "libre /boot")
            {
                install.Partitions.Insert(0, new() { Mount = "/boot", Megabytes = 1024, FileSystem = "xfs" });
            }
        }
    }

    /// <summary>L'image de démarrage de Red Hat n'a de paquets qu'avec un miroir ou un enregistrement ; celles d'AlmaLinux et de Fedora en trouvent seules.</summary>
    [Theory]
    [InlineData("rhel", "boot", null, null, true)]
    [InlineData("rhel", "boot", "http://miroir/rhel9", null, false)]
    [InlineData("rhel", "boot", null, "# essai\nrhsm --organization=1 --activation-key=cle", false)]
    [InlineData("rhel", "boot", null, "%post\necho url\n%end", true)]
    [InlineData("rhel", "dvd", null, null, false)]
    [InlineData("almalinux", "boot", null, null, false)]
    public void Red_hat_without_packages_is_told(string distribution, string edition, string? mirror, string? extra, bool isTold)
    {
        var plan = LinuxStepTrial.Plan(o => { o.Install.Enabled = true; o.Install.Mirror = mirror; o.Install.Extra = extra; }, LinuxSamples.AlmaLinux() with { Distribution = distribution, Edition = edition });
        Assert.Equal(isTold, plan.Issues.Any(i => i.Code == "NTL-LINS-145"));
    }

    [Fact]
    public void Added_boot_partition_is_a_mirror_of_the_raid()
    {
        var lines = Storage(o => { o.Install.Disk = "first"; o.Install.MoreDisks.Add("/dev/sdb"); o.Install.Raid = LinuxRaid.Raid0; }, "uefi");
        Assert.Contains("raid /boot --level=RAID1 --device=boot --fstype=ext4 raid.201 raid.202\n", lines, StringComparison.Ordinal);
        Assert.Contains("raid / --level=RAID0", lines, StringComparison.Ordinal);
    }

    [Fact]
    public void Validator_names_the_line_at_fault()
    {
        var writer = new KickstartWriter();
        Assert.True(writer.Recognizes("lang fr_FR\n%packages\n@core\n%end\n"));
        Assert.False(writer.Recognizes("d-i debconf/priority select critical\n"));
        var problems = writer.Validate("lang fr\nfaux truc\ninstall\n%post\necho\n", Fedora());
        Assert.Equal([2, 3, 4], problems.Select(p => p.Line));
        Assert.Empty(writer.Validate("install\n%pre\nfaux\n%end\n", LinuxSamples.AlmaLinux() with { Version = "8.10" }));
        Assert.Single(writer.Validate("rdp --username=a\n", Fedora("41")));
    }

    private static string Storage(Action<LinuxOptions> change, string firmware, string distribution = "fedora", string version = "45")
    {
        var text = Of(LinuxSamples.AlmaLinux() with { Distribution = distribution, Version = version }, change);
        var folder = Directory.CreateTempSubdirectory("ntlike-ks");
        try
        {
            var start = text.IndexOf("%pre", StringComparison.Ordinal);
            var script = text[(text.IndexOf('\n', start) + 1)..text.IndexOf("\n%end", start, StringComparison.Ordinal)]
                .Replace("/tmp/ntlike-storage.ks", "./storage", StringComparison.Ordinal)
                .Replace("/sys/firmware/efi", firmware == "uefi" ? "/" : "/absent", StringComparison.Ordinal);
            var disks = """
                lsblk() {
                    case "$*" in
                        *TYPE,PKNAME*/dev/nvme0n1p1) echo 'part nvme0n1' ;;
                        *TYPE,PKNAME*absent) return 32 ;;
                        *TYPE,PKNAME*) echo 'disk ' ;;
                        *PARTTYPE*/dev/sd*) ;;
                        *NAME,SIZE,ROTA*) printf '%s\n' '/dev/sda 500 1 0 disk' '/dev/sdb 250 0 0 disk' '/dev/nvme0n1 900 0 0 disk' '/dev/sdc 1000 1 0 disk' '/dev/sdd 300 1 0 disk' '/dev/sr0 5 1 1 rom' ;;
                        *MOUNTPOINT*/dev/sdc) echo /run/install/repo ;;
                        *PARTTYPE*) echo "${@: -1}p1 c12a7328-f81f-11d2-ba4b-00a0c93ec93b" ;;
                        *PTTYPE*) echo gpt ;;
                    esac
                }
                udevadm() { :; }
                blkid() { if [ "$1 $2" = '-L ESP' ]; then echo /dev/nvme0n1p1; else return 2; fi; }

                """;
            // Sous Windows, bash.exe du système lance WSL, qui peut n'avoir aucune distribution.
            // Git pour Windows fournit Bash et les utilitaires Unix du script, notamment sort et sed.
            var gitBash = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe");
            var bash = OperatingSystem.IsWindows() && File.Exists(gitBash) ? gitBash : "bash";
            var tools = OperatingSystem.IsWindows() ? "export PATH=/usr/bin:/bin:$PATH\n" : string.Empty;
            File.WriteAllText(Path.Combine(folder.FullName, "storage.sh"), (tools + disks + script).ReplaceLineEndings("\n"));
            using var process = Process.Start(new ProcessStartInfo(bash)
            {
                ArgumentList = { "--noprofile", "--norc", "./storage.sh" },
                WorkingDirectory = folder.FullName,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            })!;
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, $"{bash} ({process.ExitCode})\n{output}\n{error}");
            Assert.Empty(error);
            return File.ReadAllText(Path.Combine(folder.FullName, "storage"));
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
