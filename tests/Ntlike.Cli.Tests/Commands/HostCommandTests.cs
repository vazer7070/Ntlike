using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>Commandes <c>ntlike host</c> avec un ordinateur simulé : le registre dit son nom, PowerShell rend un résultat choisi.</summary>
public sealed class HostCommandTests : IDisposable
{
    private readonly CliTestHost _host = CliTestHost.Windows();
    private readonly TemporaryDirectory _folder = new();

    private const string Compliant = """{"format":1,"kind":"ntlike-installed","written":"2026-12-29T08:00:00Z","preset":"Poste","computer":{"name":"PC-12","edition":"Professional","release":"25H2","version":"26200.6584"},"differences":[],"notes":[],"incomplete":false}""";

    private const string Different = """{"format":1,"kind":"ntlike-installed","written":"2026-12-29T08:00:00Z","preset":"Poste","computer":{"name":"PC-12","edition":"Professional","release":"25H2","version":"26200.6584"},"differences":[{"section":"services","kind":"different","name":"Spooler","expected":"désactivé","actual":"automatique"},{"section":"components","kind":"present","name":"Clipchamp","expected":"","actual":""}],"notes":["Présence non vérifiable : Outil"],"incomplete":false}""";

    public HostCommandTests()
    {
        var registry = new InMemoryRegistryEditor();
        const string version = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        registry.Set(version, "EditionID", RegistryValueType.String, "Professional");
        registry.Set(version, "DisplayVersion", RegistryValueType.String, "25H2");
        registry.Set(version, "CurrentBuildNumber", RegistryValueType.String, "26200");
        registry.Set(version, "UBR", RegistryValueType.DWord, "6584");
        registry.Set(@"HKLM\SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName", "ComputerName", RegistryValueType.String, "PC-12");
        registry.Set(@"HKLM\SYSTEM\CurrentControlSet\Control\Nls\Language", "InstallLanguage", RegistryValueType.String, "040C");
        _host.Services.AddSingleton<IRegistryEditor>(registry);
    }

    public void Dispose()
    {
        _host.Dispose();
        _folder.Dispose();
    }

    private string Preset()
    {
        var preset = new Preset { Name = "Poste" };
        preset.Components.RemoveAppx.Add("Clipchamp.Clipchamp");
        preset.Services.Remove.Add("DiagTrack");
        return _folder.Write("poste.ntlike.json", PresetSerializer.Save(preset));
    }

    /// <summary>Le script de comparaison écrit <paramref name="json"/> ; une section de correction rend <paramref name="exitCode"/>.</summary>
    private void Answer(string? json, int exitCode = 0) => _host.Runner.Handler = request =>
    {
        if (request.Arguments.IndexOf("-Output \"", StringComparison.Ordinal) is > 0 and var at && json is not null)
        {
            _host.Files.Add(request.Arguments[(at + 9)..].Split('"')[0], json);
        }

        return FakeProcessRunner.Ok(exitCode: exitCode);
    };

    [Fact]
    public void Info_ShowsThisComputer()
    {
        var result = _host.Run("host", "info", "--json");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var root = JsonDocument.Parse(result.Output).RootElement;
        Assert.Equal("PC-12", root.GetProperty("computer").GetString());
        Assert.Equal("26200.6584", root.GetProperty("version").GetString());
        Assert.Equal("fr-FR", root.GetProperty("language").GetString());
        Assert.Contains("PC-12", _host.Run("host", "info").Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_ExitCodeSaysWhetherTheComputerDiffers()
    {
        Answer(Compliant);
        var same = _host.Run("host", "check", Preset());
        Assert.Equal(ExitCodes.Success, same.ExitCode);
        Assert.Contains("PC-12 : Conforme", same.Output, StringComparison.Ordinal);

        Answer(Different);
        var html = _folder.File("poste.html");
        var other = _host.Run("host", "check", Preset(), "--users", "-o", html);
        Assert.Equal(ExitCodes.ChecksFailed, other.ExitCode);
        Assert.Contains("PC-12 : 2 différences", other.Output, StringComparison.Ordinal);
        Assert.Contains("Spooler : automatique au lieu de désactivé", other.Output, StringComparison.Ordinal);
        Assert.Contains("Clipchamp : présent", other.Output, StringComparison.Ordinal);
        Assert.Contains("Spooler", File.ReadAllText(html), StringComparison.Ordinal);
        Assert.Contains(" -Users", _host.Runner.Requests[^1].Arguments, StringComparison.Ordinal);

        // Ni script, ni résultat laissés dans l'espace de travail.
        Assert.DoesNotContain(_host.Files.Files.Keys, k => k.Contains("Installed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Check_WithoutResult_Fails()
    {
        Answer(null, 1);
        var result = _host.Run("host", "check", Preset(), "--json");

        Assert.Equal(ExitCodes.ExecutionFailed, result.ExitCode);
        Assert.Contains("La comparaison n'a pas abouti.", result.Errors, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_WhatIf_RunsNothing()
    {
        var result = _host.Run("host", "apply", Preset(), "--what-if");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Empty(_host.Runner.Requests);
        Assert.Contains("Services", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_NamesTheComputer_AndAsksToRestart()
    {
        var refused = _host.Run("host", "apply", Preset());
        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);

        _host.Interactive = true;
        _host.Input.Add("n");
        var asked = _host.Run("host", "apply", Preset());
        Assert.Equal(ExitCodes.Cancelled, asked.ExitCode);
        Assert.Contains("Modifier PC-12 (", asked.Output, StringComparison.Ordinal);
        Assert.Empty(_host.Runner.Requests);

        Answer(null, 3010);
        var done = _host.Run("host", "apply", Preset(), "--yes", "--users");
        Assert.True(done.ExitCode == ExitCodes.RestartRequired, done.All);
        Assert.Contains("PC-12 doit redémarrer.", done.Errors, StringComparison.Ordinal);
        Assert.Contains(_host.Runner.Requests, r => r.Arguments.Contains("-Section services -Computer \"PC-12\" -Users", StringComparison.Ordinal));
        Assert.Contains("Rapport : ", done.Output, StringComparison.Ordinal);

        // Une correction arrêtée n'est pas une construction à reprendre.
        Assert.Contains(_host.Files.Files, f => f.Key.EndsWith("rapport.json", StringComparison.OrdinalIgnoreCase) && f.Value.Contains("PC-12", StringComparison.Ordinal));
    }

    [Fact]
    public void Script_IsWrittenAnywhere()
    {
        using var linux = new CliTestHost();
        var output = _folder.File("poste.ps1");

        Assert.Equal(ExitCodes.Success, linux.Run("host", "script", Preset(), "-o", output).ExitCode);
        Assert.Contains("Clipchamp.Clipchamp", File.ReadAllText(output), StringComparison.Ordinal);
        Assert.Equal(ExitCodes.InvalidArguments, linux.Run("host", "script", Preset(), "-o", output).ExitCode);
    }

    [Fact]
    public void Commands_NeedWindowsAndElevation()
    {
        using var linux = new CliTestHost();
        Assert.Equal(ExitCodes.WindowsRequired, linux.Run("host", "info").ExitCode);
        using var user = CliTestHost.Windows(elevated: false);
        Assert.Equal(ExitCodes.NotElevated, user.Run("host", "check", Preset()).ExitCode);
    }
}
