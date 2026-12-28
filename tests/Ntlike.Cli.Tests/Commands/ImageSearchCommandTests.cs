using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Presets;
using Ntlike.Tests.Shared;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>« image search » : dépôts lus une fois, puis cherchés sans système Linux.</summary>
public sealed class ImageSearchCommandTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();
    private readonly CliTestHost _host = new() { Width = 220 };
    private readonly FakeLinuxRepositories _linux = new() { Warning = "Dépôt lent." };
    private readonly string _iso;

    public ImageSearchCommandTests()
    {
        _host.Services.AddSingleton<ILinuxHost>(_linux);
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
    public void Repositories_are_read_once()
    {
        var first = _host.Run("image", "search", _iso, "office", "writer");
        var second = _host.Run("image", "search", _iso, "htop", "--json");

        Assert.Equal((ExitCodes.Success, ExitCodes.Success), (first.ExitCode, second.ExitCode));
        Assert.Contains("libreoffice-writer", first.Output);
        Assert.DoesNotContain("htop", first.Output);
        Assert.Contains("Lecture des dépôts…", first.Errors);
        Assert.Contains("Dépôt lent.", first.Errors);
        Assert.Equal(1, _linux.Sessions);
        var found = JsonDocument.Parse(second.Output).RootElement;
        Assert.Equal(_linux.Packages.Count, found.GetProperty("count").GetInt32());
        Assert.Equal("htop", Assert.Single(found.GetProperty("packages").EnumerateArray()).GetProperty("name").GetString());

        Assert.Equal(ExitCodes.Success, _host.Run("image", "search", _iso, "htop", "--refresh").ExitCode);
        Assert.Equal(2, _linux.Sessions);
    }

    [Fact]
    public void Read_repositories_name_the_unknown_packages_of_a_preset()
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Packages.Install.Add("libreofice-writer");
        var file = _directory.File("essai.ntlike.json");
        PresetSerializer.SaveFile(file, preset);
        Assert.DoesNotContain("LPKG-113", _host.Run("validate", file, "--source", _iso).All);

        _host.Run("image", "search", _iso, "x", "--preset", file);

        var result = _host.Run("validate", file, "--source", _iso);
        Assert.Contains("Introuvable dans les dépôts : libreofice-writer", result.All);
        Assert.Contains("libreoffice-writer", result.All);
    }

    [Fact]
    public void Another_file_is_refused()
    {
        var file = _directory.File("notes.txt");
        File.WriteAllText(file, "rien");

        var result = _host.Run("image", "search", file, "x");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("Ce n'est pas une image Linux", result.Errors);
    }
}
