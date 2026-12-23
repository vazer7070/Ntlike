using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Install;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Tests.Linux.Install.LinuxAnswerTexts;

namespace Ntlike.Core.Tests.Linux.Install;

public sealed class SuseWritersTests
{
    private static readonly XNamespace Y = "http://www.suse.com/1.0/yast2ns";

    private static JsonNode Agama(Action<Ntlike.Core.Linux.LinuxOptions> change, string version = "16.1") => JsonNode.Parse(Of(LinuxSamples.Leap16(version), change))!;

    private static XElement Yast(Action<Ntlike.Core.Linux.LinuxOptions> change) => XDocument.Parse(Of(LinuxSamples.Leap15(), change)).Root!;

    [Fact]
    public void Agama_receives_the_whole_preset()
    {
        var profile = Agama(o =>
        {
            Account(o);
            o.Identity.HostName = "poste";
            o.Identity.Language = "fr_FR.UTF-8";
            o.Identity.KeyboardLayout = "fr";
            o.Identity.KeyboardVariant = "oss";
            o.Install.Variant = "gnome, multimedia";
            o.Network.Interfaces.Add(new() { Match = "eth0", Dhcp = false, Addresses = ["10.0.0.5/24"], Gateways = ["10.0.0.1"], Vlan = 12 });
        });
        Assert.Equal("openSUSE_Leap", (string?)profile["product"]!["id"]);
        Assert.Equal("poste", (string?)profile["hostname"]!["static"]);
        Assert.Equal("fr(oss)", (string?)profile["l10n"]!["keymap"]);
        Assert.Equal(["gnome", "multimedia"], profile["software"]!["patterns"]!.AsArray().Select(p => (string?)p));
        Assert.StartsWith("$6$", (string?)profile["user"]!["password"]);
        Assert.Null(profile["root"]);
        var card = profile["network"]!["connections"]![0]!;
        Assert.Equal("eth0.12", (string?)card["interface"]);
        Assert.Equal("manual", (string?)card["method4"]);
        Assert.Equal(12, (int?)card["vlan"]!["id"]);
        Assert.Contains("export NTL_ROOT=/mnt", (string?)profile["scripts"]!["post"]![0]!["content"]);
    }

    /// <summary>Agama 17 (images 16.0) refuse les noms de la version suivante.</summary>
    [Fact]
    public void First_version_of_agama_keeps_its_names()
    {
        var profile = Agama(o => o.Identity.Language = "de_DE.UTF-8", "16.0");
        Assert.Null(profile["l10n"]);
        Assert.Equal("de_DE.UTF-8", (string?)profile["localization"]!["language"]);

        // Sans compte, Agama n'installerait pas : root existe, fermé.
        Assert.Equal("!", (string?)profile["root"]!["password"]);
    }

    [Fact]
    public void Agama_disks_follow_the_preset()
    {
        var raid = Agama(o =>
        {
            o.Install.MoreDisks.Add("ssd");
            o.Install.Raid = LinuxRaid.Raid1;
            o.Install.DiskPassphrase = Plain("phrase");
            o.Install.VolumeGroup = "vg0";
        })["storage"]!;
        Assert.Equal(["@DISK1@", "@DISK2@"], raid["drives"]!.AsArray().Select(d => (string?)d!["search"]));
        Assert.Equal(["raid-1", "raid-2"], raid["mdRaids"]![0]!["devices"]!.AsArray().Select(d => (string?)d));
        var member = raid["mdRaids"]![0]!["partitions"]!.AsArray().Single(p => (string?)p!["id"] == "lvm")!;
        Assert.Equal("phrase", (string?)member["encryption"]!["luks2"]!["password"]);
        Assert.Equal("/", (string?)raid["volumeGroups"]![0]!["logicalVolumes"]![0]!["filesystem"]!["path"]);

        var kept = Agama(o =>
        {
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.Add(new() { Mount = "/", Megabytes = 20000, FileSystem = "btrfs" });
            o.Install.Partitions.Add(new() { Mount = "/home", Device = "6", Keep = true });
        })["storage"]!["drives"]![0]!;
        Assert.Null(kept["ptableType"]);
        Assert.DoesNotContain(kept["partitions"]!.AsArray(), p => p!["delete"] is not null);
        Assert.Contains(kept["partitions"]!.AsArray(), p => (string?)p!["search"] == "@PARThome@" && (bool?)p["filesystem"]!["reuseIfPossible"] == true);
    }

    [Fact]
    public void Agama_starts_by_a_script_that_chooses_the_disks()
    {
        var content = Content(LinuxSamples.Leap16(), o => o.Install.Disk = "/dev/nvme*");
        var entry = Assert.Single(content.Entries);
        Assert.Equal(["inst.script=file:///run/initramfs/live/ntlike/auto.sh", "inst.auto=file:///run/ntlike/profile.json", "inst.finish=reboot"], entry.Parameters);
        var script = content.Files.Single(f => f.Path == "ntlike/auto.sh");
        Assert.True(script.Sensitive);
        Assert.Contains("ntl_disk_choose path '/dev/nvme*'\n", script.Content);
        Assert.EndsWith("ntl_profile_disks 1 \"$@\"\nntl_profile_write /run/ntlike/profile.json\n", script.Content);

        var waits = Assert.Single(Content(LinuxSamples.Leap16(), o => o.Install.Unattended = false).Entries);
        Assert.Contains("inst.install=0", waits.Parameters);
    }

    [Fact]
    public void Extra_text_joins_the_profile()
    {
        var profile = Agama(o => o.Install.Extra = """{ "software": { "packages": ["vim"] }, "product": { "registrationCode": "X" } }""");
        Assert.Equal("openSUSE_Leap", (string?)profile["product"]!["id"]);
        Assert.Equal("X", (string?)profile["product"]!["registrationCode"]);

        var yast = Yast(o => o.Install.Extra = "<suse_register><do_registration config:type=\"boolean\">true</do_registration></suse_register>");
        Assert.Equal("true", yast.Element(Y + "suse_register")!.Value);
    }

    [Fact]
    public void AutoYast_receives_the_whole_preset()
    {
        var profile = Yast(o =>
        {
            Account(o);
            o.Identity.HostName = "poste.exemple.fr";
            o.Identity.Language = "fr_FR.UTF-8";
            o.Identity.KeyboardLayout = "fr";
            o.Identity.TimeServers.Add("ntp.exemple.fr");
            o.Install.Variant = "kde";
            o.Install.End = LinuxInstallEnd.ShutDown;
        });
        Assert.Equal("fr_FR", profile.Element(Y + "language")!.Element(Y + "language")!.Value);
        Assert.Equal("french", profile.Element(Y + "keyboard")!.Value);
        Assert.Equal(["base", "kde"], profile.Descendants(Y + "pattern").Select(p => p.Value));
        Assert.Equal(["root", "paul"], profile.Descendants(Y + "username").Select(p => p.Value));
        Assert.Equal("exemple.fr", profile.Descendants(Y + "domain").Single().Value);
        Assert.Equal("true", profile.Descendants(Y + "halt").Single().Value);
        Assert.Contains("ntl_profile_write /tmp/profile/modified.xml", profile.Descendants(Y + "pre-scripts").Single().Value);
    }

    [Fact]
    public void AutoYast_disks_follow_the_preset()
    {
        var drives = Yast(o =>
        {
            o.Install.MoreDisks.Add("ssd");
            o.Install.Raid = LinuxRaid.Raid1;
            o.Install.DiskPassphrase = Plain("phrase & <secrète>");
        }).Element(Y + "partitioning")!.Elements().ToList();
        Assert.Equal(["@DISK1@", "@DISK2@", "/dev/md/system", "/dev/system"], drives.Select(d => d.Element(Y + "device")!.Value));
        Assert.Equal("phrase & <secrète>", drives[2].Descendants(Y + "crypt_key").Single().Value);
        Assert.Equal("raid1", drives[2].Descendants(Y + "raid_type").Single().Value);
        Assert.Equal("system", drives[2].Descendants(Y + "lvm_group").Single().Value);
        Assert.Equal("/", drives[3].Descendants(Y + "mount").Single().Value);

        // Le numéro n'est connu que sur le poste.
        var kept = Yast(o =>
        {
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.Add(new() { Mount = "/" });
            o.Install.Partitions.Add(new() { Mount = "/home", Device = "6", Keep = true });
        }).Descendants(Y + "partition").Single(p => p.Element(Y + "mount")!.Value == "/home");
        Assert.Equal("@PARThome#@", kept.Element(Y + "partition_nr")!.Value);
        Assert.Equal("false", kept.Element(Y + "format")!.Value);
    }

    [Theory]
    [InlineData("{", 1)]
    [InlineData("""{ "product": { "id": "x" }, "user": { "password": "x" }, "stockage": {} }""", 1)]
    [InlineData("""{ "product": { "id": "x" }, "user": { "userName": "x" } }""", 1)]
    [InlineData("""{ "product": { "id": "x" }, "root": { "password": "x" }, "storage": { "volumeGroups": [ { "name": "v", "physicalVolumes": ["pv"] } ] } }""", 1)]
    public void Agama_validator_finds_the_fault(string text, int line)
    {
        var problem = Assert.Single(new AgamaWriter().Validate(text));
        Assert.Equal(line, problem.Line);
        Assert.True(problem.IsError);
    }

    [Fact]
    public void AutoYast_validator_finds_the_fault()
    {
        const string Start = "<profile xmlns=\"http://www.suse.com/1.0/yast2ns\" xmlns:config=\"http://www.suse.com/1.0/configns\">\n";
        var writer = new AutoYastWriter();
        Assert.Equal(1, Assert.Single(writer.Validate("<profile/>")).Line);
        Assert.Equal(2, Assert.Single(writer.Validate(Start + "<users config:type=\"liste\"></user></profile>")).Line);
        Assert.Contains(writer.Validate(Start + "<users><user/><user/></users></profile>"), p => p is { Line: 2, IsError: true });
        Assert.Contains(writer.Validate(Start + "<users/>\n<general><mode><confirm config:type=\"boolean\">non</confirm></mode></general></profile>"), p => p is { Line: 3, IsError: true });
    }

    /// <summary>YaST et Agama cherchent une partition existante dans le disque où le profil la range : le script la met sous le sien.</summary>
    [Fact]
    public async Task Partitions_of_other_disks_go_under_their_own_disk()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var text = Of(LinuxSamples.Leap15(), o =>
        {
            o.Install.Layout = LinuxDiskLayout.Custom;
            o.Install.Partitions.Add(new() { Mount = "/", Device = "5" });
            o.Install.Partitions.Add(new() { Mount = "/x", Device = "DONNEES", Keep = true });
            o.Install.Partitions.Add(new() { Mount = "/y", Device = "/dev/sdb1" });
        });
        var folder = Directory.CreateTempSubdirectory("ntlike-suse-").FullName;
        try
        {
            var file = Path.Combine(folder, "auto.xml");
            await File.WriteAllTextAsync(file, text);
            var functions = LinuxShell.Template("install/suse.sh").ReplaceLineEndings("\n").Replace("mkdir -p /run/ntlike\n", string.Empty, StringComparison.Ordinal);
            var script = $"{functions}\nntl_profile=\"$1\"\nntl_profile_move \"$1\" PARTx /dev/sda\nntl_profile_move \"$1\" PARTy /dev/sdb\n";
            using var process = Process.Start(new ProcessStartInfo("bash", ["-c", script, "bash", file]) { RedirectStandardError = true })!;
            var errors = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.Equal((0, string.Empty), (process.ExitCode, errors));

            var drives = XDocument.Load(file).Root!.Element(Y + "partitioning")!.Elements().ToList();
            Assert.Equal(
                ["@DISK1@ /", "/dev/sda /x", "/dev/sdb /y"],
                drives.Select(d => d.Element(Y + "device")!.Value + " " + string.Join(' ', d.Descendants(Y + "mount").Select(m => m.Value))));
            Assert.All(drives, d => Assert.Equal("false", d.Element(Y + "initialize")!.Value));
        }
        finally
        {
            TestFolder.Delete(folder);
        }
    }
}
