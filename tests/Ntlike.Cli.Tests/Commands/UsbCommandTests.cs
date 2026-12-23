using System.Text;
using System.Text.Json;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Execution;
using Ntlike.Core.Media.Usb;
using Ntlike.Tests.Shared;

namespace Ntlike.Cli.Tests.Commands;

public sealed class UsbCommandTests : IDisposable
{
    private const string Disks = """
        {"disks":[
          {"number":0,"model":"SSD interne","serial":"S0","size":1000000000000,"bus":"NVMe","path":"p0","id":"{a}","system":true,"partitions":[{"number":1,"letter":"C","size":999000000000,"paths":["C:\\"],"label":"","fileSystem":"NTFS","free":1000000000,"content":"windows"}]},
          {"number":1,"model":"Disque de données","serial":"S1","size":2000000000000,"bus":"SATA","path":"p1","id":"5","partitions":[{"number":1,"letter":"D","size":1999000000000,"paths":["D:\\"],"label":"DONNEES","fileSystem":"NTFS","free":1000000000,"content":""}]},
          {"number":2,"model":"SanDisk Ultra","serial":"4C53","size":30752636928,"bus":"USB","path":"p2","id":"7","partitions":[{"number":1,"letter":"E","size":30751588352,"paths":["E:\\"],"label":"ANCIENNE","fileSystem":"FAT32","free":30751588352,"content":""}]}
        ]}
        """;

    private readonly CliTestHost _host = CliTestHost.Windows();
    private readonly TemporaryDirectory _directory = new();

    public UsbCommandTests()
    {
        _host.Files.Add(@"C:\NTLike\Media\sources\boot.wim").Add(@"C:\NTLike\Media\sources\install.wim");
        _host.Runner.Handler = _ => FakeProcessRunner.Ok(UsbDiskReader.ResultPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(Disks)) + "\n");
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    private int StepScripts => _host.Runner.Requests.Count(r => r.Arguments.Contains("-File", StringComparison.Ordinal));

    private CliResult Create(params string[] arguments) =>
        _host.Run(["usb", "create", @"C:\NTLike\Media", "--log", _directory.File("usb.log"), .. arguments]);

    [Fact]
    public void List_shows_the_keys_and_everything_on_request()
    {
        var keys = _host.Run("usb", "list");
        var all = _host.Run("usb", "list", "--all");

        Assert.Equal(ExitCodes.Success, keys.ExitCode);
        Assert.Contains("SanDisk Ultra", keys.Output);
        Assert.Contains("E: ANCIENNE (FAT32, 0 Mo utilisés)", keys.Output);
        Assert.DoesNotContain("SSD interne", keys.Output);
        Assert.Contains("— disque de Windows", all.Output);
    }

    [Fact]
    public void List_is_available_as_json()
    {
        var disks = JsonDocument.Parse(_host.Run("usb", "list", "--all", "--json").Output).RootElement.GetProperty("disks");

        Assert.Equal([2, 0, 1], disks.EnumerateArray().Select(d => d.GetProperty("number").GetInt32()));
        Assert.Equal([true, false, true], disks.EnumerateArray().Select(d => d.GetProperty("usable").GetBoolean()));
        Assert.Equal("E", disks[0].GetProperty("partitions")[0].GetProperty("letter").GetString());
    }

    [Fact]
    public void List_without_key_or_without_windows()
    {
        _host.Runner.Handler = _ => FakeProcessRunner.Ok(UsbDiskReader.ResultPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"disks\":[]}")));
        Assert.Contains("Aucune clé USB.", _host.Run("usb", "list").Output);

        _host.Runner.Handler = _ => new ProcessResult(1, string.Empty, "Classe non valide", TimeSpan.Zero);
        var failed = _host.Run("usb", "list");
        Assert.Equal(ExitCodes.ExecutionFailed, failed.ExitCode);
        Assert.Contains("Disques illisibles : Classe non valide", failed.Errors);

        using var linux = new CliTestHost();
        Assert.Equal(ExitCodes.WindowsRequired, linux.Run("usb", "list").ExitCode);
        Assert.Equal(ExitCodes.WindowsRequired, linux.Run("usb", "create", @"C:\x.iso", "--disk", "2", "--what-if").ExitCode);
    }

    [Theory]
    [InlineData("mbr", 6)]
    [InlineData("gpt", 6)]
    [InlineData("NTFS", 5)]
    public void Create_runs_every_step(string layout, int minimum)
    {
        var result = Create("--disk", "2", "--layout", layout, "--label", "WIN11", "--yes");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Création de la clé USB terminée", result.Output);
        Assert.InRange(StepScripts, 5, minimum);
        Assert.True(File.Exists(_directory.File("usb.log")));
    }

    [Fact]
    public void Linux_iso_is_copied_as_it_is_by_default()
    {
        var sample = LinuxSamples.UbuntuServer();
        var iso = new TestIso(sample.Label!);
        foreach (var (path, text) in sample.Texts)
        {
            iso.File(path, text);
        }

        foreach (var layer in sample.Layers)
        {
            iso.File($"casper/{layer.Name}.squashfs", TestSquashFs.Write(new FakeLinuxRoot().File("/etc/os-release", "ID=ubuntu\n")));
        }

        var file = _directory.File("serveur.iso");
        iso.Save(file);

        var raw = _host.Run("usb", "create", file, "--disk", "2", "--what-if");
        Assert.Equal((ExitCodes.Success, string.Empty), (raw.ExitCode, raw.Errors));
        Assert.Contains("Écrire l'image sur la clé", raw.Output);
        Assert.DoesNotContain("NTL-USB", raw.Output);

        var files = _host.Run("usb", "create", file, "--disk", "2", "--layout", "gpt", "--persistent", "--what-if");
        Assert.Equal(ExitCodes.Success, files.ExitCode);
        Assert.Contains("Adapter le menu à la clé", files.Output);
        Assert.Contains("NTL-USB-009", _host.Run("usb", "create", file, "--disk", "2", "--persistent", "--what-if").Output);
    }

    [Fact]
    public void Disk_is_named_in_the_confirmation()
    {
        _host.Interactive = true;
        _host.Input.Add("n");

        var refused = Create("--disk", "2");

        Assert.Equal(ExitCodes.Cancelled, refused.ExitCode);
        Assert.Contains("Effacer le disque 2, SanDisk Ultra, 28,6 Go, n° 4C53, E:", refused.Output.ReplaceLineEndings(" "));
        Assert.Contains("rien n'a été effacé", refused.Errors);
        Assert.Equal(0, StepScripts);
    }

    [Fact]
    public void Without_confirmation_nothing_starts()
    {
        var result = Create("--disk", "2");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("--yes", result.Errors);
        Assert.Empty(_host.Runner.Requests);
    }

    [Fact]
    public void WhatIf_erases_nothing()
    {
        using var user = CliTestHost.Windows(elevated: false);
        user.Files.Add(@"C:\NTLike\Media\sources\boot.wim");
        user.Runner.Handler = _host.Runner.Handler;

        var result = user.Run("usb", "create", @"C:\NTLike\Media", "--disk", "2", "--what-if");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Simulation terminée", result.Output);
        Assert.Contains("Effacer le disque 2, SanDisk Ultra", result.Output);
        Assert.Single(user.Runner.Requests);
    }

    [Theory]
    [InlineData("0", @"D:\Media", "disque de Windows")]
    [InlineData("1", @"D:\Media", "contient l'image")]
    [InlineData("2", @"E:\Win11.iso", "contient l'image")]
    public void Forbidden_disks_are_refused_even_with_yes(string disk, string image, string expected)
    {
        var result = _host.Run("usb", "create", image, "--disk", disk, "--yes");

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("NTL-USB-002", result.Output);
        Assert.Contains(expected, result.Output);
        Assert.Contains("la clé n'est pas créée", result.Errors);
        Assert.Equal(0, StepScripts);
    }

    [Theory]
    [InlineData("Disque 9 introuvable", "--disk", "9", "--yes")]
    [InlineData("--disk", "--yes")]
    [InlineData("mbr, gpt, ntfs, raw", "--disk", "2", "--layout", "exfat", "--yes")]
    [InlineData("11 au plus", "--disk", "2", "--label", "BEAUCOUP TROP LONG", "--yes")]
    public void Wrong_arguments_are_refused(string expected, params string[] arguments)
    {
        var result = Create(arguments);

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains(expected, result.All);
        Assert.Equal(0, StepScripts);
    }

    [Fact]
    public void Rights_are_required()
    {
        using var user = CliTestHost.Windows(elevated: false);

        Assert.Equal(ExitCodes.NotElevated, user.Run("usb", "create", @"C:\NTLike\Media", "--disk", "2", "--yes").ExitCode);
    }
}
