using System.Diagnostics;
using System.Text;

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
        Assert.Contains(AppInfo.Version, output);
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

    private static string FindDotNet() =>
        Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } path && File.Exists(path) ? path : "dotnet";
}
