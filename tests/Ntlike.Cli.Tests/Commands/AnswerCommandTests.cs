using System.Text.Json;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Cli.Tests.Commands;

public sealed class AnswerCommandTests : IDisposable
{
    private const string Password = "Mot-de-passe-4711";

    private const string Phrase = "Phrase du disque 4711";

    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Generate_WithoutOutput_WritesOnlyTheFile()
    {
        var result = _host.Run("answer", "generate", _directory.Save(Preset()));

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.StartsWith("version: 1", result.Output, StringComparison.Ordinal);
        Assert.Contains("username: paul", result.Output);
        Assert.Contains(Phrase, result.Output);
        Assert.DoesNotContain(Password, result.All);
        Assert.DoesNotContain(Phrase, result.Errors);
    }

    [Fact]
    public void Generate_NoSecrets_HasNoSecret()
    {
        var result = _host.Run("answer", "generate", _directory.Save(Preset()), "--format", "preseed", "--no-secrets");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("d-i passwd/username string paul", result.Output);
        Assert.DoesNotContain(Password, result.All);
        Assert.DoesNotContain(Phrase, result.All);
        Assert.DoesNotContain("$6$", result.All);
    }

    [Fact]
    public void Generate_InAFolder_WritesOneFilePerInstallation()
    {
        var preset = Preset();
        preset.Linux.Install.Profiles.Add(new() { Name = "Atelier", Disk = "/dev/sdb" });
        var path = _directory.Save(preset);
        var folder = _directory.File("reponses") + Path.DirectorySeparatorChar;

        Assert.Equal(ExitCodes.Success, _host.Run("answer", "generate", path, "-o", folder).ExitCode);
        Assert.Equal(2, Directory.GetFiles(folder).Length);

        var one = _host.Run("answer", "generate", path, "--profile", "atelier");
        Assert.Equal(ExitCodes.Success, one.ExitCode);
        Assert.Contains("/dev/sdb", one.Output);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("answer", "generate", path, "--profile", "absent").ExitCode);
    }

    [Fact]
    public void Generate_ForWindows_NamesTheOtherCommand()
    {
        var result = _host.Run("answer", "generate", _directory.Save(TestPresets.WithSecrets()));

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("ntlike unattend generate", result.Errors);
    }

    [Theory]
    [InlineData("autoinstall")]
    [InlineData("preseed")]
    [InlineData("desktop")]
    [InlineData("ubiquity")]
    [InlineData("kickstart")]
    [InlineData("autoyast")]
    [InlineData("agama")]
    [InlineData("archinstall")]
    public void Validate_AcceptsWhatGenerateWrites(string format)
    {
        var file = _directory.File("reponses.txt");
        Assert.Equal(ExitCodes.Success, _host.Run("answer", "generate", _directory.Save(Preset()), "--format", format, "-o", file).ExitCode);

        Assert.Equal(ExitCodes.Success, _host.Run("answer", "validate", file).ExitCode);
        Assert.Equal(ExitCodes.Success, _host.Run("answer", "validate", file, "--format", format).ExitCode);
    }

    [Fact]
    public void Validate_NamesTheLine()
    {
        var file = _directory.Write("auto.yaml", "#cloud-config\nautoinstall:\n  version: 1\n  storage: 12\n");

        var result = _host.Run("answer", "validate", file);

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("ligne 4", result.Errors);

        result = _host.Run("answer", "validate", file, "--json");
        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        var check = JsonDocument.Parse(result.Output).RootElement;
        Assert.False(check.GetProperty("valid").GetBoolean());
        Assert.Equal("autoinstall", check.GetProperty("format").GetString());
        Assert.Contains(check.GetProperty("problems").EnumerateArray(), p => p.TryGetProperty("line", out var line) && line.GetInt32() == 4);
    }

    [Fact]
    public void Validate_RefusesAnUnknownFormat()
    {
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("answer", "validate", _directory.Write("a.txt", "bonjour")).ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("answer", "validate", _directory.Write("b.txt", "x"), "--format", "word").ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("answer", "validate", _directory.File("absent.yaml")).ExitCode);
    }

    private static Preset Preset()
    {
        var preset = new Preset { Name = "Poste", System = PresetSystem.Linux };
        preset.Linux.Identity.Accounts.Add(new() { Name = "paul", Password = SecretValue.FromPlain(Password) });
        preset.Linux.Install.DiskPassphrase = SecretValue.FromPlain(Phrase);
        return preset;
    }
}
