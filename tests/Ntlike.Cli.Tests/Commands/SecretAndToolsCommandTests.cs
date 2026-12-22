using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using Ntlike.Platform.Windows;

namespace Ntlike.Cli.Tests.Commands;

public sealed class SecretCommandTests : IDisposable
{
    private readonly CliTestHost _host = CliTestHost.Windows(elevated: false);
    private readonly TemporaryDirectory _directory = new();

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Protect_FromStandardInput_PrintsOnlyTheJsonObject()
    {
        _host.StandardInput.Text = TestPresets.JoinPassword + "\r\n";

        var result = _host.Run("secret", "protect", "--stdin");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var secret = NtlikeJson.Deserialize<SecretValue>(result.Output)!;
        Assert.Equal(SecretStorage.Protected, secret.Storage);
        Assert.Equal("dpapi-user", secret.Protector);
        Assert.Equal(TestPresets.JoinPassword, _host.Protector.Unprotect(secret.Data!));
        Assert.Contains("Collez cet objet", result.Errors);
        Assert.DoesNotContain(TestPresets.JoinPassword, result.All);
    }

    [Fact]
    public void Protect_AsksTwiceAndMasksTheInput()
    {
        _host.Interactive = true;
        _host.Input.AddRange([TestPresets.JoinPassword, TestPresets.JoinPassword]);

        var result = _host.Run("secret", "protect");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("\"storage\": \"protected\"", result.Output);
        Assert.Contains("Confirmation", result.Output);
        Assert.DoesNotContain(TestPresets.JoinPassword, result.All);
    }

    [Fact]
    public void Protect_RefusesDifferentOrEmptyValues()
    {
        _host.Interactive = true;
        _host.Input.AddRange(["un", "deux"]);
        var different = _host.Run("secret", "protect");
        _host.StandardInput.Text = "\n";
        var empty = _host.Run("secret", "protect", "--stdin");

        Assert.Equal(ExitCodes.InvalidArguments, different.ExitCode);
        Assert.Contains("différentes", different.Errors);
        Assert.Equal(ExitCodes.InvalidArguments, empty.ExitCode);
        Assert.Contains("vide", empty.Errors);
    }

    /// <summary>Un secret tapé devant <c>--stdin</c> s'afficherait à l'écran.</summary>
    [Fact]
    public void Protect_StandardInputTypedByTheUser_IsRefused()
    {
        _host.StandardInput.IsRedirected = false;
        _host.StandardInput.Text = TestPresets.JoinPassword;

        var result = _host.Run("secret", "protect", "--stdin");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("entrée redirigée", result.Errors);
        Assert.Contains("sans --stdin", result.Errors);
        Assert.Equal(string.Empty, result.Output);
    }

    [Fact]
    public void Protect_NeverAcceptsTheValueAsAnArgument()
    {
        var result = _host.Run("secret", "protect", "MonMotDePasse");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Equal(string.Empty, result.Output);
    }

    [Fact]
    public void Protect_WithoutConsole_PointsToStandardInput()
    {
        var result = _host.Run("secret", "protect");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("--stdin", result.Errors);
    }

    [Fact]
    public void Protect_OtherScopesAndSystems_AreExplained()
    {
        using var linux = new CliTestHost();

        var scope = _host.Run("secret", "protect", "--stdin", "--scope", "LocalMachine");
        var system = linux.Run("secret", "protect", "--stdin");
        _host.StandardInput.Text = "x";
        var explicitScope = _host.Run("secret", "protect", "--stdin", "--scope", "currentuser");

        Assert.Equal(ExitCodes.InvalidArguments, scope.ExitCode);
        Assert.Contains("Portée non disponible", scope.Errors);
        Assert.Equal(ExitCodes.WindowsRequired, system.ExitCode);
        Assert.Contains("variable d'environnement", system.Errors);
        Assert.Equal(ExitCodes.Success, explicitScope.ExitCode);
    }

    [Fact]
    public void Check_ListsTheStorageAndTheStateButNeverTheValues()
    {
        var path = _directory.Save(PresetWithEveryStorage());
        _host.Host.Variables["NTLIKE_ADMIN"] = "Valeur-Environnement!45";

        var result = _host.Run("secret", "check", path, "--decrypt");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("unattend.localAccounts[0].password", result.Output);
        Assert.Contains("Mot de passe du compte local « admin »", result.Output);
        Assert.Contains("en clair", result.Output);
        Assert.Contains("chiffré (dpapi-user)", result.Output);
        Assert.Contains("variable d'environnement NTLIKE_ADMIN", result.Output);
        Assert.Contains("demandé à la construction", result.Output);
        Assert.Contains("1 secret(s) en clair", result.Output);
        Assert.All([.. TestPresets.Secrets, "Valeur-Environnement!45"], secret => Assert.DoesNotContain(secret, result.All));
        Assert.DoesNotContain(_host.Protector.Protect(TestPresets.JoinPassword), result.All);
    }

    [Fact]
    public void Check_UnavailableSecret_GivesExitCode3()
    {
        var path = _directory.Save(PresetWithEveryStorage());

        var result = _host.Run("secret", "check", path, "--json");

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        using var document = JsonDocument.Parse(result.Output);
        Assert.False(document.RootElement.GetProperty("valid").GetBoolean());
        var byPath = document.RootElement.GetProperty("secrets").EnumerateArray().ToDictionary(s => s.GetProperty("path").GetString()!);
        Assert.Equal("unavailable", byPath["unattend.administratorPassword"].GetProperty("status").GetString());
        Assert.Equal("NTLIKE_ADMIN", byPath["unattend.administratorPassword"].GetProperty("variable").GetString());
        Assert.Equal("available", byPath["unattend.localAccounts[0].password"].GetProperty("status").GetString());
        Assert.Equal("notVerified", byPath["domain.password"].GetProperty("status").GetString());
        Assert.Equal("askedAtBuild", byPath["deployment.fog.apiToken"].GetProperty("status").GetString());
        Assert.All(TestPresets.Secrets, secret => Assert.DoesNotContain(secret, result.All));
    }

    [Fact]
    public void Check_UndecipherableSecret_IsReported()
    {
        var preset = TestPresets.Simple();
        preset.Domain.Password = SecretValue.FromProtected("dpapi-user", "pas du base64");
        var path = _directory.Save(preset);

        var result = _host.Run("secret", "check", path, "--decrypt");

        Assert.Equal(ExitCodes.ValidationFailed, result.ExitCode);
        Assert.Contains("autre compte", result.Output);
    }

    [Fact]
    public void Check_Strict_RefusesPlainSecrets()
    {
        var path = _directory.Save(TestPresets.WithSecrets());

        Assert.Equal(ExitCodes.Success, _host.Run("secret", "check", path).ExitCode);
        Assert.Equal(ExitCodes.ValidationFailed, _host.Run("secret", "check", path, "--strict").ExitCode);
    }

    [Fact]
    public void Check_WithoutSecret()
    {
        var path = _directory.Save(TestPresets.Simple());

        var result = _host.Run("secret", "check", path, "--strict");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Aucun secret", result.Output);
    }

    [Fact]
    public void StandardInput_IsDecodedWhateverTheShell()
    {
        const string text = "Été@2026";
        var latin = Encoding.Latin1;

        Assert.Equal(text, StandardInput.Decode(Encoding.UTF8.GetBytes(text), latin));
        Assert.Equal(text, StandardInput.Decode([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)], latin));
        Assert.Equal(text, StandardInput.Decode([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)], latin));
        Assert.Equal(text, StandardInput.Decode(latin.GetBytes(text), latin));
        Assert.Equal("a\n", StandardInput.TrimFinalNewLine("a\n\n"));
        Assert.Equal("a", StandardInput.TrimFinalNewLine("a\r\n"));
        Assert.Equal("a ", StandardInput.TrimFinalNewLine("a "));
    }

    private Preset PresetWithEveryStorage()
    {
        var preset = TestPresets.WithSecrets();
        preset.Unattend.AdministratorPassword = SecretValue.FromEnvironment("NTLIKE_ADMIN");
        preset.Domain.Password = SecretValue.FromProtected("dpapi-user", _host.Protector.Protect(TestPresets.JoinPassword));
        preset.Deployment.Fog.ApiToken = SecretValue.PromptAtBuild();
        return preset;
    }
}

public sealed class ToolsCommandTests
{
    [Fact]
    public void Tools_OutsideWindows_ExplainsWhatIsPossible()
    {
        using var host = new CliTestHost();

        var text = host.Run("tools");
        var json = host.Run("tools", "--json");

        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Contains("dism.exe — recherché dans le PATH", text.Output);
        Assert.Contains("la construction d'une image exige Windows", text.Output);
        using var document = JsonDocument.Parse(json.Output);
        Assert.False(document.RootElement.GetProperty("isWindows").GetBoolean());
        Assert.False(document.RootElement.GetProperty("canBuild").GetBoolean());
        Assert.False(document.RootElement.GetProperty("adk").GetProperty("installed").GetBoolean());
        Assert.False(document.RootElement.TryGetProperty("oscdimg", out _));
    }

    [Fact]
    public void Tools_OnWindowsWithTheAdk()
    {
        const string adk = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit";
        string[] files =
        [
            @"C:\Windows\System32\dism.exe",
            @"C:\Windows\System32\reg.exe",
            @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe",
            adk + @"\Deployment Tools\amd64\DISM\dism.exe",
            adk + @"\Deployment Tools\amd64\Oscdimg\oscdimg.exe",
        ];
        using var host = CliTestHost.Windows();
        host.Services.AddSingleton(new WindowsToolLocator(new ToolProbe
        {
            FileExists = path => files.Contains(path, StringComparer.OrdinalIgnoreCase),
            DirectoryExists = path => files.Any(f => f.StartsWith(path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)),
            GetFileVersion = path => path.StartsWith(adk, StringComparison.OrdinalIgnoreCase) ? new Version(10, 0, 26100, 2454) : new Version(10, 0, 22621, 1),
            SystemRoot = @"C:\Windows",
            ProgramFilesX86 = @"C:\Program Files (x86)",
        }));

        var text = host.Run("tools");
        var json = host.Run("tools", "--json");

        Assert.Contains(adk + @"\Deployment Tools\amd64\DISM\dism.exe (10.0.26100.2454) — ADK", text.Output);
        Assert.Contains("DISM du système", text.Output);
        Assert.Contains("oscdimg.exe", text.Output);
        Assert.Contains("droits d'administrateur", text.Output);
        using var document = JsonDocument.Parse(json.Output);
        var root = document.RootElement;
        Assert.True(root.GetProperty("canBuild").GetBoolean());
        Assert.Equal("adk", root.GetProperty("dism").GetProperty("source").GetString());
        Assert.Equal("10.0.22621.1", root.GetProperty("systemDism").GetProperty("version").GetString());
        Assert.True(root.GetProperty("adk").GetProperty("installed").GetBoolean());
        Assert.False(root.TryGetProperty("winPEAddon", out _));
    }
}
