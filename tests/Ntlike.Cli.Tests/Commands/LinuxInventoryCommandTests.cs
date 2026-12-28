using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;
using Ntlike.Tests.Shared;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>« image inventory » d'une image Linux, et réponses des commandes qui ne servent que Windows.</summary>
public sealed class LinuxInventoryCommandTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();
    private readonly CliTestHost _host = new() { Width = 220 };
    private readonly FakeLinuxRootReader _reader = new(_ => LinuxRootSamples.UbuntuDesktop(libraries: 3)
        .File("/etc/passwd", "root:x:0:0:root:/root:/bin/bash\nalice:x:1000:1000:Alice Martin,,,:/home/alice:/bin/bash\n")
        .File("/etc/group", "sudo:x:27:alice,bob\n")
        .File("/srv/partage/lisezmoi.txt", "bonjour")
        .File("/srv/partage/sous/notes.txt", "notes"));

    private readonly string _iso;

    public LinuxInventoryCommandTests()
    {
        _host.Services.AddSingleton<ILinuxRootReader>(_reader);
        var sample = LinuxSamples.UbuntuServer();
        var iso = new TestIso(sample.Label!);
        foreach (var (path, text) in sample.Texts)
        {
            iso.File(path, text);
        }

        foreach (var layer in sample.Layers)
        {
            iso.File($"casper/{layer.Name}.squashfs", TestSquashFs.Write(new FakeLinuxRoot().File("/etc/os-release", "ID=ubuntu\nVERSION_ID=\"26.04\"\n")));
        }

        _iso = _directory.File("serveur.iso");
        iso.Save(_iso);
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Everything_is_shown_by_default()
    {
        var result = _host.Run("image", "inventory", _iso);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        foreach (var title in new[] { "Paquets", "Applications", "Snaps", "Dépôts", "Comptes", "Groupes", "Réglages du catalogue" })
        {
            Assert.Contains(title, result.Output);
        }

        Assert.DoesNotContain("lisezmoi", result.Output);
        Assert.Contains("Ubuntu Server", result.Errors);
        Assert.Equal(["ubuntu-server"], _reader.Opened);
        Assert.Empty(_host.Dism.Calls);
    }

    [Theory]
    [InlineData("packages", "package", "nautilus")]
    [InlineData("apps", "app", "org.gnome.Nautilus.desktop")]
    [InlineData("snaps", "snap", "firefox")]
    [InlineData("users", "user", "alice")]
    [InlineData("groups", "group", "sudo")]
    [InlineData("settings", "setting", "boot.flat-menu")]
    public void A_section_as_json(string section, string kind, string name)
    {
        var items = JsonDocument.Parse(_host.Run("image", "inventory", _iso, "--only", section, "--json").Output).RootElement.EnumerateArray().ToList();

        Assert.All(items, i => Assert.Equal(kind, i.GetProperty("kind").GetString()));
        Assert.Contains(items, i => i.GetProperty("name").GetString() == name);
    }

    [Fact]
    public void A_filter_applies_to_every_section()
    {
        var result = _host.Run("image", "inventory", _iso, "--only", "packages,users", "--search", "alice");

        Assert.Contains("Alice Martin", result.Output);
        Assert.DoesNotContain("nautilus", result.Output);
    }

    [Fact]
    public void Another_variant_or_the_live_session_can_be_read()
    {
        _host.Run("image", "inventory", _iso, "--only", "users", "--index", "1");
        _host.Run("image", "inventory", _iso, "--only", "users", "--live");

        Assert.Equal(2, _reader.Opened.Count);
        Assert.Equal("ubuntu-server-minimal", _reader.Opened[0]);
        Assert.NotEqual("ubuntu-server", _reader.Opened[1]);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("image", "inventory", _iso, "--index", "kubuntu").ExitCode);
    }

    [Fact]
    public void Files_are_listed_from_a_folder()
    {
        var folder = _host.Run("image", "inventory", _iso, "--path", "/srv/partage");
        Assert.Contains("/srv/partage/lisezmoi.txt", folder.Output);
        Assert.DoesNotContain("notes.txt", folder.Output);
        Assert.DoesNotContain("nautilus", folder.Output);

        Assert.Contains("/srv/partage/sous/notes.txt", _host.Run("image", "inventory", _iso, "--path", "/srv", "--search", "notes").Output);
        var missing = _host.Run("image", "inventory", _iso, "--path", "/absent");
        Assert.Equal(ExitCodes.InvalidArguments, missing.ExitCode);
        Assert.Contains("/absent", missing.Errors);
    }

    [Fact]
    public void The_media_is_read_without_opening_a_system()
    {
        var result = _host.Run("image", "inventory", _iso, "--only", "media", "--search", "install-sources");

        Assert.Contains("casper/install-sources.yaml", result.Output);
        Assert.Empty(_reader.Opened);
    }

    [Fact]
    public void An_unknown_section_names_those_of_linux()
    {
        var result = _host.Run("image", "inventory", _iso, "--only", "drivers");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("snaps", result.Errors);
    }

    /// <summary>Une phrase, et la commande qui convient ; ni droits ni Windows demandés avant.</summary>
    [Theory]
    [InlineData("ntlike image inventory", "image", "mount", "*", "--index", "1", "--dir", "montage")]
    [InlineData("linux.packages.upgrade", "updates", "list", "*")]
    public void Windows_commands_name_the_one_for_linux(string expected, params string[] command)
    {
        var result = _host.Run([.. command.Select(c => c == "*" ? _iso : c)]);

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("images Windows", result.Errors);
        Assert.Contains(expected, result.Errors);
    }

    [Theory]
    [InlineData("ntlike answer generate", "unattend", "generate", "*")]
    [InlineData("ntlike pxe config --dhcp wds", "wds", "scripts", "*", "--output", "wds")]
    [InlineData("ntlike pxe linux", "network-kit", "generate", "*", "--output", "kit")]
    public void Windows_artifacts_name_the_one_for_linux(string expected, params string[] command)
    {
        var preset = _directory.Save(new Preset { Name = "Serveur", System = PresetSystem.Linux });

        var result = _host.Run([.. command.Select(c => c == "*" ? preset : c)]);

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains(expected, result.Errors);
        Assert.Contains("Linux", result.Errors);
    }

    [Theory]
    [InlineData("plan")]
    [InlineData("validate")]
    public void The_linux_host_is_chosen_wherever_a_plan_is_made(string command)
    {
        _host.Host.IsWindows = OperatingSystem.IsWindows();
        var preset = new Preset { Name = "Serveur", System = PresetSystem.Linux };
        preset.Linux.Packages.Remove.Add("snapd");
        var file = _directory.Save(preset);

        var result = _host.Run(command, file, "--source", _iso, "--linux-host", "root@atelier", "--linux-host-key", "SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU");

        Assert.True(result.ExitCode == ExitCodes.Success, result.Output + result.Errors);
    }

    /// <summary>Sur un ordinateur Linux, les chemins sont ceux qu'on y tape, et l'espace de travail y est par défaut.</summary>
    [Theory]
    [InlineData]
    [InlineData("--commands")]
    [InlineData("--commands", "--json")]
    public void Paths_of_a_linux_computer_are_written_as_typed(params string[] options)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var preset = new Preset { Name = "Serveur", System = PresetSystem.Linux };
        preset.Linux.Files.Copy.Add(new() { Source = _iso, Path = "/opt/copie" });
        preset.Linux.Output.Iso.Path = "{output}\\resultat\\serveur.iso";
        var file = _directory.Save(preset);

        var chosen = _host.Run(["plan", file, "--source", _iso, "-w", "/srv/atelier", .. options]).Output;
        Assert.Contains("/srv/atelier", chosen);
        Assert.DoesNotMatch(@"\\(srv|tmp|Output|resultat)", chosen);

        Assert.Contains(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "NTLike"), _host.Run(["plan", file, "--source", _iso, .. options]).Output);
        Assert.Contains(@"C:\NTLike", _host.Run("plan", _directory.Save(new Preset { Name = "Poste" }, "poste.ntlike.json"), "--source", @"D:\ISO\Win11.iso", "--no-source-info").Output);
    }

    [Fact]
    public void The_software_of_a_linux_preset_is_downloaded()
    {
        _host.Updates.Add(1, "Fichiers", "2026-12-01", "outil.deb", "autre.deb");
        var preset = new Preset { Name = "Serveur", System = PresetSystem.Linux };
        preset.Linux.Software.Items.Add(new() { Name = "Snap", Kind = Core.Linux.Software.LinuxSoftwareKind.Snap, Source = "code" });
        preset.Linux.Software.Items.Add(new() { Name = "Outil", Source = "https://fichiers.test/outil.deb" });
        preset.Linux.Software.Items.Add(new() { Name = "Autre", Source = "https://fichiers.test/autre.deb", Embed = false });
        var file = _directory.Save(preset);
        var target = _directory.File("logiciels");

        var result = _host.Run("software", "download", file, "--dir", target, "--yes");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(["outil.deb"], _host.Updates.Downloads);
        Assert.Single(Directory.GetFiles(target, "outil.deb", SearchOption.AllDirectories));
        Assert.Equal(ExitCodes.Success, _host.Run("software", "download", file, "--item", "2", "--dir", target, "--what-if").ExitCode);
        Assert.Equal(ExitCodes.ValidationFailed, _host.Run("software", "download", file, "--item", "3", "--dir", target, "--what-if").ExitCode);
    }

    [Fact]
    public void Templates_and_new_presets_follow_the_image()
    {
        var all = PresetTemplates.List();
        var ids = JsonDocument.Parse(_host.Run("preset", "templates", "--source", _iso, "--json").Output).RootElement.EnumerateArray()
            .Select(t => (Id: t.GetProperty("id").GetString(), System: t.GetProperty("system").GetString())).ToList();
        Assert.Equal(all.Count, ids.Count);
        Assert.Equal("linux", ids[0].System);
        Assert.Equal("windows", ids[^1].System);

        Assert.Equal(PresetSystem.Linux, PresetSerializer.Load(_host.Run("preset", "new", "--source", _iso).Output).Preset.System);
        Assert.Equal(PresetSystem.Linux, PresetSerializer.Load(_host.Run("preset", "new", "--system", "linux").Output).Preset.System);
        Assert.Equal(PresetSystem.Windows, PresetSerializer.Load(_host.Run("preset", "new", "--system", "windows").Output).Preset.System);

        foreach (var refused in new[] { _host.Run("preset", "new", "--source", _iso, "--template", "windows11-pro-allege"), _host.Run("preset", "new", "--system", "bsd") })
        {
            Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
            Assert.Contains("linux", refused.Errors);
        }
    }
}
