using Ntlike.Cli.Commands.Conversion;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Conversion;
using Ntlike.Tests.Shared;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>« image convert », « edit » et « merge » : lecture réelle des sources, exécution simulée.</summary>
public sealed class ConversionCommandTests : IDisposable
{
    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();
    private readonly string _wim;

    public ConversionCommandTests()
    {
        _host.Width = 240;
        _wim = _directory.File("install.wim");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Conversion", "install.wim"), _wim);
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Convert_keeps_the_chosen_editions_in_the_chosen_order()
    {
        var result = _host.Run("image", "convert", _wim, "-o", _directory.File("sortie.esd"), "-i", "3", "-i", "1", "--what-if");

        Assert.Equal((ExitCodes.Success, string.Empty), (result.ExitCode, result.Errors));
        Assert.Contains("1 — Windows 11 Entreprise, 2 — Windows 11 Famille", result.Output);
        Assert.Contains("NTL-IMG-108", result.Output);
        Assert.Empty(_host.Runner.Requests);
        Assert.False(File.Exists(_directory.File("sortie.esd")));
    }

    [Fact]
    public void Convert_refuses_what_would_be_lost()
    {
        var existing = _directory.Write("ancien.wim", "x");
        Assert.Equal(ExitCodes.ValidationFailed, _host.Run("image", "convert", _wim, "-o", existing, "--what-if").ExitCode);
        Assert.Equal(ExitCodes.Success, _host.Run("image", "convert", _wim, "-o", existing, "--what-if", "--force").ExitCode);

        var real = _host.Run("image", "convert", _wim, "-o", _directory.File("sortie.wim"));
        Assert.Equal(ExitCodes.WindowsRequired, real.ExitCode);
        Assert.Contains("--what-if", real.Errors);
    }

    [Theory]
    [InlineData("-o est absent")]
    [InlineData("Format inconnu", "-o", "x", "--format", "zip")]
    [InlineData("Compression inconnue", "-o", "x.wim", "--compression", "lzx")]
    [InlineData("--name", "-o", "x.wim", "--name", "Un", "-i", "1", "-i", "2")]
    [InlineData("--name", "-o", "x.wim", "--name", "Un")]
    [InlineData("Index absent", "-o", "x.wim", "-i", "9")]
    [InlineData("Étiquette", "-o", "x.iso", "--label", "A/B")]
    public void Convert_refuses_wrong_options(string expected, params string[] options)
    {
        var result = _host.Run(["image", "convert", _wim, "--what-if", .. options]);

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains(expected.StartsWith("-o est", StringComparison.Ordinal) ? "--output est obligatoire" : expected, result.Errors);
    }

    [Fact]
    public void Edit_changes_the_file_itself_after_naming_it()
    {
        using var windows = CliTestHost.Windows();
        windows.Interactive = true;
        windows.Input.Add("n");
        windows.Width = 400;

        var refused = windows.Run("image", "edit", _wim, "--name", "1=Atelier");

        Assert.Equal(ExitCodes.Cancelled, refused.ExitCode);
        Assert.Contains($"Remplacer {_wim} ?", refused.Output);
        Assert.Contains("1 — Atelier", refused.Output);
        Assert.Empty(windows.Runner.Requests);

        // Une copie ne remplace rien : aucune question.
        var copy = _host.Run("image", "edit", _wim, "--delete", "2", "-o", _directory.File("copie.wim"), "--what-if");
        Assert.Equal(ExitCodes.Success, copy.ExitCode);
        Assert.DoesNotContain("Remplacer", copy.Output);
        Assert.Contains("1 — Windows 11 Famille, 2 — Windows 11 Entreprise", copy.Output);
    }

    [Fact]
    public void Edit_names_the_parts_of_another_image()
    {
        foreach (var part in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "TestData", "Conversion", "swm")))
        {
            File.Copy(part, _directory.File(Path.GetFileName(part)));
        }

        var other = _directory.File("install5.swm");
        File.Copy(_wim, other);
        using var windows = CliTestHost.Windows();
        windows.Interactive = true;
        windows.Input.Add("n");
        windows.Width = 600;

        var set = _directory.File("install.swm");
        var output = windows.Run("image", "edit", set, "--name", "1=Atelier").Output;
        Assert.Contains($"Remplacer {set}, ", output);
        Assert.Contains("install5.swm ?", output);

        File.Move(other, _directory.File("neuf2.swm"));
        Assert.Contains("NTL-IMG-004", _host.Run("image", "convert", _wim, "-o", _directory.File("neuf.swm"), "--what-if").Output);
    }

    [Fact]
    public void Edit_writes_what_the_extension_names()
    {
        var iso = new TestIso("SUPPORT").File("setup.exe", "x").File("efi/microsoft/boot/efisys.bin", "x").File("boot/etfsboot.com", "x").File("sources/boot.wim", File.ReadAllBytes(_wim)).File("sources/install.wim", File.ReadAllBytes(_wim));
        iso.Extract(_directory.File("support"));

        var copy = _host.Run("image", "edit", _directory.File("support"), "--delete", "2", "-o", _directory.File("x.iso"), "--what-if");
        Assert.Equal((ExitCodes.Success, string.Empty), (copy.ExitCode, copy.Errors));
        Assert.Contains("ISO", copy.Output);

        var esd = _host.Run("image", "edit", _directory.File("support"), "--delete", "2", "-o", _directory.File("x.esd"), "--what-if");
        Assert.Contains("NTL-IMG-108", esd.Output);
        Assert.Contains("NTL-IMG-006", _host.Run("image", "edit", _wim, "--delete", "2", "-o", _directory.File("dossier"), "--what-if").Output);
    }

    [Fact]
    public void Edit_reads_every_number_as_it_was_before()
    {
        var source = ConversionSourceReader.Read(_wim);
        var settings = new ImageEditCommand.Settings { Image = _wim, Rename = ["2=Pro = atelier"], Describe = ["3="], Duplicate = ["2=Salle 12"], Order = [3], Delete = [1] };

        var editions = ImageEditCommand.Edit(settings, source);

        Assert.True(settings.Validate().Successful);
        Assert.Equal([(3, null, ""), (2, "Pro = atelier", null), (2, "Salle 12", null)], editions.Select(e => (e.Index, e.Name, e.Description)));
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("image", "edit", _wim, "--delete", "7", "--what-if").ExitCode);
        Assert.Contains("INDEX=TEXTE", _host.Run("image", "edit", _wim, "--name", "Atelier", "--what-if").Errors);
        Assert.Contains("Rien à modifier", _host.Run("image", "edit", _wim, "--what-if").Errors);
    }

    [Fact]
    public void Merge_makes_names_unique_and_names_the_media()
    {
        var iso = new TestIso("SUPPORT").File("setup.exe", "x").File("sources/boot.wim", File.ReadAllBytes(_wim)).File("sources/install.wim", File.ReadAllBytes(_wim));
        iso.Extract(_directory.File("support"));

        var result = _host.Run("image", "merge", _wim, _directory.File("support"), "-o", _directory.File("postes"), "-i", "2:2", "-i", "1:2", "--what-if");

        Assert.Equal((ExitCodes.Success, string.Empty), (result.ExitCode, result.Errors));
        Assert.Contains("NTL-IMG-110", result.Output);
        Assert.Contains("1 — Windows 11 Professionnel", result.Output);

        Assert.Contains("au moins deux sources", _host.Run("image", "merge", _wim, "-o", "x.wim", "--what-if").Errors);
        Assert.Contains("2 sources seulement", _host.Run("image", "merge", _wim, _wim, "-o", "x.wim", "-i", "3:1", "--what-if").Errors);
        Assert.Contains("SOURCE:INDEX", _host.Run("image", "merge", _wim, _wim, "-o", "x.wim", "-i", "3", "--what-if").Errors);
    }

    [Fact]
    public void Linux_image_becomes_another_disk_or_archive()
    {
        // Les chemins sont ceux de l'ordinateur du test : sous Windows, un hôte Linux refuserait « C:\… ».
        _host.Host.IsWindows = OperatingSystem.IsWindows();
        var root = _directory.File("noble.squashfs");
        File.WriteAllBytes(root, TestSquashFs.Write(new FakeLinuxRoot().File("/etc/os-release", "ID=ubuntu\nVERSION_ID=\"24.04\"\n")));

        var archive = _host.Run("image", "convert", root, "-o", _directory.File("noble.tar.zst"), "--what-if");
        Assert.Equal((ExitCodes.Success, string.Empty), (archive.ExitCode, archive.Errors));
        Assert.Contains("Simulation", archive.Output);

        var none = _host.Run("image", "convert", root, "-o", _directory.File("noble.wim"), "--what-if");
        Assert.Equal(ExitCodes.InvalidArguments, none.ExitCode);
        Assert.Contains(".qcow2", none.Errors);
        Assert.Contains("image convert", _host.Run("image", "edit", root, "--delete", "1", "--what-if").Errors);
    }
}
