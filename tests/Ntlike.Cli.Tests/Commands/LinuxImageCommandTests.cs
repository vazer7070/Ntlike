using System.Text.Json;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Linux;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>« info », « image list » et <c>--index</c> avec une image Linux : partout, sans droits.</summary>
public sealed class LinuxImageCommandTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();
    private readonly CliTestHost _host = new() { Width = 220 };
    private readonly string _iso;

    public LinuxImageCommandTests()
    {
        var sample = LinuxSamples.UbuntuServer();
        var iso = new TestIso(sample.Label!);
        foreach (var (path, text) in sample.Texts)
        {
            iso.File(path, text);
        }

        var root = new FakeLinuxRoot().File("/etc/os-release", "ID=ubuntu\nVERSION_ID=\"26.04\"\n");
        foreach (var layer in sample.Layers)
        {
            iso.File($"casper/{layer.Name}.squashfs", TestSquashFs.Write(root));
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
    public void Info_describes_the_image()
    {
        var result = _host.Run("info", _iso);

        Assert.Equal((ExitCodes.Success, string.Empty), (result.ExitCode, result.Errors));
        Assert.Contains("Ubuntu Server 26.04.1 LTS", result.Output);
        Assert.Contains("Subiquity (autoinstall)", result.Output);
        Assert.Contains("26/08/2026", result.Output);
        Assert.Contains("ubuntu-server-minimal", result.Output);
        Assert.Contains("Ubuntu Server (par défaut)", result.Output);
        Assert.Empty(_host.Dism.Calls);
    }

    [Fact]
    public void Info_as_json_selects_by_name_or_number()
    {
        foreach (var name in new[] { "2", "ubuntu-server", "UBUNTU SERVER" })
        {
            var json = JsonDocument.Parse(_host.Run("info", _iso, "--index", name, "--json").Output).RootElement;
            Assert.Equal(("linux", "casper", "20260826"), (json.GetProperty("system").GetString(), json.GetProperty("kind").GetString(), json.GetProperty("date").GetString()));
            var variant = Assert.Single(json.GetProperty("variants").EnumerateArray());
            Assert.Equal((2, "ubuntu-server"), (variant.GetProperty("index").GetInt32(), variant.GetProperty("id").GetString()));
            Assert.Equal(4, json.GetProperty("layers").GetArrayLength());
        }

        var unknown = _host.Run("info", _iso, "--index", "kubuntu");
        Assert.Equal(ExitCodes.InvalidArguments, unknown.ExitCode);
        Assert.Contains("Variante absente", unknown.Errors);
        Assert.Contains("2 (ubuntu-server)", unknown.Errors);
    }

    [Fact]
    public void Image_list_shows_the_layers_of_a_variant()
    {
        Assert.DoesNotContain("casper/", _host.Run("image", "list", _iso).Output);
        Assert.Contains("ubuntu-server.installer.generic.squashfs", _host.Run("image", "list", _iso, "--details").Output);

        var one = _host.Run("image", "list", _iso, "--index", "1").Output;
        Assert.Contains("casper/ubuntu-server-minimal.squashfs", one);
        Assert.DoesNotContain("casper/ubuntu-server-minimal.ubuntu-server.squashfs", one);
    }

    [Fact]
    public void Plan_and_build_take_a_variant_instead_of_those_of_the_preset()
    {
        var preset = new Preset { Name = "Serveur", System = PresetSystem.Linux };
        preset.Linux.Image.Variants.Add("ubuntu-server-minimal");
        preset.Linux.Packages.Remove.Add("snapd");
        var file = _directory.Save(preset);
        var before = File.ReadAllText(file);

        var plan = JsonDocument.Parse(_host.Run("plan", file, "--source", _iso, "--index", "Ubuntu Server", "--json").Output).RootElement;
        Assert.Contains(plan.GetProperty("steps").EnumerateArray(), s => s.TryGetProperty("target", out var target) && target.GetString() == "Ubuntu Server");
        Assert.DoesNotContain(plan.GetProperty("steps").EnumerateArray(), s => s.TryGetProperty("target", out var target) && target.GetString() == "Ubuntu Server (minimized)");
        Assert.Equal("Ubuntu Server 26.04.1 LTS", plan.GetProperty("linuxImage").GetProperty("name").GetString());

        var build = _host.Run("build", file, "--source", _iso, "--index", "2", "--what-if");
        Assert.Matches(@"Systèmes\s+│ Ubuntu Server\s+│", build.Output);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("plan", file, "--source", _iso, "--index", "3").ExitCode);
        Assert.Equal(before, File.ReadAllText(file));
    }

    [Fact]
    public void Damaged_and_missing_images_are_explained()
    {
        new TestIso("Ubuntu-Server 26.04.1 LTS amd64")
            .File(".disk/info", LinuxSamples.UbuntuServer().Texts[".disk/info"])
            .File("casper/filesystem.squashfs", TestSquashFs.Write(new FakeLinuxRoot().File("/usr/lib/fichier", Enumerable.Range(0, 3_000_000).Select(i => (byte)(i * i >> 7)).ToArray())))
            .Save(_iso);
        File.WriteAllBytes(_iso, File.ReadAllBytes(_iso)[..^65_536]);
        var truncated = _host.Run("info", _iso);
        Assert.Equal(ExitCodes.Error, truncated.ExitCode);
        Assert.Contains("Image incomplète", truncated.Errors);

        using var user = CliTestHost.Windows(elevated: false);
        Assert.Contains("Source introuvable", _host.Run("info", _directory.File("absente.iso")).Errors);
        Assert.Contains("Source introuvable", user.Run("info", _directory.File("absente.iso")).Errors);
    }

    [Fact]
    public void A_name_is_refused_for_a_windows_preset()
    {
        var result = _host.Run("plan", _directory.Save(TestPresets.Simple()), "--source", @"D:\ISO\Win11.iso", "--index", "Professionnel");
        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("Index invalide : Professionnel", result.Errors);
    }

    [Theory]
    [InlineData("plan")]
    [InlineData("validate")]
    [InlineData("export-script")]
    public void A_linux_image_is_refused_for_a_windows_preset(string command)
    {
        string[] output = command == "export-script" ? ["-o", _directory.File("x.ps1")] : [];

        var result = _host.Run([command, _directory.Save(TestPresets.Simple()), "--source", _iso, .. output]);

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("Image Linux avec un preset Windows.", result.Errors);
        Assert.Contains("ntlike preset new --source " + _iso, result.Errors);
    }

    /// <summary>« --iso » vaut une demande d'ISO, comme pour Windows.</summary>
    [Fact]
    public void An_iso_asked_for_this_build_is_made_even_if_the_preset_has_none()
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Output.Iso.Enabled = false;

        var plan = JsonDocument.Parse(_host.Run("plan", _directory.Save(preset), "--source", _iso, "--iso", _directory.File("voulue.iso"), "--json").Output).RootElement;

        Assert.Contains(plan.GetProperty("steps").EnumerateArray(), s => s.GetProperty("title").GetString() == "Création de l'ISO");
        Assert.DoesNotContain("NTL-LMED-116", plan.GetRawText());
    }

    /// <summary>Un fichier à côté du preset est trouvé quel que soit le dossier courant ; un résultat ne part jamais dans un dossier « D: ».</summary>
    [Fact]
    public void Paths_of_a_linux_preset_are_those_of_this_computer()
    {
        // L'espace de travail par défaut est dans le profil réel de l'utilisateur du test.
        _host.Host.IsWindows = OperatingSystem.IsWindows();
        Directory.CreateDirectory(_directory.File("sous"));
        File.WriteAllText(_directory.File("sous/police.ttf"), "x");
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Desktop.Fonts.Add("sous/police.ttf");
        var file = _directory.Save(preset);
        var result = _host.Run("plan", file, "--source", _iso);
        Assert.DoesNotContain("Introuvable", result.Output);
        Assert.Contains("Chemin relatif : sous/police.ttf", result.Output);
        Assert.True(result.ExitCode == ExitCodes.Success, result.Output + result.Errors);

        // Sur un hôte Linux, la destination Windows doit être refusée même si le test tourne sous Windows.
        _host.Host.IsWindows = false;
        preset.Linux.Desktop.Fonts[0] = "sous/absente.ttf";
        preset.Linux.Output.Iso.Path = @"D:\Images\essai.iso";
        file = _directory.Save(preset);
        result = _host.Run("plan", file, "--source", _iso);
        Assert.Contains("Introuvable : " + _directory.File(Path.Combine("sous", "absente.ttf")), result.Output);
        Assert.Contains(@"Chemin de Windows, impossible sur cet ordinateur : D:\Images\essai.iso", result.Output);

        // Le script peut être lancé ailleurs : lui-même demande alors où mettre l'ISO.
        preset.Linux.Desktop.Fonts.Clear();
        result = _host.Run("export-script", _directory.Save(preset), "--source", _iso, "-o", _directory.File("x.sh"));
        Assert.True(result.ExitCode == ExitCodes.Success, result.Output + result.Errors);
        Assert.Contains(@"ntl_need_place 'D:\Images\essai.iso'", File.ReadAllText(_directory.File("x.sh")));
    }

    /// <summary>Sans --sensitive-dir, les deux scripts posent une question par secret, dans les mots de l'application.</summary>
    [Fact]
    public void An_exported_script_asks_each_secret_by_its_name()
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Identity.Accounts.Add(new() { Name = "alice", Password = SecretValue.PromptAtBuild() });
        preset.Linux.Identity.Accounts.Add(new() { Name = "bruno", Password = SecretValue.PromptAtBuild() });
        preset.Linux.Output.Iso.Enabled = true;
        var file = _directory.Save(preset);
        foreach (var name in new[] { "x.sh", "x.ps1" })
        {
            var result = _host.Run("export-script", file, "--source", _iso, "-o", _directory.File(name));

            Assert.True(result.ExitCode == ExitCodes.Success, result.Output + result.Errors);
            var script = File.ReadAllText(_directory.File(name));
            Assert.Contains("Mot de passe de « alice »", script);
            Assert.Contains("Mot de passe de « bruno »", script);
            Assert.DoesNotContain("Secret-non-resolu", script);
        }

        // Avec un dossier, le script est celui d'avant : les mêmes fichiers, sans question sur le preset.
        var folder = _directory.File("secrets");
        _host.Host.Variables["MOT"] = "secret d'essai";
        preset.Linux.Identity.Accounts.ForEach(a => a.Password = SecretValue.FromEnvironment("MOT"));
        var exported = _host.Run("export-script", _directory.Save(preset), "--source", _iso, "-o", _directory.File("y.sh"), "--sensitive-dir", folder);
        Assert.True(exported.ExitCode == ExitCodes.Success, exported.Output + exported.Errors);
        Assert.NotEmpty(Directory.GetFiles(folder));
        Assert.DoesNotContain("secret d'essai", File.ReadAllText(_directory.File("y.sh")));
    }
}
