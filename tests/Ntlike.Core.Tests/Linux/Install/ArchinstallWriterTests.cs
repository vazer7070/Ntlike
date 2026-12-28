using System.Text.Json.Nodes;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Install;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Tests.Linux.Install.LinuxAnswerTexts;

namespace Ntlike.Core.Tests.Linux.Install;

public sealed class ArchinstallWriterTests
{
    private static string Script(Action<LinuxOptions> change) => Content(LinuxSamples.Arch(), change).Files.Single(f => f.Path == "ntlike/auto.sh").Content!;

    [Fact]
    public void Answers_hold_the_preset()
    {
        var root = JsonNode.Parse(Of(LinuxSamples.Arch(), o =>
        {
            Account(o);
            o.Identity.HostName = "poste";
            o.Identity.Language = "fr_FR.UTF-8";
            o.Identity.KeyboardLayout = "fr";
            o.Install.Variant = "gnome";
            o.Install.FileSystem = "btrfs";
        }))!;
        Assert.Equal("poste", (string?)root["hostname"]);
        Assert.Equal("fr_FR.UTF-8", (string?)root["locale_config"]!["sys_lang"]);
        Assert.Equal("pre_mounted_config", (string?)root["disk_config"]!["config_type"]);
        Assert.Equal("GNOME", (string?)root["profile_config"]!["profile"]!["details"]![0]);
        Assert.Equal(["grub", "efibootmgr", "dosfstools", "btrfs-progs"], root["packages"]!.AsArray().Select(p => (string?)p));
        Assert.StartsWith("$6$", (string?)root["users"]![0]!["enc_password"]);
    }

    /// <summary>gpasswd arrêterait archinstall sur un groupe absent : l'étape de NTLike les crée.</summary>
    [Fact]
    public void Groups_are_left_to_the_step_that_creates_them()
    {
        void Change(LinuxOptions o)
        {
            Account(o);
            o.Install.Enabled = true;
            o.Identity.Accounts[0].Groups.Add("docker");
        }

        var user = JsonNode.Parse(Of(LinuxSamples.Arch(), Change))!["users"]![0]!;
        Assert.Empty(user["groups"]!.AsArray());
        Assert.DoesNotContain("docker", Of(LinuxSamples.Leap15(), Change), StringComparison.Ordinal);
        Assert.All(new[] { LinuxSamples.Arch(), LinuxSamples.Leap15() }, image => Assert.Contains(
            LinuxPlans.Steps(new LinuxIdentityModule(), Change, image), s => s.Name == "accounts" && s.Body.Contains("ntl_identity_member 'paul' 'docker'", StringComparison.Ordinal)));
    }

    /// <summary>archinstall n'a pas d'assistant de premier démarrage : le compte du preset reste, avec un avertissement.</summary>
    [Fact]
    public void Account_is_kept_without_an_assistant()
    {
        Assert.Equal("paul", (string?)JsonNode.Parse(Of(LinuxSamples.Arch(), o => { Account(o); o.Install.Oem = true; }))!["users"]![0]!["username"]);
        Assert.Null(JsonNode.Parse(Of(LinuxSamples.Leap16(), o => { Account(o); o.Install.Oem = true; }))!["user"]);
        var issues = LinuxStepTrial.Plan(o => { o.Install.Enabled = true; o.Install.Oem = true; }, LinuxSamples.Arch()).Issues;
        Assert.Contains(issues, i => i.Code == "NTL-LINS-131");
        Assert.Contains(issues, i => i.Code == "NTL-LINS-113");
    }

    /// <summary>archinstall n'active que l'écran de connexion que nomment ses réponses.</summary>
    [Theory]
    [InlineData("gnome", null, "gdm")]
    [InlineData("kde", null, "sddm")]
    [InlineData("Desktop:Budgie,GNOME", null, "lightdm-slick-greeter")]
    [InlineData("Desktop:xfce", null, "lightdm-gtk-greeter")]
    [InlineData("cosmic", null, "cosmic-greeter")]
    [InlineData("gnome", "kde", "sddm")]
    [InlineData("gnome", "sway", "gdm")]
    [InlineData("Absent", null, null)]
    [InlineData("server", null, null)]
    [InlineData("xorg", null, null)]
    public void Login_screen_is_the_one_of_the_first_desktop(string variant, string? environment, string? greeter)
    {
        var profile = JsonNode.Parse(Of(LinuxSamples.Arch(), o =>
        {
            Account(o);
            o.Install.Variant = variant;
            o.Desktop.Environment = environment;
        }))!["profile_config"]!;
        Assert.Equal(greeter, (string?)profile["greeter"]);
    }

    /// <summary>archinstall 3.0.9 s'arrête sur un écran de connexion dont il ignore le nom.</summary>
    [Fact]
    public void Old_images_do_not_receive_a_login_screen_they_ignore()
    {
        var root = JsonNode.Parse(Of(LinuxSamples.Arch() with { Version = "2025.08.01" }, o => { Account(o); o.Install.Variant = "cosmic"; }))!;
        Assert.Null(root["profile_config"]!["greeter"]);
    }

    [Fact]
    public void Script_prepares_the_disks_then_installs()
    {
        var text = Script(o =>
        {
            o.Install.MoreDisks.Add("ssd");
            o.Install.Raid = LinuxRaid.Raid1;
            o.Install.DiskPassphrase = Plain("l'accès");
            o.Install.VolumeGroup = "vg0";
        });
        Assert.Contains("NTL_KEEPS='' NTL_RAID=1\n", text);
        Assert.Contains("NTL_PASSPHRASE='l'\\''accès'\n", text);
        var clear = text.IndexOf("\nntl_storage_clear\n", StringComparison.Ordinal);
        var group = text.IndexOf("\nntl_storage_group 'vg0'\n", StringComparison.Ordinal);
        var mount = text.IndexOf("\nntl_storage_mount /mnt\n", StringComparison.Ordinal);
        var install = text.IndexOf("\narchinstall --config \"$config\" --silent", StringComparison.Ordinal);
        Assert.True(clear > 0 && clear < group && group < mount && mount < install, $"{clear} {group} {mount} {install}");
        Assert.EndsWith("umount -R $root\nreboot\n", text);
    }

    [Fact]
    public void Kept_partitions_erase_nothing()
    {
        var text = Script(o =>
        {
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.Add(new() { Mount = "/", Device = "5" });
            o.Install.Partitions.Add(new() { Mount = "/home", Device = "6", Keep = true });
        });
        Assert.DoesNotContain("\nntl_storage_clear\n", text, StringComparison.Ordinal);
        Assert.Contains("ntl_storage_volume 'data' '/home' '' 'ext4' '' '' '1' '6' '1'", text);
    }

    [Fact]
    public void Volumes_without_a_size_share_what_the_others_leave()
    {
        var text = Script(o =>
        {
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.VolumeGroup = "vg0";
            o.Install.MoreDisks.Add("hdd");
            o.Install.Partitions.Add(new() { Mount = "/" });
            o.Install.Partitions.Add(new() { Mount = "/var" });
            o.Install.Partitions.Add(new() { Mount = "/srv", Megabytes = 3000, Disk = 2 });
            o.Install.Partitions.Add(new() { Mount = "/x", Lvm = false });
            o.Install.Partitions.Add(new() { Mount = "/y", Lvm = false });
        });
        Assert.Contains("ntl_storage_volume 'data' '/x' '/3' ", text);
        Assert.Contains("ntl_storage_volume 'data' '/y' '/2' ", text);
        Assert.Equal(["'/srv' '3000'", "'/' '/2'", "'/var' ''"], text.Split('\n').Where(l => l.StartsWith("ntl_storage_logical '", StringComparison.Ordinal)).Select(l => string.Join(' ', l.Split(' ')[1..3])));
    }

    /// <summary>archinstall attend l'heure du réseau sans fin : une minute, puis « --skip-ntp » s'il le connaît.</summary>
    [Theory]
    [InlineData("yes", true, "")]
    [InlineData("no", true, "--skip-ntp")]
    [InlineData("no", false, "")]
    public void Time_is_waited_for_one_minute(string state, bool isKnown, string expected)
    {
        var script = Script(o => o.Identity.TimeServers.AddRange(["ntp.exemple.fr", "10.0.0.1"]));
        Assert.Contains("\nntl_arch_time 'ntp.exemple.fr' '10.0.0.1'\narchinstall --config \"$config\" --silent $NTL_SKIP || code=$?\n", script, StringComparison.Ordinal);
        Assert.Contains("\nntl_arch_time\n", Script(o => o.Install.AnswerFile = "/reponses/auto.json"), StringComparison.Ordinal);
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        var functions = LinuxShell.Template("install/archinstall.sh").Replace("/etc/systemd", trial.In("/etc/systemd"), StringComparison.Ordinal);
        var (code, text) = LinuxStepTrial.Bash($$"""
            sleep() { waited=$((waited + $1)); }
            timedatectl() { echo {{state}}; }
            systemctl() { echo "$*"; }
            archinstall() { echo "usage: archinstall {{(isKnown ? "[--skip-ntp]" : "[--silent]")}}"; }
            {{functions}}
            waited=0
            ntl_arch_time ntp.exemple.fr 10.0.0.1
            echo "$waited $NTL_SKIP"
            """);
        Assert.Equal(0, code);
        Assert.StartsWith("restart systemd-timesyncd\n", text, StringComparison.Ordinal);
        Assert.EndsWith($"{(state == "yes" ? 0 : 60)} {expected}\n", text, StringComparison.Ordinal);
        Assert.Equal(state == "no", text.Contains("le poste garde son heure", StringComparison.Ordinal));
        Assert.Equal("[Time]\nNTP=ntp.exemple.fr 10.0.0.1\n", trial.Read("/etc/systemd/timesyncd.conf.d/ntlike.conf"));
    }

    /// <summary>
    /// Restes d'une installation précédente : le RAID est vidé avant d'être arrêté, sinon son groupe LVM revient avec un RAID refait à la même place ;
    /// un groupe du même nom sur un disque non choisi ne bloque pas le nouveau.
    /// </summary>
    [Fact]
    public void Remains_of_a_previous_installation_do_not_stop_the_new_one()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        // Les motifs du shell sont évalués dans un répertoire contrôlé, même si le serveur de test a un /dev/sda.
        using var trial = new LinuxStepTrial();
        foreach (var device in new[] { "sda", "sda1", "sda12", "sda1-extra", "sdaa", "sdaa1", "sdb", "nvme0n1", "nvme0n1p1", "nvme0n10", "nvme0n10p1" })
        {
            trial.WithFile("/dev/" + device);
        }

        var (code, text) = LinuxStepTrial.Bash($$"""
            cd {{LinuxShell.Quote(trial.Root)}} || exit 1
            export LC_ALL=C
            for tool in vgchange mdadm sgdisk; do eval "$tool() { trace $tool \"\$@\"; }"; done
            trace() { echo "$*" >&3; }
            wipefs() { trace wipefs "$@"; }
            udevadm() { :; }
            lsblk() { printf '%s\n' 'dev/sda disk' 'dev/sda1 part' 'dev/md127 raid1' 'dev/mapper/system-root lvm' 'dev/sdb disk' 'dev/sdb1 part' 'dev/md127 raid1'; }
            vgs() { case $1 in system | system-2) return 0 ;; *) return 5 ;; esac; }
            vgcreate() { trace vgcreate "$@"; }
            exec 3>&1
            {{LinuxShell.Template("install/storage.sh")}}
            NTL_DISKS='dev/sda dev/sdb dev/nvme0n1' NTL_PVS=' dev/sda1'
            ntl_storage_clear
            ntl_storage_group system
            ntl_storage_group donnees
            echo "$NTL_GROUP"
            """);
        Assert.Equal(0, code);
        Assert.StartsWith("vgchange -an\nwipefs -af dev/md127\nmdadm --stop --scan\n", text, StringComparison.Ordinal);
        Assert.Equal(
            ["dev/md127", "dev/sda1", "dev/sda12", "dev/sda", "dev/sdb", "dev/nvme0n1p1", "dev/nvme0n1"],
            text.Split('\n').Where(line => line.StartsWith("wipefs -af ", StringComparison.Ordinal)).Select(line => line["wipefs -af ".Length..]));
        Assert.EndsWith("vgcreate system-3 dev/sda1\nvgcreate donnees dev/sda1\ndonnees\n", text, StringComparison.Ordinal);
    }

    /// <summary>« mkfs.xfs » s'arrête sur une étiquette de plus de 12 octets, une fois le disque effacé.</summary>
    [Theory]
    [InlineData("xfs", "donnees-utilisateurs", "donnees-util")]
    [InlineData("xfs", "donnéesdupo", "donnéesdupo")]
    [InlineData("xfs", "donnéesduposte", "donnéesdupo")]
    [InlineData("ext4", "donnees-utilisateurs", "donnees-utilisat")]
    [InlineData("btrfs", "donnees-utilisateurs", "donnees-utilisateurs")]
    public void Label_fits_its_file_system(string system, string label, string expected)
    {
        void Change(LinuxOptions o)
        {
            Account(o);
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.AddRange([new() { Mount = "/" }, new() { Mount = "/data", Megabytes = 9000, FileSystem = system, Label = label }]);
        }

        Assert.Contains($"ntl_storage_volume 'data' '/data' '9000' '{system}' '' '' '1' '' '' '{expected}' ", Script(Change), StringComparison.Ordinal);
        Assert.Contains($"\"label\": \"{expected}\"", System.Text.RegularExpressions.Regex.Unescape(Of(LinuxSamples.Leap16(), Change)), StringComparison.Ordinal);
        Assert.Contains($"<label>{expected}</label>", Of(LinuxSamples.Leap15(), Change), StringComparison.Ordinal);
    }

    [Fact]
    public void Own_answers_keep_their_disks()
    {
        var text = Script(o => o.Install.AnswerFile = "/reponses/auto.json");
        Assert.DoesNotContain("ntl_storage", text, StringComparison.Ordinal);
        Assert.Contains("archinstall --config", text);
    }
}
