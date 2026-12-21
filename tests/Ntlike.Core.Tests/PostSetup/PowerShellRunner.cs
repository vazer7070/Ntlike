using System.Diagnostics;
using System.Text;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>Résultat de l'exécution d'un script par <c>pwsh</c>.</summary>
internal sealed record PowerShellRun(int ExitCode, string StandardOutput, string StandardError);

/// <summary>
/// Exécute un script avec <c>pwsh</c> (PowerShell 7, seul disponible hors de Windows) pour vérifier le comportement des
/// scripts générés. Les tests qui l'utilisent s'arrêtent sans échec si <c>pwsh</c> est absent
/// (<see cref="TestSupport.ScriptChecks.PowerShellAvailable"/>).
/// </summary>
internal static class PowerShellRunner
{
    private static readonly Lazy<string?> Pwsh = new(Find);

    /// <summary>Écrit le script (UTF-8 avec BOM) dans un dossier temporaire et l'exécute.</summary>
    public static PowerShellRun Run(string script, IReadOnlyDictionary<string, string>? environment = null)
    {
        var directory = Directory.CreateTempSubdirectory("ntlike-pwsh-");
        try
        {
            var path = Path.Combine(directory.FullName, "script.ps1");
            File.WriteAllText(path, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            return RunFile(path, environment);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Exécute un fichier .ps1 existant (sortie console en UTF-8, délai maximal de deux minutes).</summary>
    public static PowerShellRun RunFile(string path, IReadOnlyDictionary<string, string>? environment = null)
    {
        var pwsh = Pwsh.Value ?? throw new InvalidOperationException("pwsh est introuvable.");
        var start = new ProcessStartInfo(pwsh, ["-NoLogo", "-NoProfile", "-NonInteractive", "-File", path])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(path)!,
        };
        start.Environment["POWERSHELL_TELEMETRY_OPTOUT"] = "1";
        start.Environment["POWERSHELL_UPDATECHECK"] = "Off";
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Impossible de lancer pwsh.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("Exécution PowerShell trop longue.");
        }

        process.WaitForExit();
        return new PowerShellRun(process.ExitCode, stdout.Result, stderr.Result);
    }

    private static string? Find()
    {
        var name = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        return path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d, name))
            .FirstOrDefault(File.Exists);
    }
}
