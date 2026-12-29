using System.Diagnostics;
using System.Text.Json.Nodes;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Install;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Tests.Linux.Install.LinuxAnswerTexts;

namespace Ntlike.Core.Tests.Linux.Install;

public sealed class AutoinstallWriterTests
{
    [Fact]
    public void Default_installation_uses_the_whole_largest_disk()
    {
        var root = Yaml(LinuxSamples.UbuntuServer(), Account);
        Assert.Equal("""{"layout":{"name":"direct","match":{"size":"largest"}},"ntlike":{"disks":[["largest"]]}}""", root["storage"]!.ToJsonString());
        Assert.Equal("paul", (string?)root["identity"]!["username"]);
        Assert.StartsWith("$6$", (string?)root["identity"]!["password"]);
        Assert.Equal("reboot", (string?)root["shutdown"]);
        Assert.Contains("sh /cdrom/ntlike/install.sh", (string?)root["late-commands"]![0]);
        Assert.Single(root["late-commands"]!.AsArray());
        Assert.DoesNotContain("secret", Of(LinuxSamples.UbuntuServer(), Account), StringComparison.Ordinal);
    }

    [Fact]
    public void Common_settings_come_from_the_other_sections()
    {
        var root = Yaml(LinuxSamples.UbuntuServer(), o =>
        {
            Account(o);
            o.Identity.HostName = "poste";
            o.Identity.Language = "fr_FR.UTF-8";
            o.Identity.KeyboardLayout = "fr";
            o.Identity.KeyboardVariant = "oss";
            o.Identity.TimeZone = "Europe/Paris";
            o.Repositories.Mirror = "http://miroir.exemple.fr/ubuntu";
            o.Network.Proxy.Url = "proxy:3128";
            o.Network.DnsServers.Add("192.168.1.1");
            o.Network.Interfaces.Add(new() { Match = "aa:bb:cc:dd:ee:ff", Dhcp = false, Addresses = { "192.168.1.10/24" }, Gateways = { "192.168.1.1" } });
            o.Install.Variant = "Ubuntu Server (minimized)";
            o.Install.Updates = true;
            o.Install.End = LinuxInstallEnd.ShutDown;
        });
        Assert.Equal("fr_FR.UTF-8", (string?)root["locale"]);
        Assert.Equal("""{"layout":"fr","variant":"oss"}""", root["keyboard"]!.ToJsonString());
        Assert.Equal("poste", (string?)root["identity"]!["hostname"]);
        Assert.Equal("ubuntu-server-minimal", (string?)root["source"]!["id"]);
        Assert.Equal("http://proxy:3128", (string?)root["proxy"]);
        Assert.Equal("http://miroir.exemple.fr/ubuntu", (string?)root["apt"]!["mirror-selection"]!["primary"]![0]!["uri"]);
        var card = root["network"]!["ethernets"]!["ntlike0"]!;
        Assert.Equal("aa:bb:cc:dd:ee:ff", (string?)card["match"]!["macaddress"]);
        Assert.Equal("192.168.1.10/24", (string?)card["addresses"]![0]);
        Assert.Equal("192.168.1.1", (string?)card["nameservers"]!["addresses"]![0]);
        Assert.Equal("all", (string?)root["updates"]);
        Assert.Equal("poweroff", (string?)root["shutdown"]);
    }

    /// <summary>PyYAML lit « \uD83D\uDE00 » comme deux demi-caractères, et l'installeur s'arrête en les écrivant.</summary>
    [Theory]
    [InlineData("Alice \U0001F600")]
    [InlineData("a\\uD83D\\uDE00\U0001F468\u200D\U0001F4BB")]
    [InlineData("C:\\\U0001F600 \"é\"")]
    public void Characters_out_of_the_basic_plane_are_whole(string name)
    {
        var text = Of(LinuxSamples.UbuntuServer(), o => { Account(o); o.Identity.Accounts[0].FullName = name; });
        Assert.Equal(name, (string?)Yaml(text)["identity"]!["realname"]);
        var line = text.Split('\n').Single(l => l.Contains("realname", StringComparison.Ordinal));
        Assert.DoesNotMatch(@"(?<!\\)(\\\\)*\\u[dD][89aAbB]", line);
        Assert.Contains("\\U0001F", line, StringComparison.Ordinal);
    }

    /// <summary>L'installeur s'arrête sur un fuseau absent de sa liste.</summary>
    [Theory]
    [InlineData("US/Eastern", "26.04.1", "America/New_York")]
    [InlineData("Europe/Kiev", "26.04.1", "Europe/Kyiv")]
    [InlineData("Europe/Kyiv", "22.04", "Europe/Kiev")]
    [InlineData("CET", "24.04.5", "Europe/Brussels")]
    [InlineData("America/Coyhaique", "24.04", null)]
    [InlineData("Etc/GMT+5", "26.04", "Etc/GMT+5")]
    [InlineData("Europe/Pariss", "26.04", null)]
    public void Installer_receives_a_time_zone_it_lists(string zone, string version, string? expected)
    {
        var image = LinuxSamples.UbuntuServer() with { Version = version };
        Assert.Equal(expected, (string?)Yaml(image, o => { Account(o); o.Identity.TimeZone = zone; })["timezone"]);

        // Sans aucune étape de NTLike, une commande remet celui que l'installeur ignore.
        Assert.Equal(expected is null, Alone(image, o => { Account(o); o.Identity.TimeZone = zone; }).Contains($"for z in '{zone}'", StringComparison.Ordinal));
    }

    /// <summary>L'installeur s'arrête sur un clavier absent de sa liste, ou sans autant de variantes que de claviers.</summary>
    [Theory]
    [InlineData("fr,us", null, """{"layout":"fr,us","variant":","}""", false)]
    [InlineData("us", "bepo", """{"layout":"us"}""", true)]
    [InlineData("xx", null, null, true)]
    public void Installer_receives_a_keyboard_it_lists(string layout, string? variant, string? expected, bool isFixedAfter)
    {
        void Set(LinuxOptions o)
        {
            Account(o);
            (o.Identity.KeyboardLayout, o.Identity.KeyboardVariant) = (layout, variant);
        }

        Assert.Equal(expected, Yaml(LinuxSamples.UbuntuServer(), Set)["keyboard"]?.ToJsonString());
        Assert.Equal(isFixedAfter, Alone(LinuxSamples.UbuntuServer(), Set).Contains($"XKBLAYOUT=\\\"{layout}\\\"", StringComparison.Ordinal));
    }

    [Fact]
    public void Encrypted_lvm_uses_the_layout_of_the_installer()
    {
        var root = Yaml(LinuxSamples.UbuntuServer(), o =>
        {
            Account(o);
            o.Install.Layout = LinuxDiskLayout.Lvm;
            o.Install.Disk = "SAMSUNG*";
            o.Install.DiskPassphrase = Plain("phrase");
            o.Install.SwapMegabytes = 0;
        });
        Assert.Equal("""{"layout":{"name":"lvm","match":{"serial":"SAMSUNG*"},"sizing-policy":"all","password":"phrase"},"swap":{"size":"0"},"ntlike":{"disks":[["name","SAMSUNG*"]]}}""", root["storage"]!.ToJsonString());
    }

    [Fact]
    public void Partitions_become_actions_in_order()
    {
        var root = Yaml(LinuxSamples.UbuntuServer(), o =>
        {
            Account(o);
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.Add(new() { Mount = "/", FileSystem = "xfs" });
            o.Install.Partitions.Add(new() { Mount = "/home", Megabytes = 20_000, Options = "noatime", Label = "donnees" });
            o.Install.Partitions.Add(new() { Mount = "swap", Megabytes = 2048 });
        });
        var actions = root["storage"]!["config"]!.AsArray();
        Assert.Equal(["disk1", "disk1-1", "disk1-2", "disk1-3", "disk1-4", "disk1-5"], Ids(actions, "disk").Concat(Ids(actions, "partition")));
        Assert.Equal(["1M", "512M", "20000M", "2048M", "-1"], actions.Where(a => (string?)a!["type"] == "partition").Select(a => (string?)a!["size"]));
        Assert.Contains(actions, a => (string?)a!["label"] == "donnees" && (string?)a["fstype"] == "ext4");
        Assert.Contains(actions, a => (string?)a!["path"] == "/home" && (string?)a["options"] == "noatime");
        Assert.Equal("0", (string?)root["storage"]!["swap"]!["size"]);
    }

    /// <summary>Un disque par numéro : chacun garde ses partitions, celle qui prend le reste à la fin.</summary>
    [Fact]
    public void Each_disk_receives_its_partitions()
    {
        var actions = Yaml(LinuxSamples.UbuntuServer(), o =>
        {
            Account(o);
            o.Install.MoreDisks.Add("smallest");
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.Add(new() { Mount = "/" });
            o.Install.Partitions.Add(new() { Mount = "/var", Megabytes = 8000 });
            o.Install.Partitions.Add(new() { Mount = "/srv", Disk = 2 });
            o.Install.Partitions.Add(new() { Mount = "swap", Megabytes = 1000, Disk = 2 });
        })["storage"]!["config"]!.AsArray();
        Assert.Equal(["1M", "512M", "8000M", "-1"], Sizes("disk1"));
        Assert.Equal(["1000M", "-1"], Sizes("disk2"));
        Assert.Equal("format-disk2-2", (string?)Assert.Single(actions, a => (string?)a!["path"] == "/srv")!["device"]);

        IEnumerable<string?> Sizes(string disk) => actions.Where(a => (string?)a!["type"] == "partition" && (string?)a["device"] == disk).Select(a => (string?)a!["size"]);
    }

    /// <summary>Hors du groupe LVM, une partition a son propre conteneur chiffré, sur un RAID aussi.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Encrypted_partitions_out_of_the_group_have_their_container(bool isRaid)
    {
        var actions = Yaml(LinuxSamples.UbuntuServer(), o =>
        {
            Account(o);
            o.Install.DiskPassphrase = Plain("phrase");
            if (isRaid)
            {
                o.Install.MoreDisks.Add("smallest");
                o.Install.Raid = LinuxRaid.Raid1;
            }

            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.Add(new() { Mount = "/" });
            o.Install.Partitions.Add(new() { Mount = "/srv", Megabytes = 8000, Lvm = false });
            o.Install.Partitions.Add(new() { Mount = "swap", Megabytes = 1000, Lvm = false });
        })["storage"]!["config"]!.AsArray();
        var containers = actions.Where(a => (string?)a!["type"] == "dm_crypt").ToDictionary(a => (string)a!["id"]!, a => (string?)a!["volume"]);
        Assert.Equal(3, containers.Count);
        Assert.All(actions.Where(a => (string?)a!["type"] == "dm_crypt"), a => Assert.Equal("phrase", (string?)a!["key"]));
        foreach (var path in new[] { "/srv", "" })
        {
            var format = (string)Assert.Single(actions, a => (string?)a!["type"] == "mount" && (string?)a["path"] == path)!["device"]!;
            var volume = (string)Assert.Single(actions, a => (string?)a!["id"] == format)!["volume"]!;
            var partition = Assert.Single(actions, a => (string?)a!["id"] == containers[volume])!;
            Assert.Equal(path.Length > 0 ? "8000M" : "1000M", (string?)partition["size"]);
            Assert.Null(partition["flag"]);
        }
    }

    [Fact]
    public void Raid_mirrors_every_disk_and_carries_lvm()
    {
        var root = Yaml(LinuxSamples.UbuntuServer(), o =>
        {
            Account(o);
            o.Install.Layout = LinuxDiskLayout.Lvm;
            o.Install.MoreDisks.Add("largest");
            o.Install.Raid = LinuxRaid.Raid1;
            o.Install.VolumeGroup = "systeme";
        });
        var actions = root["storage"]!["config"]!.AsArray();
        Assert.Equal(["disk1", "disk2"], Ids(actions, "disk"));
        var raid = Assert.Single(actions, a => (string?)a!["type"] == "raid")!;
        Assert.Equal("1", (string?)raid["raidlevel"]);
        Assert.Equal(["disk1-raid", "disk2-raid"], raid["devices"]!.AsArray().Select(d => (string?)d));
        Assert.Equal("""["raid"]""", Assert.Single(actions, a => (string?)a!["type"] == "lvm_volgroup")!["devices"]!.ToJsonString());

        // Une seule partition EFI est montée.
        Assert.Single(actions, a => (string?)a!["path"] == "/boot/efi");
    }

    /// <summary>Subiquity trie les disques par WWN et peut prendre la clé : le programme de NTLike trouve celui de la règle, un chemin exact reste tel quel.</summary>
    [Theory]
    [InlineData("first", "", true)]
    [InlineData("/dev/sd*", "", true)]
    [InlineData("/dev/disk/by-id/ata-X", "", true)]
    [InlineData("/dev/sda", "", false)]
    [InlineData("/dev/sda", "hdd", true)]
    public void Disk_is_found_on_the_computer(string disk, string other, bool isFound)
    {
        void Set(LinuxOptions o) { Account(o); o.Install.Disk = disk; if (other.Length > 0) { o.Install.MoreDisks.Add(other); } }
        var media = Content(LinuxSamples.UbuntuServer(), Set);
        Assert.Equal(isFound, media.Files.Any(f => f.Path == "ntlike/storage.py"));
        Assert.Equal(isFound, media.Files.Single(f => f.Path == "ntlike/auto.yaml").Content!.Contains("python3 /cdrom/ntlike/storage.py /autoinstall.yaml", StringComparison.Ordinal));

        // Donné seul, le fichier porte le programme : l'image n'a rien de NTLike.
        var alone = Alone(LinuxSamples.UbuntuServer(), Set);
        Assert.Equal((isFound, false), (alone.Contains("def choose(", StringComparison.Ordinal), alone.Contains("/cdrom/ntlike/storage.py", StringComparison.Ordinal)));
    }

    [Fact]
    public void Kept_partitions_are_found_on_the_computer()
    {
        var media = Content(LinuxSamples.UbuntuServer(), o =>
        {
            Account(o);
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.Add(new() { Mount = "/", Device = "3" });
            o.Install.Partitions.Add(new() { Mount = "/home", Device = "donnees", Keep = true });
        });
        Assert.Contains(media.Files, f => f.Path == "ntlike/storage.py");
        var text = media.Files.Single(f => f.Path == "ntlike/auto.yaml").Content!;
        Assert.Contains("early-commands:", text);
        Assert.Contains("python3 /cdrom/ntlike/storage.py /autoinstall.yaml", text);
    }

    /// <summary>Un numéro vaut pour le disque du preset ; une étiquette, un UUID ou un chemin trouvent leur partition sur n'importe quel disque.</summary>
    [Fact]
    public async Task Kept_partitions_are_found_on_every_disk()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const string linux = "0fc63daf-8483-4772-8e79-3d69d8477de4";
        var tools = new Dictionary<string, string>
        {
            ["lsblk"] = """echo '{"blockdevices":[{"name":"/dev/vda","type":"disk","size":42949672960,"rota":true,"ro":false},{"name":"/dev/vdb","type":"disk","size":21474836480,"rota":true,"ro":false},{"name":"/dev/vdc","type":"disk","size":10737418240,"rota":true,"ro":false}]}'""",
            ["udevadm"] = "echo ID_SERIAL=serie",
            ["sfdisk"] = $$$"""
                case $2 in
                    /dev/vda) echo '{"partitiontable":{"label":"gpt","partitions":[{"node":"/dev/vda3","start":2048,"size":8388608,"type":"{{{linux}}}","uuid":"A3"}]}}' ;;
                    /dev/vdb) echo '{"partitiontable":{"label":"gpt","partitions":[{"node":"/dev/vdb1","start":2048,"size":8388608,"type":"{{{linux}}}","uuid":"B1"}]}}' ;;
                    *) echo '{"partitiontable":{"label":"dos","partitions":[{"node":"/dev/vdc1","start":2048,"size":2097152,"type":"83"},{"node":"/dev/vdc2","start":2099200,"size":8388608,"type":"83"}]}}' ;;
                esac
                """,
            ["blkid"] = "echo TYPE=ext4; case $4 in /dev/vdb1) echo LABEL=DONNEES ;; esac",
        };
        var folder = Directory.CreateTempSubdirectory("ntlike-storage-").FullName;
        try
        {
            await Tools(folder, tools);
            var answers = Path.Combine(folder, "auto.yaml");
            await File.WriteAllTextAsync(answers, Of(LinuxSamples.UbuntuServer(), o =>
            {
                Account(o);
                o.Install.Layout = LinuxDiskLayout.Custom;
                o.Install.Partitions.Add(new() { Mount = "/", Megabytes = 20000 });
                o.Install.Partitions.Add(new() { Mount = "/home", Device = "donnees", Keep = true });
                o.Install.Partitions.Add(new() { Mount = "/srv", Device = "/dev/vdc2" });
                o.Install.Partitions.Add(new() { Mount = "/var", Device = "3" });
            }));
            var script = Path.Combine(folder, "storage.py");
            await File.WriteAllTextAsync(script, LinuxShell.Template("install/storage.py"));
            // Une machine sans PyYAML ne peut pas faire cet essai.
            const string command = "export PATH=\"$1:$PATH\"; python3 -c 'import yaml' 2>/dev/null || exit 77; python3 \"$1/storage.py\" \"$1/auto.yaml\"";
            using var process = Process.Start(new ProcessStartInfo("bash", ["-c", command, "bash", folder]) { RedirectStandardError = true })!;
            var errors = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode == 77)
            {
                return;
            }

            Assert.Equal((0, string.Empty), (process.ExitCode, errors));
            var actions = Yaml(await File.ReadAllTextAsync(answers))["storage"]!["config"]!.AsArray();
            var disks = actions.Where(a => (string?)a!["type"] == "disk").ToDictionary(a => (string)a!["id"]!, a => (string)a!["path"]!);
            var formats = actions.Where(a => (string?)a!["type"] == "format").ToDictionary(a => (string)a!["id"]!, a => (string)a!["volume"]!);
            var partitions = actions.Where(a => (string?)a!["type"] == "partition").ToDictionary(a => (string)a!["id"]!, a => $"{disks[(string)a!["device"]!]} {a["number"]} {a["preserve"]}");
            Assert.Equal(
                ["/ /dev/vda 2 false", "/home /dev/vdb 1 true", "/srv /dev/vdc 2 true", "/var /dev/vda 3 true"],
                actions.Where(a => (string?)a!["type"] == "mount" && (string?)a["path"] != "/boot/efi").Select(a => $"{a!["path"]} {partitions[formats[(string)a["device"]!]]}").Order(StringComparer.Ordinal));
            // Ce qui reste du troisième disque est gardé.
            Assert.Contains("/dev/vdc 1 true", partitions.Values);
        }
        finally
        {
            TestFolder.Delete(folder);
        }
    }

    /// <summary>curtin ne sait pas formater « zfs » : la disposition de l'installeur sur un disque seul, même s'il n'en suit pas tous les réglages.</summary>
    [Fact]
    public void Zfs_on_one_disk_keeps_the_layout_of_the_installer()
    {
        foreach (var set in new Action<LinuxInstallOptions>[] { _ => { }, i => i.EfiMegabytes = 1024, i => i.SwapMegabytes = 0, i => i.Firmware = LinuxFirmware.Uefi, i => i.BootMegabytes = 500, i => i.VolumeGroup = "vg" })
        {
            var storage = Yaml(LinuxSamples.UbuntuServer(), o => { Account(o); o.Install.FileSystem = "zfs"; set(o.Install); })["storage"]!;
            Assert.Equal("zfs", (string?)storage["layout"]!["name"]);
            Assert.Null(storage["config"]);
        }
    }

    /// <summary>Ailleurs, les volumes ZFS que l'installeur créerait, sur les partitions du preset : aucun « format » en ZFS.</summary>
    [Theory]
    [InlineData("raid1", "disk1-3", "disk1-5", null)]
    [InlineData("raid5", "raid-1", "raid-3", null)]
    [InlineData("disques", "disk1-3", "disk1-5", "disk2-1")]
    [InlineData("partitions", "disk1-3", "disk1-5", null)]
    public void Zfs_elsewhere_becomes_pools(string kind, string boot, string root, string? other)
    {
        var storage = Yaml(LinuxSamples.UbuntuServer(), o =>
        {
            Account(o);
            o.Install.FileSystem = "zfs";
            if (kind == "partitions")
            {
                o.Install.Layout = LinuxDiskLayout.Custom;
                o.Install.Partitions.Add(new() { Mount = "/" });
                o.Install.Partitions.Add(new() { Mount = "/var/lib", Megabytes = 9000, FileSystem = "ext4" });
            }
            else
            {
                o.Install.MoreDisks.Add("first");
                o.Install.Raid = kind switch { "raid1" => LinuxRaid.Raid1, "raid5" => LinuxRaid.Raid5, _ => LinuxRaid.None };
            }
        })["storage"]!;
        var actions = storage["config"]!.AsArray();
        Assert.DoesNotContain(actions, a => (string?)a!["fstype"] == "zfs");
        var pools = actions.Where(a => (string?)a!["type"] == "zpool").ToDictionary(a => (string)a!["pool"]!, a => a!["vdevs"]!.AsArray().Select(v => (string?)v).ToList());
        Assert.Equal([boot], pools["bpool"]);
        Assert.Equal(other is null ? [root] : [root, other], pools["rpool"]);
        var partitions = Ids(actions, "partition").ToHashSet();
        Assert.All(pools.Values.SelectMany(v => v), v => Assert.Contains(v, partitions));
        var volumes = actions.Where(a => (string?)a!["type"] == "zfs").Select(a => (string?)a!["volume"]).ToList();
        Assert.Contains("BOOT/ubuntu_ntlike", volumes);
        Assert.Contains("ROOT/ubuntu_ntlike", volumes);

        // Un volume sous une autre partition serait caché par elle.
        Assert.Equal(kind != "partitions", volumes.Contains("ROOT/ubuntu_ntlike/var/lib/apt"));
        Assert.Contains("ROOT/ubuntu_ntlike/var/log", volumes);
    }

    /// <summary>Miroir : ZFS a une partition par disque et les autres volumes leur RAID, un volume ZFS chiffré aussi.</summary>
    [Theory]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(2, true)]
    public void Zfs_keeps_its_own_copies_on_every_disk(int disks, bool isEncrypted)
    {
        var root = Yaml(LinuxSamples.UbuntuServer(), o =>
        {
            Account(o);
            o.Install.FileSystem = "zfs";
            o.Install.Raid = LinuxRaid.Raid1;
            o.Install.MoreDisks.AddRange(Enumerable.Repeat("largest", disks - 1));
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.Add(new() { Mount = "/", Lvm = false });
            o.Install.Partitions.Add(new() { Mount = "swap", Megabytes = 1000, Lvm = false });
            o.Install.Partitions.Add(new() { Mount = "/srv", Megabytes = 8000, FileSystem = "ext4", Lvm = false });
            if (isEncrypted)
            {
                o.Install.DiskPassphrase = Plain("phrase");
            }
        });
        var actions = root["storage"]!["config"]!.AsArray();
        Assert.Contains("python3 /cdrom/ntlike/storage.py --mirror /autoinstall.yaml", root["late-commands"]!.AsArray().Select(c => (string?)c));
        Assert.Equal("defaults,nofail", (string?)Assert.Single(actions, a => (string?)a!["path"] == "/boot/efi")!["options"]);
        var pools = actions.Where(a => (string?)a!["type"] == "zpool").ToDictionary(a => (string)a!["pool"]!, a => $"{a!["vdevs"]!.ToJsonString()} {a["ntlike"]?["mirror"]!.ToJsonString()}");
        string Copies(int number) => "[" + string.Join(',', Enumerable.Range(2, disks - 1).Select(d => $"\"disk{d}-{number}\"")) + "]";
        Assert.Equal($"""["disk1-3"] {Copies(3)}""", pools["bpool"]);
        var raids = actions.Where(a => (string?)a!["type"] == "raid").ToList();
        Assert.All(raids, r => Assert.Equal((disks, true), (r!["devices"]!.AsArray().Count, r["ptable"] is null)));
        if (isEncrypted)
        {
            var container = Assert.Single(actions, a => (string?)a!["type"] == "dm_crypt" && pools["rpool"] == $"[\"{a["id"]}\"] ")!;
            Assert.Contains((string?)container["volume"], raids.Select(r => (string?)r!["id"]));
            return;
        }

        Assert.Equal($"""["disk1-6"] {Copies(6)}""", pools["rpool"]);
        Assert.Equal(["md0", "md1"], raids.Select(r => (string?)r!["name"]));
        var sizes = Enumerable.Range(1, disks).Select(d => string.Join(' ', actions.Where(a => (string?)a!["device"] == $"disk{d}").Select(a => a!["size"]!.ToString()))).Distinct();
        Assert.Equal("1M 512M 2048M 1000M 8000M -1", Assert.Single(sizes));
        var formats = actions.Where(a => (string?)a!["type"] == "format").ToDictionary(a => (string)a!["volume"]!, a => (string?)a!["fstype"]);
        Assert.Equal(("swap", "ext4"), (formats["raid0"], formats["raid1"]));
    }

    /// <summary>Fin de l'installation d'un RAID, jouée avec de faux outils : copies de ZFS, initramfs qui n'attend pas le disque perdu, échec noté.</summary>
    [Theory]
    [InlineData("zfs", LinuxRaid.Raid1, false)]
    [InlineData("zfs", LinuxRaid.Raid1, true)]
    [InlineData("zfs", LinuxRaid.Raid5, false)]
    [InlineData("ext4", LinuxRaid.Raid1, false)]
    [InlineData("ext4", LinuxRaid.Raid1, false, true)]
    public async Task Raid_starts_without_one_of_its_disks(string fileSystem, LinuxRaid raid, bool isRefused, bool isEncrypted = false)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Directory.CreateTempSubdirectory("ntlike-miroir-").FullName;
        try
        {
            string At(string name) => Path.Combine(folder, name);
            await Tools(folder, new()
            {
                ["zpool"] = $"""
                    echo "zpool $*" >>{At("fait")}
                    case $1 in
                        list) printf '%s\t24G\t2G\n' "$3"; if grep -q "attach -fw $3" {At("fait")}; then printf '\tmirror-0\t24G\n'; fi; printf '\t/dev/disk/by-id/A-%s\t24G\n' "$3" ;;
                        attach) {(isRefused ? "echo 'device is too small'; exit 1" : ":")} ;;
                    esac
                    """,
                ["udevadm"] = "case $6 in /dev/vdb*) echo \"/dev/disk/by-partuuid/$6 /dev/disk/by-label/x\" ;; *) echo \"/dev/disk/by-partuuid/x /dev/disk/by-id/B${6#/dev/}\" ;; esac",
                ["mdadm"] = "printf 'MD_LEVEL=raid5\nMD_UUID=1:2:3:4\n'",
                ["curtin"] = $"echo \"curtin $*\" >>{At("fait")}",
                ["lsblk"] = "[ \"$*\" = '-nrpso NAME /dev/mapper/dm_crypt-0' ] && printf '/dev/mapper/dm_crypt-0\n/dev/md0\n/dev/vdb3\n'",
                ["cryptsetup"] = "[ \"$*\" = 'luksUUID /dev/md0' ] && echo 1234-56",
            });
            Directory.CreateDirectory(At("target/usr/bin"));
            Directory.CreateDirectory(At("target") + folder);
            await File.WriteAllTextAsync(At("target/usr/bin/dracut"), string.Empty);
            await File.WriteAllTextAsync(At("zpool.cache"), "cache");
            await File.WriteAllTextAsync(At("auto.yaml"), Of(LinuxSamples.UbuntuServer(), o =>
            {
                Account(o);
                (o.Install.FileSystem, o.Install.Raid, o.Install.Disk) = (fileSystem, raid, "/dev/nvme0n1");
                o.Install.MoreDisks.AddRange(["/dev/vdb", "/dev/vdc"]);
                o.Install.DiskPassphrase = isEncrypted ? Plain("phrase") : null;
            }));
            await File.WriteAllTextAsync(At("storage.py"), LinuxShell.Template("install/storage.py").Replace("\"/target\"", $"\"{At("target")}\"", StringComparison.Ordinal).Replace("/etc/zfs/zpool.cache", At("zpool.cache"), StringComparison.Ordinal));
            const string command = "export PATH=\"$1:$PATH\"; python3 -c 'import yaml' 2>/dev/null || exit 77; python3 \"$1/storage.py\" --mirror \"$1/auto.yaml\"";
            using var process = Process.Start(new ProcessStartInfo("bash", ["-c", command, "bash", folder]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = await process.StandardOutput.ReadToEndAsync() + await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode == 77)
            {
                return;
            }

            Assert.Equal(0, process.ExitCode);
            var done = File.Exists(At("fait")) ? await File.ReadAllLinesAsync(At("fait")) : [];
            var isRebuilt = done.Contains($"curtin in-target -t {At("target")} -- update-initramfs -u -k all");
            if (isRefused)
            {
                Assert.Contains("device is too small", output);
                Assert.Contains("device is too small", await File.ReadAllTextAsync(At("target/var/log/ntlike/install/mirror.log")));
                Assert.True(File.Exists(At("target/etc/motd.d/ntlike")));
                return;
            }

            Assert.Equal((string.Empty, true), (output, isRebuilt));
            var attached = done.Where(l => l.StartsWith("zpool attach", StringComparison.Ordinal)).ToList();
            var isOwn = fileSystem == "zfs" && raid == LinuxRaid.Raid1;
            Assert.Equal(
                isOwn
                    ?
                    [
                        "zpool attach -fw bpool /dev/disk/by-id/A-bpool /dev/disk/by-partuuid//dev/vdb3", "zpool attach -fw bpool /dev/disk/by-id/A-bpool /dev/disk/by-id/Bvdc3",
                        "zpool attach -fw rpool /dev/disk/by-id/A-rpool /dev/disk/by-partuuid//dev/vdb5", "zpool attach -fw rpool /dev/disk/by-id/A-rpool /dev/disk/by-id/Bvdc5",
                    ]
                    : [],
                attached);
            Assert.Equal(isOwn, File.Exists(At("target") + At("zpool.cache")));
            Assert.Equal(
                $"hostonly_cmdline=\"no\"\nkernel_cmdline+=\" rd.auto=1{(raid == LinuxRaid.Raid5 ? " rd.md.uuid=1:2:3:4" : string.Empty)}{(isEncrypted ? " rd.luks.uuid=luks-1234-56" : string.Empty)} \"\n",
                await File.ReadAllTextAsync(At("target/etc/dracut.conf.d/60-ntlike-raid.conf")));
            Assert.Equal(raid == LinuxRaid.Raid5, File.Exists(At("target/etc/systemd/system/zfs-import-cache.service.d/ntlike.conf")));
        }
        finally
        {
            TestFolder.Delete(folder);
        }
    }

    /// <summary>Montés sans cette liste, <c>/boot</c> et <c>/var/log</c> cacheraient la partition EFI et le journal.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Zfs_volumes_are_listed_for_systemd(bool isRaid)
    {
        var commands = Yaml(LinuxSamples.UbuntuServer(), o =>
        {
            Account(o);
            o.Install.FileSystem = "zfs";
            if (isRaid)
            {
                o.Install.MoreDisks.Add("first");
                o.Install.Raid = LinuxRaid.Raid1;
            }
        })["late-commands"]!.AsArray().Select(c => (string)c!).ToList();
        var command = Assert.Single(commands, c => c.Contains("zfs-list.cache", StringComparison.Ordinal));
        if (OperatingSystem.IsWindows() || !LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var folder = Directory.CreateTempSubdirectory("ntlike-zfs-").FullName;
        try
        {
            // Le programme de ZFS n'écrit que dans un fichier qui existe déjà.
            Directory.CreateDirectory(Path.Combine(folder, "zed.d"));
            var program = Path.Combine(folder, "zed.d", "history_event-zfs-list-cacher.sh");
            File.WriteAllText(
                program,
                $"""
                #!/bin/sh
                [ "$ZEVENT_SUBCLASS $ZEVENT_HISTORY_INTERNAL_NAME $ZFS $ZED_ZEDLET_DIR" = "history_event create zfs {folder}/zed.d" ] || exit 3
                [ -w "{folder}/zfs-list.cache/$ZEVENT_POOL" ] || exit 0
                printf '%s\t%s\ton\n' "$ZEVENT_POOL" /target "$ZEVENT_POOL/boot" /target/boot "$ZEVENT_POOL/a" none "$ZEVENT_POOL/target/b" /srv/target/b >"{folder}/zfs-list.cache/$ZEVENT_POOL"
                """.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var (code, text) = LinuxStepTrial.Bash(
                "curtin() { [ \"$1 $2\" = 'in-target --' ] || return 9; shift 2; \"$@\"; }; zpool() { printf 'bpool\\nrpool\\n'; }; export -f zpool; "
                + command.Replace("/etc/zfs", folder, StringComparison.Ordinal).Replace("sh -c", "bash -c", StringComparison.Ordinal));
            Assert.Equal((0, string.Empty), (code, text));
            foreach (var pool in new[] { "bpool", "rpool" })
            {
                Assert.Equal($"{pool}\t/\ton\n{pool}/boot\t/boot\ton\n{pool}/a\tnone\ton\n{pool}/target/b\t/srv/target/b\ton\n", File.ReadAllText(Path.Combine(folder, "zfs-list.cache", pool)));
            }
        }
        finally
        {
            TestFolder.Delete(folder);
        }
    }

    [Fact]
    public void Kept_screens_and_asked_disk_stay_interactive()
    {
        var root = Yaml(LinuxSamples.UbuntuServer(), o =>
        {
            Account(o);
            o.Install.Layout = LinuxDiskLayout.Ask;
            o.Install.Questions.AddRange(["identity", "mirror", "netcfg/get_hostname"]);
        });
        Assert.Equal("""["identity","apt","storage"]""", root["interactive-sections"]!.ToJsonString());
        Assert.Null(root["storage"]);
    }

    [Fact]
    public void Without_account_the_server_gets_none()
    {
        Assert.Equal("[]", Yaml(LinuxSamples.UbuntuServer(), _ => { })["user-data"]!["users"]!.ToJsonString());
        var desktop = Yaml(LinuxSamples.UbuntuDesktop(), o => o.Install.Oem = true);
        Assert.Null(desktop["identity"]);
        Assert.Null(desktop["user-data"]);

        // Écran du compte gardé : la liste vide retirerait à cloud-init celui qui y est saisi.
        Assert.All(["identity", "*"], q => Assert.Null(Yaml(LinuxSamples.UbuntuServer(), o => o.Install.Questions.Add(q))["user-data"]));
    }

    [Fact]
    public void Each_installation_has_a_menu_entry()
    {
        var media = Content(LinuxSamples.UbuntuServer(), o =>
        {
            Account(o);
            o.Install.KeepManual = false;
            o.Install.Extra = "ssh:\n  install-server: true";
            o.Install.Profiles.Add(new() { Name = "Salle 2", HostName = "salle2", Disk = "/dev/sda" });
        });
        Assert.Equal(["Installation automatique", "Salle 2"], media.Entries.Select(e => e.Title));
        Assert.Equal([true, false], media.Entries.Select(e => e.IsDefault));
        Assert.Equal(["autoinstall", "subiquity.autoinstallpath=/cdrom/ntlike/auto-2.yaml"], media.Entries[1].Parameters);
        Assert.Equal(["*"], media.RemovedEntries);
        var second = media.Files.Single(f => f.Path == "ntlike/auto-2.yaml").Content!;
        Assert.Contains("hostname: salle2", second);
        Assert.Contains("NTL_HOST='salle2' sh /cdrom/ntlike/install.sh", second);
        Assert.EndsWith("ssh:\n  install-server: true\n", second);
    }

    [Fact]
    public void First_versions_read_the_answers_through_cloud_init()
    {
        var image = LinuxSamples.UbuntuServer();
        image = new() { Kind = image.Kind, Family = image.Family, Distribution = "ubuntu", Version = "20.04.6", Installer = image.Installer, Layers = image.Layers };
        var media = Content(image, Account);
        Assert.StartsWith("#cloud-config\nautoinstall:\n  version: 1\n", media.Files.Single(f => f.Path == "ntlike/auto/user-data").Content);
        Assert.Contains(media.Files, f => f.Path == "ntlike/auto/meta-data");
        Assert.Contains("ds=nocloud;s=/cdrom/ntlike/auto/", media.Entries[0].Parameters);
        Assert.Empty(LinuxAnswerWriter.For(image.Installer)!.Validate(media.Files.Single(f => f.Path == "ntlike/auto/user-data").Content!, image));
    }

    [Theory]
    [InlineData("version: 1\nidentity: {username: a, hostname: b}\n", 2, "identity.password")]
    [InlineData("version: 2\nuser-data: {}\n", 1, "version")]
    [InlineData("version: 1\nuser-data: {}\nstorag: {}\n", 3, "storag")]
    [InlineData("version: 1\nuser-data: {}\nshutdown: halt\n", 3, "shutdown")]
    [InlineData("version: 1\nuser-data: {}\nstorage:\n  config:\n    - {type: format, id: f, volume: absent, fstype: ext4}\n", 5, "absent")]
    [InlineData("version: 1\nsource: {id: autre}\nuser-data: {}\n", 2, "autre")]
    [InlineData("version: 1\n  a: [\n", 2, "YAML")]
    public void Mistakes_are_found_with_their_line(string text, int line, string word)
    {
        var problem = LinuxAnswerWriter.For(Ntlike.Core.Linux.Images.LinuxInstaller.Subiquity)!.Validate(text, LinuxSamples.UbuntuServer()).First();
        Assert.Equal(line, problem.Line);
        Assert.Contains(word, problem.Message);
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static async Task Tools(string folder, Dictionary<string, string> tools)
    {
        foreach (var (name, body) in tools)
        {
            var file = Path.Combine(folder, name);
            await File.WriteAllTextAsync(file, "#!/bin/sh\n" + body.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static IEnumerable<string?> Ids(JsonArray actions, string type) => actions.Where(a => (string?)a!["type"] == type).Select(a => (string?)a!["id"]);
}
