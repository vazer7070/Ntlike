using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Cli.Tests.Commands;

/// <summary><c>ntlike linux</c>, avec un système simulé.</summary>
public sealed class LinuxCommandTests : IDisposable
{
    private readonly CliTestHost _host = new() { Width = 200 };

    public void Dispose() => _host.Dispose();

    [Fact]
    public void Status_describes_the_system()
    {
        var text = _host.Run("linux", "status");
        var json = _host.Run("linux", "status", "--json");

        Assert.Equal((ExitCodes.Success, ExitCodes.Success), (text.ExitCode, json.ExitCode));
        Assert.Contains("Ubuntu 26.04.1 LTS, x86_64", text.Output);
        Assert.Contains("3,0 Go", text.Output);
        var root = JsonDocument.Parse(json.Output).RootElement;
        Assert.True(root.GetProperty("ready").GetBoolean());
        Assert.Equal(("wsl", "ready", "none"), (root.GetProperty("kind").GetString(), root.GetProperty("state").GetString(), root.GetProperty("action").GetString()));
        Assert.Equal(200L * 1024 * 1024 * 1024, root.GetProperty("freeSpace").GetInt64());
        Assert.False(root.TryGetProperty("hostKey", out _));
    }

    [Theory]
    [InlineData(LinuxHostState.WslMissing, ExitCodes.Error, "ntlike linux install")]
    [InlineData(LinuxHostState.DistributionBroken, ExitCodes.Error, "ntlike linux repair")]
    [InlineData(LinuxHostState.RestartPending, ExitCodes.RestartRequired, "")]
    [InlineData(LinuxHostState.SshNotConfigured, ExitCodes.Error, "ntlike linux set --linux-host")]
    public void Status_names_the_command_that_helps(LinuxHostState state, int code, string advice)
    {
        _host.Linux.Status = new LinuxHostStatus(LinuxHostKind.Wsl, "WSL 2", state);

        var result = _host.Run("linux", "status");

        Assert.Equal(code, result.ExitCode);
        Assert.Contains(LinuxHostStates.Message(state), result.Output);
        Assert.Contains(advice, result.Output);
    }

    [Fact]
    public void Install_asks_then_shows_the_progress()
    {
        _host.Linux.Status = new LinuxHostStatus(LinuxHostKind.Wsl, "WSL 2", LinuxHostState.WslMissing);
        using var files = new TemporaryDirectory();
        var package = files.Write("wsl.msi", "x");

        var refused = _host.Run("linux", "install");
        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
        Assert.Contains("--yes", refused.Errors);
        Assert.DoesNotContain("install", _host.Linux.Calls);

        var installed = _host.Run("linux", "install", "--wsl-package", package, "--yes");
        Assert.Equal(ExitCodes.Success, installed.ExitCode);
        Assert.Equal(package, _host.Linux.Files!.WslPackage);
        Assert.Equal(
            ["Création de la distribution", "Installation des programmes   5 %", "Installation des programmes 100 %"],
            installed.Output.Split('\n').Select(l => l.TrimEnd()).Where(l => l.StartsWith("Création", StringComparison.Ordinal) || l.StartsWith("Installation", StringComparison.Ordinal)));

        _host.Linux.Calls.Clear();
        Assert.Equal(ExitCodes.Success, _host.Run("linux", "install").ExitCode);
        Assert.Equal(["status"], _host.Linux.Calls);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("linux", "install", "--distribution", files.File("absent.tar"), "--yes").ExitCode);
    }

    [Fact]
    public void Install_names_the_packages_of_another_system()
    {
        _host.Interactive = true;
        _host.Input.Add("n");
        _host.Linux.Status = new LinuxHostStatus(LinuxHostKind.Local, "Cet ordinateur", LinuxHostState.ToolsMissing) { MissingPrograms = ["mksquashfs", "xorriso"], CanInstallTools = true };

        var result = _host.Run("linux", "install");

        Assert.Equal(ExitCodes.Cancelled, result.ExitCode);
        Assert.Contains("Cet ordinateur : installer xorriso, squashfs-tools ?", result.All);
        Assert.Equal(["status"], _host.Linux.Calls);
    }

    [Fact]
    public void Install_can_ask_for_a_restart()
    {
        _host.Linux.Status = new LinuxHostStatus(LinuxHostKind.Wsl, "WSL 2", LinuxHostState.WslMissing);
        _host.Linux.Installed = new LinuxHostStatus(LinuxHostKind.Wsl, "WSL 2", LinuxHostState.RestartPending);

        var result = _host.Run("linux", "install", "--yes", "--json");

        Assert.Equal(ExitCodes.RestartRequired, result.ExitCode);
        Assert.Equal("restart", (string?)JsonNode.Parse(result.Output)!["action"]);
        Assert.Contains("Création de la distribution", result.Errors);
    }

    [Theory]
    [InlineData(LinuxHostState.RightsMissing, ExitCodes.NotElevated)]
    [InlineData(LinuxHostState.SshUnreachable, ExitCodes.RemoteServiceFailed)]
    [InlineData(LinuxHostState.WrongSystem, ExitCodes.WindowsRequired)]
    [InlineData(LinuxHostState.DistributionBroken, ExitCodes.Error)]
    public void Failures_have_their_exit_code(LinuxHostState state, int code)
    {
        _host.Linux.Failure = new LinuxHostException("Raison de l'échec.") { State = state };

        var result = _host.Run("linux", "repair", "--yes");

        Assert.Equal(code, result.ExitCode);
        Assert.Contains("Raison de l'échec.", result.Errors);
    }

    [Fact]
    public void Remove_clean_and_export()
    {
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("linux", "remove").ExitCode);
        Assert.Equal(ExitCodes.Success, _host.Run("linux", "remove", "--yes").ExitCode);
        Assert.Contains("3 Mo", _host.Run("linux", "clean").Output);
        Assert.Equal(3L * 1024 * 1024, (long)JsonNode.Parse(_host.Run("linux", "clean", "--json").Output)!["freed"]!);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("linux", "export").ExitCode);
        var file = _host.LinuxSettings.File("ntlike.tar.gz");
        Assert.Contains(file, _host.Run("linux", "export", "-o", file).Output);

        Assert.Equal(["remove", "clean", "clean", "export " + file], _host.Linux.Calls);
    }

    [Fact]
    public void Set_keeps_the_choice_beside_the_settings_of_the_window()
    {
        var settings = _host.LinuxSettings.Write("settings.json", """{ "workspaceRoot": "E:\\Atelier" }""");

        var result = _host.Run(
            "linux", "set", "--linux-host", "admin@srv-linux:2222", "--linux-host-key", FakeLinux.Key + "=", "--linux-password-env", "SSH_PASSWORD", "--cache-limit", "40",
            "--work-dir", "/srv/ntlike", "--mirror", "http://miroir.example/ubuntu", "--json");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var json = JsonNode.Parse(result.Output)!;
        Assert.Equal(("ssh", "admin@srv-linux:2222", FakeLinux.Key), ((string?)json["host"], (string?)json["ssh"], (string?)json["hostKey"]));
        var kept = JsonNode.Parse(File.ReadAllText(settings))!;
        Assert.Equal(@"E:\Atelier", (string?)kept["workspaceRoot"]);
        Assert.Equal("SSH_PASSWORD", (string?)kept["linux"]!["ssh"]!["password"]!["data"]);
        Assert.Equal(40, (int)kept["linux"]!["cacheLimit"]!);

        // Une option de commande ne change pas ce qui est gardé.
        _host.Run("linux", "status", "--linux-host", "local");
        var shown = _host.Run("linux", "set").Output;
        Assert.Contains("admin@srv-linux:2222", shown);
        Assert.Contains("/srv/ntlike", shown);

        Assert.Equal("/data/ntlike", (string?)JsonNode.Parse(_host.Run("linux", "set", "--work-dir", "/data", "--json").Output)!["workDirectory"]);
        Assert.Equal("auto", (string?)JsonNode.Parse(_host.Run("linux", "set", "--linux-host", "auto", "--json").Output)!["host"]);
    }

    [Theory]
    [InlineData("--linux-host", "a b")]
    [InlineData("--linux-host", "srv:0")]
    [InlineData("--linux-host-key", "SHA256:court")]
    [InlineData("--cache-limit", "-1")]
    [InlineData("--work-dir", "relatif")]
    [InlineData("--work-dir", "/")]
    [InlineData("--mirror", "ftp://x")]
    public void Set_refuses_wrong_values(string option, string value)
    {
        var result = _host.Run("linux", "set", $"{option}={value}");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.False(File.Exists(_host.LinuxSettings.File("settings.json")));
    }

    [Fact]
    public void Unknown_ssh_keys_are_shown_before_anything()
    {
        var refused = _host.Run("linux", "status", "--linux-host", "srv");
        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
        Assert.Contains("--linux-host-key " + FakeLinux.Key, refused.Errors);
        Assert.Equal(["key root@srv"], _host.Linux.Calls);

        _host.Linux.Calls.Clear();
        Assert.Equal(ExitCodes.Success, _host.Run("linux", "status", "--linux-host", "srv", "--linux-host-key", FakeLinux.Key).ExitCode);
        Assert.Equal(["status"], _host.Linux.Calls);

        _host.Interactive = true;
        _host.Input.Add("o");
        var kept = _host.Run("linux", "set", "--linux-host", "srv");
        Assert.Equal(ExitCodes.Success, kept.ExitCode);
        Assert.Contains(FakeLinux.Key, kept.Output);
        _host.Linux.Calls.Clear();
        Assert.Equal(ExitCodes.Success, _host.Run("linux", "status").ExitCode);
        Assert.Equal(["status"], _host.Linux.Calls);
    }

    [Fact]
    public void Tools_show_the_linux_programs()
    {
        _host.Linux.Status = _host.Linux.Status with { MissingPrograms = ["xorriso"] };

        Assert.Contains("absents : xorriso", _host.Run("tools").Output);
        Assert.Equal("xorriso", (string?)JsonNode.Parse(_host.Run("tools", "--json").Output)!["linux"]!["missingPrograms"]![0]);
    }

    [Fact]
    public void Exported_script_asks_its_secrets_or_reads_them_beside()
    {
        using var directory = new TemporaryDirectory();
        var preset = directory.Write("ubuntu.ntlike.json", """{ "name": "Ubuntu", "system": "linux", "linux": { "packages": { "remove": ["snapd"] } } }""");
        var script = directory.File("construction.sh");

        var refused = _host.Run("export-script", preset, "--source", directory.Write("x.iso", "x"), "-o", script, "--include-secrets", "--allow-errors");
        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);

        _host.Run("export-script", preset, "--source", directory.File("x.iso"), "-o", script, "--sensitive-dir", directory.File("secrets"), "--allow-errors", "--linux-host", "local");
        Assert.StartsWith("#!/bin/bash", File.ReadAllText(script), StringComparison.Ordinal);
    }
}
