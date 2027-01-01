using System.Diagnostics;
using System.Text;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Registry;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.Cli.Tests;

/// <summary>Exécute le vrai programme avec une sortie redirigée (sans terminal), comme dans un script ou une chaîne d'intégration.</summary>
public class RealProcessTests
{
    [Fact]
    public async Task RedirectedOutput_IsCompleteAndPlain()
    {
        var (exitCode, output, errors) = await RunAsync("version");

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Empty(errors);
        Assert.Contains("NTLike", output);
        Assert.Contains(NtlikeVersion.Display(NtlikeVersion.Current), output);
        Assert.Contains("Architecture", output);
        Assert.DoesNotContain("…", output);
        Assert.DoesNotContain('\u001b', output);
    }

    [Fact]
    public async Task UsageErrors_GoToStandardError()
    {
        var (exitCode, output, errors) = await RunAsync("commande-inconnue");

        Assert.Equal(ExitCodes.InvalidArguments, exitCode);
        Assert.Empty(output);
        Assert.Contains("Commande inconnue : « commande-inconnue ».", errors);
        Assert.DoesNotContain('\u001b', errors);
    }

    [Fact]
    public async Task OptionWithoutValue_IsRefusedBeforeTheCommandRuns()
    {
        var (exitCode, output, errors) = await RunAsync("preset", "new", "--name");

        Assert.Equal(ExitCodes.InvalidArguments, exitCode);
        Assert.Empty(output);
        Assert.Contains("L'option --name attend une valeur.", errors);
    }

    [Fact]
    public async Task AnswerFile_IsWrittenUnchangedOnStandardOutput()
    {
        using var directory = new TemporaryDirectory();
        var preset = TestPresets.WithSecrets();
        preset.Unattend.LocalAccounts[0].DisplayName = "Rédactrice";

        var (exitCode, output, errors) = await RunAsync("unattend", "generate", directory.Save(preset));

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Equal(
            new UnattendGenerator().Generate(new UnattendRequest { Scenario = UnattendScenario.MediaInstall, Options = preset.Unattend, Domain = preset.Domain }),
            output);
        Assert.Contains("Avertissement", errors);
        Assert.All(TestPresets.Secrets, secret => Assert.DoesNotContain(secret, errors));
    }

    [Fact]
    public async Task Tables_AreNeverTruncatedWhenRedirected()
    {
        var (exitCode, output, _) = await RunAsync("catalog", "list", "services");

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.DoesNotContain("…", output);
        Assert.DoesNotContain('\u001b', output);
        Assert.All(ServiceCatalog.Default.Entries, service => Assert.Contains(service.Id, output));
    }

    /// <summary>Lance <c>dotnet ntlike.dll</c> (copié à côté des tests par la référence de projet).</summary>
    internal static async Task<(int ExitCode, string Output, string Errors)> RunAsync(params string[] args)
    {
        var assembly = typeof(Program).Assembly.Location;
        var info = new ProcessStartInfo(FindDotNet())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        info.ArgumentList.Add(assembly);
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        // Reproduit le défaut observé sans terminal : Console.BufferWidth vaut alors -1 ou 0 et Spectre n'affichait que « … ».
        info.Environment["TERM"] = "linux";
        info.Environment.Remove("NO_COLOR");
        info.Environment.Remove(ExceptionHandler.DebugVariable);

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Le processus n'a pas démarré.");
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, (await output).TrimStart('\ufeff'), (await errors).TrimStart('\ufeff'));
    }

    internal static string FindDotNet() =>
        Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } path && File.Exists(path) ? path : "dotnet";
}
