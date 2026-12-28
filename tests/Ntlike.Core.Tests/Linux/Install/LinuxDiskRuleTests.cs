using System.Diagnostics;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Install;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Tests.Linux.Install.LinuxAnswerTexts;

namespace Ntlike.Core.Tests.Linux.Install;

/// <summary>
/// Une règle de disque, lue sur le même poste par <c>disks.sh</c>, par la commande de partman et par <c>storage.py</c> : même disque, jamais le support.
/// Les commandes sont les vraies ; <c>lsblk</c>, <c>udevadm</c>, <c>list-devices</c>, sysfs et <c>/proc/mounts</c> sont faux.
/// </summary>
public sealed class LinuxDiskRuleTests
{
    /// <summary>Clé, disque à plateaux, SSD, deux NVMe de même taille, lecteur de cartes vide.</summary>
    private static readonly (string Name, long Size, int Rota, string Serial, string Link)[] Disks =
    [
        ("sda", 4_000_000_000, 1, "SanDisk_Cruzer_4C53", "usb-SanDisk_Cruzer_4C53-0:0"),
        ("sdb", 500_000_000_000, 1, "WDC_WD5000_WX11", "ata-WDC_WD5000_WX11"),
        ("sdc", 250_000_000_000, 0, "KINGSTON SA400 50026B", "ata-KINGSTON_SA400_50026B"),
        ("nvme10n1", 100_000_000_000, 0, "NVME_DIX", "nvme-DIX"),
        ("nvme2n1", 100_000_000_000, 0, "NVME_DEUX", "nvme-DEUX"),
        ("sdd", 0, 1, "LECTEUR", "usb-LECTEUR"),
    ];

    public static TheoryData<string, string, string?> Rules()
    {
        var data = new TheoryData<string, string, string?>();
        foreach (var medium in new[] { "partition", "disque", "mappeur", "boucle" })
        {
            foreach (var (rule, disk) in new[]
            {
                ("largest", "sdb"), ("smallest", "nvme10n1"), ("ssd", "sdc"), ("hdd", "sdb"), ("first", "nvme2n1"), ("/dev/sd*", "sdb"), ("/dev/disk/by-id/ata-K*", "sdc"),
                ("kingston", null), ("KINGSTON SA400", "sdc"), ("/dev/nvme*", "nvme2n1"), ("Cruzer", null), ("/dev/disk/by-id/usb-*", null), ("LECTEUR", null),
            })
            {
                data.Add(medium, rule, disk);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Rules))]
    public void Every_installer_reads_a_rule_the_same_way(string medium, string rule, string? expected)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var options = new LinuxInstallOptions { Disk = rule };
        using var machine = new Machine(medium);
        var path = expected is null ? null : "/dev/" + expected;

        var shell = machine.Run("bash", LinuxDiskShell.Choose(LinuxStorage.Of(options), erase: false) + "echo \"=$*\"\n");
        Assert.Equal((0, path ?? string.Empty), (shell.Code, shell.Text.TrimEnd('\n').Split('=')[1]));

        var partman = machine.Run("sh", PreseedStorage.Command(LinuxStorage.Of(options), setsBootloader: false, raid: null));
        Assert.Equal((path is null ? 1 : 0, $"partman-auto/disk={path ?? "/dev/none"}\n"), (partman.Code, partman.Text));

        foreach (var fileSystem in new[] { "ext4", "xfs" })
        {
            var answers = machine.Write("auto.yaml", Alone(LinuxSamples.UbuntuServer(), o => { Account(o); (o.Install.Disk, o.Install.FileSystem) = (rule, fileSystem); }));
            var command = (string)Yaml(File.ReadAllText(answers))["early-commands"]!.AsArray()[^1]!;
            var python = machine.Run("sh", "python3 -c 'import yaml' 2>/dev/null || exit 77\n" + command.Replace("/autoinstall.yaml", answers, StringComparison.Ordinal));
            if (python.Code == 77)
            {
                // Une machine sans PyYAML ne peut pas faire cet essai.
                return;
            }

            Assert.True(python.Code == (path is null ? 1 : 0), python.Errors);
            if (path is null)
            {
                Assert.Contains("aucun disque pour la règle", python.Errors, StringComparison.Ordinal);
                continue;
            }

            var storage = Yaml(File.ReadAllText(answers))["storage"]!;
            Assert.Null(storage["ntlike"]);
            Assert.Equal(path, (string?)(fileSystem == "ext4" ? storage["layout"]!["match"]!["path"] : storage["config"]![0]!["path"]));
        }
    }

    /// <summary>Les autres disques d'un RAID ou d'un groupe suivent les mêmes règles, et aucun n'est pris deux fois.</summary>
    [Fact]
    public void Other_disks_are_never_the_medium()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var options = new LinuxInstallOptions { Disk = "smallest", Raid = LinuxRaid.Raid1, MoreDisks = { "first", "hdd", "/dev/sdc" } };
        using var machine = new Machine("partition");
        Assert.EndsWith("=/dev/nvme10n1 /dev/nvme2n1 /dev/sdb /dev/sdc\n", machine.Run("bash", LinuxDiskShell.Choose(LinuxStorage.Of(options), erase: false) + "echo \"=$*\"\n").Text, StringComparison.Ordinal);
        Assert.Contains(
            "partman-auto/disk=/dev/nvme10n1 /dev/nvme2n1 /dev/sdb /dev/sdc\n", machine.Run("sh", PreseedStorage.Command(LinuxStorage.Of(options), setsBootloader: false, raid: "@1@1#@2@1 .")).Text, StringComparison.Ordinal);

        var answers = machine.Write("auto.yaml", Alone(LinuxSamples.UbuntuServer(), o => { Account(o); (o.Install.Disk, o.Install.Raid) = (options.Disk, options.Raid); o.Install.MoreDisks.AddRange(options.MoreDisks); }));
        var command = (string)Yaml(File.ReadAllText(answers))["early-commands"]!.AsArray()[^1]!;
        var python = machine.Run("sh", "python3 -c 'import yaml' 2>/dev/null || exit 77\n" + command.Replace("/autoinstall.yaml", answers, StringComparison.Ordinal));
        if (python.Code != 77)
        {
            Assert.Equal((0, string.Empty), (python.Code, python.Errors));
            Assert.Equal(
                ["/dev/nvme10n1", "/dev/nvme2n1", "/dev/sdb", "/dev/sdc"],
                Yaml(File.ReadAllText(answers))["storage"]!["config"]!.AsArray().Where(a => (string?)a!["type"] == "disk").Select(a => (string?)a!["path"]));
        }
    }

    /// <summary>Poste d'essai : faux programmes devant le PATH, faux <c>/sys</c> et <c>/proc</c>.</summary>
    private sealed class Machine : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("ntlike-disques-").FullName;

        /// <param name="medium">Ce qui est monté sur <c>/cdrom</c> : une partition de la clé, la clé entière, un volume device-mapper, ou une image posée sur elle.</param>
        public Machine(string medium)
        {
            foreach (var disk in Disks)
            {
                var device = $"sys/devices/{disk.Name}";
                Write($"{device}/size", $"{disk.Size / 512}\n");
                Write($"{device}/ro", "0\n");
                Write($"{device}/queue/rotational", $"{disk.Rota}\n");
                Write($"{device}/device/model", "MODELE\n");
                Write($"{device}/{disk.Name}1/partition", "1\n");
                Link($"sys/block/{disk.Name}", device);
                Link($"sys/class/block/{disk.Name}", device);
                Link($"sys/class/block/{disk.Name}1", $"{device}/{disk.Name}1");
            }

            foreach (var name in new[] { "dm-0", "loop0" })
            {
                Directory.CreateDirectory(Path.Combine(_folder, "sys/devices", name, "slaves"));
                Link($"sys/class/block/{name}", "sys/devices/" + name);
            }

            Link("sys/devices/dm-0/slaves/sda1", "sys/devices/sda/sda1");
            var mounts = medium switch
            {
                "partition" => "/dev/sda1 /cdrom iso9660 ro 0 0\n",
                "disque" => "/dev/sda /cdrom iso9660 ro 0 0\n",
                "mappeur" => "/dev/dm-0 /cdrom iso9660 ro 0 0\n",
                _ => "/dev/sda1 /isodevice vfat rw 0 0\n/dev/loop0 /cdrom iso9660 ro 0 0\n",
            };
            Write("proc/mounts", "sysfs /sys sysfs rw 0 0\nudev /dev devtmpfs rw 0 0\n" + mounts);

            var tree = medium switch
            {
                "partition" => Item("sda1", "part", "/cdrom"),
                "mappeur" => Item("sda1", "part", null, Item("dm-0", "dm", "/cdrom")),
                "boucle" => Item("sda1", "part", "/isodevice"),
                _ => Item("sda1", "part", null),
            };
            var json = string.Join(',', Disks.Select(d => d.Name == "sda" ? Item("sda", "disk", medium == "disque" ? "/cdrom" : null, tree) : Item(d.Name, "disk", null, Item(d.Name + "1", "part", null))))
                + (medium == "boucle" ? "," + Item("loop0", "loop", "/cdrom") : string.Empty);
            Tool("lsblk", $$"""
                case "$*" in
                    *-J*) echo '{"blockdevices":[{{json}}]}' ;;
                    *MOUNTPOINT*) case $* in */dev/sda) printf '\n{{(medium == "boucle" ? "/isodevice" : "/cdrom")}}\n' ;; esac ;;
                    *MODEL* | *SERIAL*) echo MODELE ;;
                    *) printf '%s\n' {{string.Join(' ', Disks.Select(d => $"'/dev/{d.Name} {d.Size} {d.Rota} 0 disk'"))}} '/dev/loop0 900000000 0 1 loop' ;;
                esac
                """);
            Tool("udevadm", $"case \"$*\" in\n{string.Concat(Disks.Select(d => $"*symlink*root*/dev/{d.Name}) echo /dev/disk/by-id/{d.Link} ;;\n*symlink*/dev/{d.Name}) echo disk/by-id/{d.Link} ;;\n*/dev/{d.Name}) echo 'ID_SERIAL={d.Serial}' ;;\n"))}esac");
            Tool("list-devices", "printf '/dev/%s\\n' " + string.Join(' ', Disks.Select(d => d.Name)));
            Tool("debconf-set", "printf '%s=%s\\n' \"$1\" \"$2\"");
        }

        public string Write(string path, string content)
        {
            var full = Path.Combine(_folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            return full;
        }

        /// <summary>Lance un script dont <c>/sys</c> et <c>/proc/mounts</c> sont ceux du poste d'essai.</summary>
        public (int Code, string Text, string Errors) Run(string program, string script)
        {
            var file = Write("script", script.Replace("/sys/", $"{_folder}/sys/", StringComparison.Ordinal).Replace("/proc/mounts", $"{_folder}/proc/mounts", StringComparison.Ordinal));
            using var process = Process.Start(new ProcessStartInfo(program, [file])
            {
                RedirectStandardOutput = true, RedirectStandardError = true, Environment = { ["PATH"] = $"{_folder}/bin:/usr/bin:/bin" },
            })!;
            var errors = process.StandardError.ReadToEndAsync();
            var text = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, text, errors.GetAwaiter().GetResult());
        }

        public void Dispose() => TestFolder.Delete(_folder);

        private static string Item(string name, string type, string? mount, string? child = null)
        {
            var disk = Disks.FirstOrDefault(d => d.Name == name);
            return $$"""{"name":"/dev/{{name}}","type":"{{type}}","size":{{disk.Size}},"rota":{{(disk.Rota == 1 ? "true" : "false")}},"ro":false,"mountpoint":{{(mount is null ? "null" : $"\"{mount}\"")}}{{(child is null ? string.Empty : $",\"children\":[{child}]")}}}""";
        }

        private void Link(string link, string target)
        {
            var full = Path.Combine(_folder, link);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.CreateSymbolicLink(full, Path.Combine(_folder, target));
        }

        private void Tool(string name, string body)
        {
            var file = Write("bin/" + name, "#!/bin/sh\n" + body.ReplaceLineEndings("\n") + "\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }
}
