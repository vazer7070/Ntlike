using System.Text.Json.Nodes;
using System.Xml.Linq;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Planning;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Tests.Linux.Install.LinuxAnswerTexts;

namespace Ntlike.Core.Tests.Linux.Install;

/// <summary>Un système installé en RAID démarre avec n'importe lequel de ses disques.</summary>
public sealed class LinuxBootRaidTests
{
    private static readonly XNamespace Y = "http://www.suse.com/1.0/yast2ns";

    /// <summary>
    /// Le système sur deux disques en RAID 1 (sda, sdb), un disque de données et un autre système sur son propre RAID (sdd, sde), vu le premier.
    /// <c>/boot/efi</c> est sda1 ou, avec <c>$ESP</c>, un RAID ; une partition montée est un lien vers son dossier de <c>$PARTS</c>.
    /// </summary>
    private const string Machine = """
        set -o pipefail
        uname() { echo x86_64; }
        lsblk() {
            case $* in
                '-nrpo NAME,TYPE') printf '%s\n' '/dev/sdd disk' '/dev/sdd1 part' '/dev/sdd2 part' '/dev/md99 raid1' '/dev/sde disk' '/dev/sde1 part' '/dev/sde2 part' '/dev/md99 raid1' '/dev/sda disk' '/dev/sda1 part' '/dev/sda2 part' '/dev/md127 raid1' '/dev/sdb disk' '/dev/sdb1 part' '/dev/sdb2 part' '/dev/md127 raid1' '/dev/sdc disk' '/dev/sdc1 part' ;;
                *'NAME,TYPE /dev/md99') printf '%s\n' "${!#} raid1" '/dev/sdd2 part' '/dev/sdd disk' '/dev/sde2 part' '/dev/sde disk' ;;
                *'NAME,TYPE /dev/sd'*) printf '%s\n' "${!#} part" "$(echo "${!#}" | tr -d 0-9) disk" ;;
                *'NAME,TYPE /dev/md'*) printf '%s\n' "${!#} raid1" '/dev/sda1 part' '/dev/sda disk' '/dev/sdb1 part' '/dev/sdb disk' ;;
                *'NAME,PARTTYPE '*) shift 2; for disk in "$@"; do printf '%s\n' "$disk" "${disk}1 c12a7328-f81f-11d2-ba4b-00a0c93ec93b" "${disk}2 a19d880f-05fc-4d3b-a006-743f0f84911e"; done ;;
                *'PKNAME '*) echo "${!#}" | tr -d 0-9 ;;
                *'PARTUUID '*) echo "id${!#}" | tr / - ;;
                *'FSTYPE,UUID '*) if [ -n "${LUKS:-}" ]; then printf '%s\n' 'ext4 1' "crypto_LUKS id${!#}" 'linux_raid_member 2' '' ; fi ;;
                *'PARTTYPE '*) echo a19d880f-05fc-4d3b-a006-743f0f84911e ;;
                *' TYPE '*) if [ -n "${ESP:-}" ]; then echo raid1; else echo part; fi ;;
            esac
        }
        findfs() { case $1 in UUID=echange) echo /dev/dm-9 ;; *) return 1 ;; esac; }
        findmnt() { case ${!#} in */boot/efi) echo "${ESP:-/dev/sda1}" ;; */boot | */efi) return 1 ;; *) echo "${SYSTEM:-/dev/md127}" ;; esac; }
        blkid() {
            case $* in
                *' TYPE '*) if [ -e "$PARTS${!#}" ]; then echo vfat; fi ;;
                *' UUID '*) echo "ID${!#}" | tr -d / ;;
            esac
        }
        head() { case ${!#} in /dev/sd*) if [ -e "$PARTS${!#}.brut" ]; then cat "$PARTS${!#}.brut"; else builtin command head -c "$2" /dev/zero; fi ;; *) builtin command head "$@" ;; esac; }
        mkfs.fat() { echo "mkfs.fat $*" >&2; mkdir -p "$PARTS${!#}"; }
        mount() { local args=("$@"); rmdir "${args[-1]}"; ln -s "$PARTS${args[-2]}" "${args[-1]}"; }
        umount() { unlink "$1"; mkdir "$1"; }
        sfdisk() { echo "sfdisk $*"; }
        command() { case $2 in dracut | efibootmgr | grub2-install) [[ " ${HAS:-} " = *" $2 "* ]] ;; *) builtin command "$@" ;; esac; }

        """;

    /// <summary>L'ordinateur a démarré en UEFI, quoi qu'en dise celui qui fait le test.</summary>
    private const string Uefi = """
        [() { if test "$*" = '! -d /sys/firmware/efi ]'; then return 1; fi; builtin [ "$@"; }
        ntl_raid_entries() { echo "entrées $*"; }
        debconf-set-selections() { cat >/dev/null; }

        """;

    private const string Bios = "[() { if test \"$*\" = '! -d /sys/firmware/efi ]'; then return 0; fi; builtin [ \"$@\"; }\n";

    private static LinuxStepTrial Trial() => new LinuxStepTrial()
        .WithFile("/boot/efi/EFI/debian/shimx64.efi", "shim").WithFile("/boot/efi/EFI/debian/grubx64.efi", "grub").WithFile("/boot/efi/EFI/debian/grub.cfg", "cfg");

    private static string Run(LinuxStepTrial trial, string commands, string tools = "") =>
        trial.InRoot($"PARTS='{trial.In("/parts")}'\nNTL_ID=debian\n" + Machine + tools, commands, hasTarget: true).Replace(trial.Root, string.Empty, StringComparison.Ordinal);

    private static List<LinuxStep> Steps(LinuxImageInfo image, Action<LinuxOptions> change) =>
        LinuxPlans.Steps(new LinuxInstallModule(), o => { o.Install.Enabled = true; Raid(o); change(o); }, image).Where(s => s.Name.StartsWith("boot-", StringComparison.Ordinal)).ToList();

    private static void Raid(LinuxOptions options)
    {
        Account(options);
        options.Install.Raid = LinuxRaid.Raid1;
        options.Install.MoreDisks.Add("ssd");
    }

    [Theory]
    [InlineData("debian")]
    [InlineData("fedora")]
    [InlineData("leap16")]
    [InlineData("arch")]
    public void Raid_of_every_installer_but_ubuntu_has_the_step(string name)
    {
        var image = name switch { "debian" => LinuxSamples.DebianInstaller(), "fedora" => LinuxSamples.AlmaLinux(), "leap16" => LinuxSamples.Leap16(), _ => LinuxSamples.Arch() };
        Assert.Equal("ntl_raid_boot", Assert.Single(Steps(image, _ => { })).Body);
        Assert.Empty(Steps(image, o => o.Install.Bootloader = "none"));
        Assert.Empty(Steps(image, o => o.Install.Raid = LinuxRaid.None));
        Assert.Empty(Steps(image, o => o.Install.Layout = LinuxDiskLayout.Ask));

        // Avec archinstall, GRUB laisse les entrées du micrologiciel à cette étape même sous un RAID 0.
        Assert.Equal(name == "arch", Steps(image, o => o.Install.Raid = LinuxRaid.Raid0).Count == 1);
        Assert.Empty(Steps(LinuxSamples.UbuntuServer(), _ => { }));
    }

    /// <summary>Les options du preset restent, et le poste démarre quand même sans le disque de la partition EFI.</summary>
    [Theory]
    [InlineData("umask=0077", "umask=0077,nofail")]
    [InlineData("umask=0077, noauto", "umask=0077,noauto")]
    [InlineData("nofail,umask=0077", "nofail,umask=0077")]
    public void Typed_options_keep_the_start_without_a_disk(string typed, string written)
    {
        // Le fichier de l'installeur Debian remet ses options après les étapes du support.
        void Change(LinuxOptions options)
        {
            Raid(options);
            options.Install.Layout = LinuxDiskLayout.Custom;
            options.Install.Partitions.AddRange([new() { Mount = "/boot/efi", Megabytes = 600, Options = typed }, new() { Mount = "/", Options = "noatime" }]);
        }

        var preseed = Of(LinuxSamples.DebianInstaller(), Change);
        Assert.Contains($"\\1{written}~", preseed, StringComparison.Ordinal);
        Assert.Contains("\\1noatime~", preseed, StringComparison.Ordinal);
        Assert.Contains(written, Of(LinuxSamples.UbuntuServer(), Change), StringComparison.Ordinal);
    }

    /// <summary>YaST lance les étapes du support avant d'écrire le chargeur de démarrage : son profil porte celles qui le touchent.</summary>
    [Fact]
    public void Yast_runs_the_boot_steps_after_its_loader()
    {
        Assert.Empty(Steps(LinuxSamples.Leap15(), o => o.Install.RemovableBootloader = true));
        var script = Script(o => { Raid(o); o.Install.RemovableBootloader = true; })!;
        Assert.Equal("true", script.Element(Y + "chrooted")!.Value);
        Assert.EndsWith("ntl_boot_removable\nntl_raid_boot\n)\nNTLIKE_BOOT\n", script.Element(Y + "source")!.Value, StringComparison.Ordinal);
        Assert.Null(Script(o => Account(o)));

        static XElement? Script(Action<LinuxOptions> change) =>
            XDocument.Parse(Of(LinuxSamples.Leap15(), change)).Descendants(Y + "script").SingleOrDefault(s => s.Element(Y + "filename")!.Value == "ntlike-boot.sh");
    }

    /// <summary>YaST lance ses scripts avec /bin/sh : le bash 4.4 de SUSE 15 y refuse « &lt;( », et rien du script ne s'exécute.</summary>
    [Fact]
    public void Yast_scripts_are_read_by_the_old_shell()
    {
        var profile = XDocument.Parse(Alone(LinuxSamples.Leap15(), o => { Raid(o); o.Install.RemovableBootloader = o.Install.Oem = true; o.Install.Updates = true; o.Install.End = LinuxInstallEnd.Wait; }));
        var scripts = profile.Descendants(Y + "script").Select(s => s.Element(Y + "source")!.Value).ToList();
        Assert.Contains(scripts, s => s.StartsWith("#!/bin/bash\nbash -s <<'NTLIKE_BOOT'\n", StringComparison.Ordinal));
        Assert.All(scripts, s =>
        {
            var (start, end) = (s.IndexOf("<<'NTLIKE_BOOT'\n", StringComparison.Ordinal), s.LastIndexOf("\nNTLIKE_BOOT\n", StringComparison.Ordinal));
            Assert.DoesNotContain("<(", end > start ? s.Remove(start, end - start) : s, StringComparison.Ordinal);
        });
    }

    /// <summary>Un fichier de réponses donné seul n'a pas d'étapes à côté de lui : il les porte.</summary>
    [Fact]
    public void Answers_given_alone_carry_the_step()
    {
        foreach (var image in new[] { LinuxSamples.AlmaLinux(), LinuxSamples.Leap16(), LinuxSamples.Leap15() })
        {
            Assert.Contains("\nntl_raid_boot\n", Alone(image, Raid).Replace("\\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.DoesNotContain("ntl_raid_boot", Alone(image, o => Account(o)), StringComparison.Ordinal);
        }

        // Une seule ligne pour l'installeur Debian.
        var line = Alone(LinuxSamples.DebianInstaller(), Raid).Split('\n').Single(l => l.Contains("| base64 -d | gzip -d)", StringComparison.Ordinal));
        if (LinuxStepTrial.IsAvailable)
        {
            var packed = line[(line.IndexOf("printf %s ", StringComparison.Ordinal) + 10)..].Split(' ')[0];
            Assert.EndsWith("\nntl_raid_boot\n)\n", LinuxStepTrial.Bash($"printf %s {packed} | base64 -d | gzip -d").Text, StringComparison.Ordinal);
            Assert.Equal((0, string.Empty), LinuxStepTrial.Bash($"printf %s {packed} | base64 -d | gzip -d | bash -n"));
        }
    }

    /// <summary>Les installeurs de SUSE ne feraient de partition de démarrage que sur un disque.</summary>
    [Fact]
    public void Suse_has_boot_partitions_on_every_disk()
    {
        var yast = XDocument.Parse(Of(LinuxSamples.Leap15(), o => { Raid(o); o.Install.EfiMegabytes = 300; })).Root!.Element(Y + "partitioning")!.Elements().Take(2)
            .Select(d => string.Join(' ', d.Descendants(Y + "partition").Select(p => $"{p.Element(Y + "partition_id")!.Value}:{p.Element(Y + "size")!.Value}:{p.Element(Y + "mount")?.Value}")));
        Assert.Equal(["263:8MiB: 259:300MiB:/boot/efi 253:max:", "263:8MiB: 259:300MiB: 253:max:"], yast);

        var agama = JsonNode.Parse(Of(LinuxSamples.Leap16(), Raid))!["storage"]!["drives"]!.AsArray()
            .Select(d => string.Join(' ', d!["partitions"]!.AsArray().Where(p => p!["id"] is not null).Select(p => $"{p!["id"]}:{(p["size"] as JsonValue)?.ToString().Replace(" ", string.Empty, StringComparison.Ordinal)}:{p["filesystem"]?["path"]}")));
        Assert.Equal(["bios_boot:8MiB: esp:512MiB:/boot/efi raid::", "bios_boot:8MiB: esp:512MiB: raid::"], agama);

        // Le disque donné pour le chargeur a seul sa partition EFI.
        Assert.Equal(2, Of(LinuxSamples.Leap16(), o => { Raid(o); o.Install.Bootloader = "/dev/sdc"; o.Install.EfiMegabytes = 300; }).Split("\"esp\"").Length);
    }

    [Fact]
    public void Every_disk_receives_the_efi_partition()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = Trial();
        const string Copy = "ntl_raid_efi \"$NTL_TARGET/boot/efi\"";
        Assert.Equal("mkfs.fat -F 32 /dev/sdb1\n", Run(trial, Copy));
        Assert.Equal("shim", trial.Read("/parts/dev/sdb1/EFI/debian/shimx64.efi"));

        // Mise à jour du chargeur : le nouveau fichier suit, l'ancien part, ce qui est à un autre système reste.
        trial.WithFile("/boot/efi/EFI/debian/shimx64.efi", "shim 2").WithFile("/parts/dev/sdb1/EFI/Microsoft/x.efi", "x");
        File.Delete(trial.In("/boot/efi/EFI/debian/grub.cfg"));
        Assert.Equal(string.Empty, Run(trial, Copy));
        Assert.Equal(
            ["/EFI", "/EFI/Microsoft", "/EFI/Microsoft/x.efi", "/EFI/debian", "/EFI/debian/grubx64.efi", "/EFI/debian/shimx64.efi"],
            trial.All().Where(p => p.StartsWith("/parts/dev/sdb1/", StringComparison.Ordinal)).Select(p => p["/parts/dev/sdb1".Length..]));
        Assert.Equal("shim 2", trial.Read("/parts/dev/sdb1/EFI/debian/shimx64.efi"));

        // La partition d'un disque sorti du RAID est peut-être plus ancienne : elle ne remplace pas les autres.
        trial.WithFile("/boot/efi/EFI/debian/shimx64.efi", "vieux chargeur");
        Run(trial, Copy, "ESP=/dev/sdc1\n");
        Assert.Equal("shim 2", trial.Read("/parts/dev/sdb1/EFI/debian/shimx64.efi"));
    }

    /// <summary>Les RAID d'un autre système ou des données d'une personne ne reçoivent rien.</summary>
    [Fact]
    public void Only_the_disks_of_the_system_are_written()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = Trial().WithFile("/etc/fstab").WithFile("/parts/dev/sdd1/EFI/debian/shimx64.efi", "autre").WithFile("/parts/dev/sdd1/EFI/debian/fbx64.efi", "autre");
        Assert.Equal("/dev/sda\n/dev/sdb\n", Run(trial, "ntl_raid_disks"));
        Assert.Equal("mkfs.fat -F 32 /dev/sdb1\nentrées /dev/sda1 /dev/sdb1\n", Run(trial, "ntl_raid_boot", Uefi));
        Assert.Equal("autre", trial.Read("/parts/dev/sdd1/EFI/debian/shimx64.efi"));
        Assert.Equal("autre", trial.Read("/parts/dev/sdd1/EFI/debian/fbx64.efi"));
        Assert.False(Directory.Exists(trial.In("/parts/dev/sde1")));

        // Le système n'est pas sur un RAID : celui des données ne compte pas.
        Assert.Equal(string.Empty, Run(trial, "ntl_raid_boot", "SYSTEM=/dev/sdc2\nHAS='dracut grub2-install'\nNTL_FAMILY=suse\n" + Uefi));
        Assert.False(Directory.Exists(trial.In("/etc/dracut.conf.d")));
    }

    /// <summary>Le disque dont la partition EFI est montée manque : celle de l'autre prend sa place dans fstab, donc les mises à jour du chargeur aussi.</summary>
    [Fact]
    public void Remaining_disk_gives_the_mounted_partition()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        const string Before = "UUID=1 / ext4 defaults 0 1\nUUID=ABCD-1234  /boot/efi  vfat  umask=0077,nofail  0 1\n";
        const string Tools = """
            findmnt() { case ${!#} in */boot/efi) if [ -e "$PARTS/monté" ]; then cat "$PARTS/monté"; else return 1; fi ;; */boot | */efi) return 1 ;; *) echo /dev/md127 ;; esac; }
            systemctl() { echo "systemctl $*"; case $1 in start) echo /dev/sdb1 >"$PARTS/monté" ;; esac; }
            udevadm() { :; }
            findfs() { case $1 in UUID=IDdevsdb1) echo "$PARTS/dev/sdb1" ;; *) return 1 ;; esac; }

            """;
        // La partition EFI d'un autre système, vue la première, ne prend jamais cette place.
        using var trial = new LinuxStepTrial().WithFile("/etc/fstab", Before).WithFile("/parts/dev/sdb1/EFI/debian/shimx64.efi", "shim").WithFile("/parts/dev/sdd1/EFI/debian/shimx64.efi", "autre");
        Directory.CreateDirectory(trial.In("/parts/dev/sda1"));

        // À l'arrêt, rien ne change.
        Assert.Equal(string.Empty, Run(trial, "ntl_raid_efi /boot/efi", Tools));
        Assert.Equal(Before, trial.Read("/etc/fstab"));
        Assert.Equal("systemctl daemon-reload\nsystemctl start /boot/efi\n", Run(trial, "ntl_raid_move /boot/efi", Tools));
        Assert.Equal(Before.Replace("ABCD-1234", "IDdevsdb1", StringComparison.Ordinal), trial.Read("/etc/fstab"));

        // Disque présent, mais trop lent pour le montage de systemd.
        Assert.Equal("systemctl start /boot/efi\n", Run(trial, "ntl_raid_move /boot/efi", Tools));

        // Une partition que le preset ne monte pas, ou pas toute seule, reste telle quelle.
        foreach (var fstab in new[] { "UUID=1 / ext4 defaults 0 1\n", "UUID=ABCD-1234 /boot/efi vfat noauto 0 1\n" })
        {
            trial.WithFile("/etc/fstab", fstab);
            Assert.Equal(string.Empty, Run(trial, "ntl_raid_move /boot/efi", Tools));
            Assert.Equal(fstab, trial.Read("/etc/fstab"));
        }
    }

    /// <summary>Un disque qui lâche en marche ne donne plus la liste de ses fichiers : les autres disques gardent les leurs.</summary>
    [Fact]
    public void Failing_disk_removes_nothing()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = Trial().WithFile("/b/EFI/debian/shimx64.efi", "shim").WithFile("/b/EFI/debian/vieux.efi", "vieux");
        const string Copy = "ntl_raid_same \"$NTL_TARGET/boot/efi\" \"$NTL_TARGET/b\" || echo refusée";
        Assert.Equal("refusée\n", Run(trial, Copy, "find() { command find \"$@\"; case $PWD in */boot/efi) return 1 ;; esac; }\n"));
        Assert.Equal("vieux", trial.Read("/b/EFI/debian/vieux.efi"));
        Assert.Equal(string.Empty, Run(trial, Copy));
        Assert.False(File.Exists(trial.In("/b/EFI/debian/vieux.efi")));
    }

    [Fact]
    public void Installation_ends_with_a_loader_on_every_disk()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = Trial().WithFile("/etc/fstab", "UUID=1 / ext4 defaults 0 1\nUUID=ABCD-1234  /boot/efi  vfat  umask=0077  0 1\n");

        // Une étape refaite ne change plus rien.
        Assert.Equal("mkfs.fat -F 32 /dev/sdb1\nentrées /dev/sda1 /dev/sdb1\n", Run(trial, "ntl_raid_boot", Uefi));
        Assert.Equal("entrées /dev/sda1 /dev/sdb1\n", Run(trial, "ntl_raid_boot", Uefi));
        Assert.Equal("UUID=1 / ext4 defaults 0 1\nUUID=ABCD-1234  /boot/efi  vfat  umask=0077,nofail  0 1\n", trial.Read("/etc/fstab"));
        Assert.Equal("shim", trial.Read("/parts/dev/sdb1/EFI/BOOT/BOOTX64.EFI"));
        Assert.Equal("grub", trial.Read("/parts/dev/sdb1/EFI/BOOT/grubx64.efi"));
        Assert.Contains("ExecStart=/usr/local/lib/ntlike/efi-mirror start\n", trial.Read("/etc/systemd/system/ntlike-efi.service"), StringComparison.Ordinal);
        Assert.Contains("After=boot-efi.mount\n", trial.Read("/etc/systemd/system/ntlike-efi.service"), StringComparison.Ordinal);
        Assert.Equal(trial.Read("/etc/systemd/system/ntlike-efi.service"), trial.Read("/etc/systemd/system/boot-efi.mount.wants/ntlike-efi.service"));

        // Le programme du poste se suffit à lui-même.
        var program = trial.Read("/usr/local/lib/ntlike/efi-mirror").Replace("/boot/efi", trial.In("/boot/efi"), StringComparison.Ordinal);
        trial.WithFile("/boot/efi/EFI/debian/grubx64.efi", "grub 2").WithFile("/programme", $"PARTS='{trial.In("/parts")}'\n{Machine}\n{program}");
        Assert.Equal((0, string.Empty), LinuxStepTrial.Bash($"bash '{trial.In("/programme")}' start"));
        Assert.Equal("grub 2", trial.Read("/parts/dev/sdb1/EFI/debian/grubx64.efi"));

        // Une partition que le preset ne monte pas au démarrage reste telle quelle.
        trial.WithFile("/etc/fstab", "UUID=ABCD-1234 /boot/efi vfat umask=0077,noauto 0 1\n");
        Run(trial, "ntl_raid_boot", Uefi);
        Assert.DoesNotContain("nofail", trial.Read("/etc/fstab"), StringComparison.Ordinal);
    }

    /// <summary>Une partition EFI en RAID n'a rien à copier : ses membres prennent le type que cherchent les micrologiciels.</summary>
    [Fact]
    public void Efi_partition_in_the_raid_is_only_declared()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = Trial().WithFile("/etc/fstab", "UUID=ABCD-1234 /boot/efi vfat umask=0077 0 2\n");
        Assert.Equal(
            "sfdisk -q --no-reread --force --part-type /dev/sda 1 C12A7328-F81F-11D2-BA4B-00A0C93EC93B\nsfdisk -q --no-reread --force --part-type /dev/sdb 1 C12A7328-F81F-11D2-BA4B-00A0C93EC93B\nentrées /dev/sda1 /dev/sdb1\n",
            Run(trial, "ntl_raid_boot", "ESP=/dev/md126\n" + Uefi));
        Assert.DoesNotContain("nofail", trial.Read("/etc/fstab"), StringComparison.Ordinal);
        Assert.False(File.Exists(trial.In("/etc/systemd/system/ntlike-efi.service")));
    }

    /// <summary>
    /// Une partition EFI au contenu inconnu est peut-être abîmée, et réparable : seule la fin de l'installation, dont les disques viennent d'être effacés, la formate.
    /// </summary>
    [Fact]
    public void Unknown_content_is_formatted_only_by_the_installation()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = Trial().WithFile("/etc/fstab").WithFile("/parts/dev/sdb1.brut", "FAT abîmée");
        foreach (var moment in new[] { " start", string.Empty })
        {
            Assert.Equal("##ntlike warning Partition EFI incomplète : /dev/sdb1\n", Run(trial, "ntl_raid_efi \"$NTL_TARGET/boot/efi\"" + moment));
            Assert.False(Directory.Exists(trial.In("/parts/dev/sdb1")));
        }

        // Illisible, ou contenu ambigu.
        foreach (var code in new[] { 4, 8 })
        {
            Assert.Contains("incomplète", Run(trial, "ntl_raid_boot", Uefi + $"blkid() {{ return {code}; }}\n"), StringComparison.Ordinal);
            Assert.False(Directory.Exists(trial.In("/parts/dev/sdb1")));
        }

        Assert.StartsWith("mkfs.fat -F 32 /dev/sdb1\n", Run(trial, "ntl_raid_boot", Uefi), StringComparison.Ordinal);
        Assert.Equal("shim", trial.Read("/parts/dev/sdb1/EFI/debian/shimx64.efi"));
    }

    /// <summary>L'ordre du micrologiciel reste : les disques suivants passent après tout ce qui existe.</summary>
    [Fact]
    public void Firmware_has_one_entry_for_each_disk()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        const string Firmware = """
            HAS=efibootmgr
            [() { if test "$*" = '-d /sys/firmware/efi/efivars ]'; then return 0; fi; builtin [ "$@"; }
            ls() { echo BootOrder; }
            efibootmgr() {
                case ${1:-} in
                    '' | -v) printf 'BootCurrent: 0003\nBootOrder: %s\nBoot0001* PXE\nBoot0003* debian HD(1,GPT,ID-DEV-SDA1,0x800)\nBoot0004* autre HD(1,GPT,id-dev-sdc1)\n' "$(cat "$NTL_TARGET/ordre")" ;;
                    *) if [ "$2" = -c ]; then echo "0005,$(cat "$NTL_TARGET/ordre")" >"$NTL_TARGET/ordre"; else echo "$3" >"$NTL_TARGET/ordre"; fi; echo "$*" ;;
                esac
            }

            """;
        trial.WithFile("/ordre", "0003,0001\n");
        Assert.Equal(
            "-q -c -d /dev/sdb -p 1 -L Linux (disque 2) -l \\EFI\\debian\\shimx64.efi\n-q -o 0003,0001,0005\n",
            Run(trial, "NTL_LOADER=/EFI/debian/shimx64.efi\nntl_raid_entries /dev/sda1 /dev/sdb1 /dev/sdc1", Firmware));
        Assert.Equal("0003,0001,0005\n", trial.Read("/ordre"));
    }

    /// <summary>Une réinstallation retire les entrées de NTLike dont la partition n'existe plus, et aucune autre.</summary>
    [Fact]
    public void Entries_of_erased_partitions_leave()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        const string Firmware = """
            HAS=efibootmgr
            [() { if test "$*" = '-d /sys/firmware/efi/efivars ]'; then return 0; fi; builtin [ "$@"; }
            ls() { echo BootOrder; }
            efibootmgr() {
                case ${1:-} in
                    '' | -v) printf 'BootOrder: 0001\nBoot0001* debian\tHD(1,GPT,vieux-1,0x800,0x1000)/File(x)\n'
                        printf 'Boot0002* Linux (disque 1)\tHD(1,GPT,ID-DEV-SDA1,0x800,0x1000)/File(x)\nBoot0003* Linux (disque 2)\tHD(1,GPT,id-dev-sdb1,0x800,0x1000)/File(x)\n'
                        printf 'Boot000A* Linux (disque 2)\tHD(1,GPT,abcd-2,0x800,0x1000)/File(x)\nBoot000B  Linux (disque 1)\tHD(1,GPT,abcd-1,0x800,0x1000)/File(x)\n'
                        printf 'Boot000C* Linux (disque 2) bis\tHD(1,GPT,abcd-3,0x800,0x1000)/File(x)\nBoot000D* Linux (disque 4)\tPciRoot(0x0)\n' ;;
                    *) echo "$*" ;;
                esac
            }

            """;
        const string Partitions = "eval \"real_$(declare -f lsblk)\"\nlsblk() { if test \"$*\" = '-nro PARTUUID'; then printf '\\nid-dev-sda1\\nid-dev-sdb1\\n'; else real_lsblk \"$@\"; fi; }\n";
        using var trial = new LinuxStepTrial();
        const string Entries = "NTL_LOADER=/EFI/debian/shimx64.efi\nntl_raid_entries /dev/sda1 /dev/sdb1";
        Assert.Equal("-q -B -b 000A\n-q -B -b 000B\n", Run(trial, Entries, Firmware + Partitions));

        // Sans la liste des partitions, rien n'est retiré.
        Assert.Equal(string.Empty, Run(trial, Entries, Firmware));
    }

    /// <summary>dracut attend chaque volume du poste, sauf si la distribution l'en empêche déjà.</summary>
    [Theory]
    [InlineData("hostonly=\"yes\"\nhostonly_cmdline=\"yes\"\n", true)]
    [InlineData("hostonly=\"yes\"\nhostonly_cmdline=\"no\"", false)]
    public void Initramfs_does_not_wait_for_a_missing_disk(string settings, bool isWritten)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial().WithFile("/usr/lib/dracut/dracut.conf.d/01-dist.conf", settings).WithFile("/etc/dracut.conf.d/00-autre.conf", "hostonly_cmdline=\"yes\"\n");
        const string Tools = "HAS=dracut\nntl_initramfs_all() { echo initramfs; }\n";
        Assert.Equal(isWritten ? "initramfs\n" : string.Empty, Run(trial, "ntl_raid_dracut", Tools));
        Assert.Equal(string.Empty, Run(trial, "ntl_raid_dracut", Tools));
        Assert.Equal(isWritten, File.Exists(trial.In("/etc/dracut.conf.d/60-ntlike-raid.conf")));
        if (isWritten)
        {
            Assert.Equal("hostonly_cmdline=\"no\"\nkernel_cmdline+=\" rd.auto=1 \"\n", trial.Read("/etc/dracut.conf.d/60-ntlike-raid.conf"));
        }
    }

    /// <summary>L'initramfs n'ouvre que les volumes chiffrés du système : rd.auto demanderait la phrase de passe de chaque disque chiffré du poste.</summary>
    [Fact]
    public void Initramfs_opens_only_the_volumes_of_the_system()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial().WithFile("/etc/dracut.conf", "hostonly_cmdline=\"yes\"\n").WithFile("/etc/fstab", "UUID=1 / ext4 defaults 0 1\nUUID=echange none swap sw 0 0\n/dev/sdz1 swap swap sw 0 0\n");
        Run(trial, "ntl_raid_dracut", "HAS=dracut LUKS=1\nntl_initramfs_all() { :; }\n");
        Assert.Equal(
            "hostonly_cmdline=\"no\"\nkernel_cmdline+=\" rd.auto=1 rd.luks.uuid=luks-id/dev/dm-9 rd.luks.uuid=luks-id/dev/md127 \"\n",
            trial.Read("/etc/dracut.conf.d/60-ntlike-raid.conf"));
    }

    /// <summary>En BIOS, le GRUB de SUSE va sur chaque disque, puis chaque mise à jour le suit.</summary>
    [Fact]
    public void Bios_loader_of_suse_goes_to_every_disk()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial().WithFile("/etc/default/grub_installdevice", "/dev/sda\nactivate\ngeneric_mbr\n");
        const string Tools = "HAS=grub2-install\nNTL_FAMILY=suse\ngrub2-install() { echo \"$*\"; }\nreadlink() { echo \"$2\"; }\n";
        Assert.Equal("--target=i386-pc --force --skip-fs-probe /dev/sdb\n", Run(trial, "ntl_raid_bios /dev/sda /dev/sdb", Tools));
        Assert.Equal("/dev/sda\nactivate\ngeneric_mbr\n/dev/sdb\n", trial.Read("/etc/default/grub_installdevice"));
        Assert.Equal(string.Empty, Run(trial, "ntl_raid_bios /dev/sda /dev/sdb", Tools));
    }

    /// <summary>Les profils de SUSE montent la partition EFI du premier disque même en BIOS : sans ce disque, le poste démarre quand même.</summary>
    [Fact]
    public void Efi_partition_is_optional_in_bios_too()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial().WithFile("/etc/fstab", "UUID=1 / ext4 defaults 0 1\nUUID=ABCD-1234 /boot/efi vfat utf8 0 2\n");
        Assert.Equal(string.Empty, Run(trial, "ntl_raid_boot\nntl_raid_boot", Bios));
        Assert.Equal("UUID=1 / ext4 defaults 0 1\nUUID=ABCD-1234 /boot/efi vfat utf8,nofail 0 2\n", trial.Read("/etc/fstab"));
        Assert.False(File.Exists(trial.In("/etc/systemd/system/ntlike-efi.service")));
    }

    /// <summary>SUSE signe des fichiers sans l'architecture dans leur nom : son « grubx64.efi » serait refusé par Secure Boot.</summary>
    [Fact]
    public void Removable_loader_is_the_signed_one()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        foreach (var name in new[] { "grubx64.efi", "shim.efi", "grub.efi", "MokManager.efi", "grub.cfg" })
        {
            trial.WithFile("/boot/efi/EFI/opensuse/" + name, name);
        }

        const string Removable = "NTL_ID=opensuse-leap NTL_FAMILY=suse\nntl_boot_removable";
        Assert.Equal(string.Empty, Run(trial, Removable));
        Assert.Equal("shim.efi", trial.Read("/boot/efi/EFI/BOOT/BOOTX64.EFI"));
        Assert.Equal(["BOOTX64.EFI", "MokManager.efi", "grub.cfg", "grub.efi"], Directory.GetFiles(trial.In("/boot/efi/EFI/BOOT")).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        // Le chargeur de secours d'openSUSE relance celui de son dossier : il reste.
        trial.WithFile("/boot/efi/EFI/BOOT/fallback.efi").WithFile("/boot/efi/EFI/BOOT/BOOTX64.EFI", "openSUSE");
        Run(trial, Removable);
        Assert.Equal("openSUSE", trial.Read("/boot/efi/EFI/BOOT/BOOTX64.EFI"));
    }

    /// <summary>
    /// grub-install d'Arch s'arrête sur une partition EFI en RAID quand il doit la nommer au micrologiciel, et l'initramfs n'y démarre pas un RAID incomplet.
    /// </summary>
    [Fact]
    public void Arch_starts_from_a_raid()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial().WithFile("/etc/default/grub", "GRUB_CMDLINE_LINUX=\"\"\n");
        var (code, text) = LinuxStepTrial.Bash($$"""
            arch-chroot() { shift; echo "$*"; }
            ls() { echo root; }
            mdadm() { echo 'ARRAY /dev/md/root metadata=1.2 spares=1 UUID=1'; }
            findmnt() { echo '{{trial.Root}}/boot/efi'; }
            {{LinuxShell.Template("install/archinstall.sh")}}
            NTL_LUKS='' NTL_PVS='' NTL_KEEPS='' NTL_EFI=1 NTL_RAID=1 NTL_DISKS='/dev/sda /dev/sdb'
            ntl_arch_boot '{{trial.Root}}' ''
            NTL_RAID=''
            ntl_arch_boot '{{trial.Root}}' ''
            """);
        Assert.Equal(0, code);
        Assert.Equal(
            ["grub-install --target=x86_64-efi --efi-directory=/boot/efi --bootloader-id=arch --no-nvram", "grub-install --target=x86_64-efi --efi-directory=/boot/efi --bootloader-id=arch"],
            text.Split('\n').Where(l => l.StartsWith("grub-install", StringComparison.Ordinal)));
        Assert.Contains("block mdadm_udev ntlike-raid filesystems", trial.Read("/etc/mkinitcpio.conf.d/ntlike.conf"), StringComparison.Ordinal);
        Assert.Equal(
            "/usr/lib/systemd/system/mdadm-last-resort@.timer\n/usr/lib/systemd/system/mdadm-last-resort@.service\n",
            LinuxStepTrial.Bash($"add_file() {{ echo \"$1\"; }}\n. '{trial.In("/etc/initcpio/install/ntlike-raid")}'\nbuild").Text);
    }

    /// <summary>La partition EFI d'un RAID d'Arch garde le type que cherchent les micrologiciels ; les autres membres ont celui d'un RAID.</summary>
    [Fact]
    public void Arch_efi_members_keep_their_type()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var (code, text) = LinuxStepTrial.Bash($$"""
            {{LinuxShell.Template("install/storage.sh")}}
            ntl_storage_new() { echo "$*"; NTL_PART=$1x; }
            ntl_storage_format() { :; }
            mdadm() { :; }
            udevadm() { :; }
            NTL_DISKS='/dev/sda /dev/sdb' NTL_EFI=1 NTL_KEEPS=''
            ntl_storage_volume efi /boot/efi 512 vfat 1 '' 1 '' '' '' '' efi
            ntl_storage_volume data / '' ext4 1 '' 1 '' '' '' '' root
            """);
        Assert.Equal((0, "/dev/sda 512 ef00 efi\n/dev/sdb 512 ef00 efi\n/dev/sda  fd00 root\n/dev/sdb  fd00 root\n"), (code, text));
    }
}
