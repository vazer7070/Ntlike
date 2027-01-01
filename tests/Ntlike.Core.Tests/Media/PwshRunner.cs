using System.Diagnostics;
using System.Text;

namespace Ntlike.Core.Tests.Media;

/// <summary>Résultat de l'exécution d'un script par <see cref="PwshRunner"/>.</summary>
public sealed record PwshResult(int ExitCode, string Output)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>
/// Exécute réellement un script PowerShell avec <c>pwsh</c> (tests de comportement des scripts générés, sur des
/// dossiers temporaires et des outils simulés). Sous Linux, les cmdlets de fichiers de PowerShell acceptent « \ »
/// comme séparateur, ce qui permet d'exécuter les scripts du module sans Windows.
/// </summary>
public static class PwshRunner
{
    private static readonly Lazy<string?> Pwsh = new(Find);

    public static bool IsAvailable => Pwsh.Value is not null;

    /// <summary>Chemin de <c>pwsh</c> ; null s'il est absent.</summary>
    internal static string? ExecutablePath => Pwsh.Value;

    /// <summary>
    /// Exécute le script (fichier temporaire UTF-8 avec BOM) ; <paramref name="environment"/> complète l'environnement.
    /// <paramref name="executable"/> remplace <c>pwsh</c> (ex. Windows PowerShell 5.1 <c>powershell.exe</c>).
    /// </summary>
    public static PwshResult Run(
        string script,
        IReadOnlyDictionary<string, string>? environment = null,
        string? workingDirectory = null,
        string? executable = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        var pwsh = executable ?? Pwsh.Value ?? throw new InvalidOperationException("pwsh est introuvable.");
        var directory = Directory.CreateTempSubdirectory("ntlike-run-");
        try
        {
            var path = Path.Combine(directory.FullName, "script.ps1");
            File.WriteAllText(path, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            var start = new ProcessStartInfo(pwsh, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", path])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = workingDirectory ?? directory.FullName,
            };
            start.Environment["NO_COLOR"] = "1";
            if (executable is not null)
            {
                // Hérités de pwsh, les modules de PowerShell 7 empêcheraient Windows PowerShell de charger les siens.
                start.Environment.Remove("PSModulePath");
            }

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
                throw new TimeoutException("Script PowerShell trop long.");
            }

            return new PwshResult(process.ExitCode, stdout.Result + stderr.Result);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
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

/// <summary>Test exécuté uniquement si <c>pwsh</c> est installé (obligatoire si <c>NTLIKE_REQUIRE_PWSH=1</c>).</summary>
public sealed class PowerShellFactAttribute : FactAttribute
{
    public PowerShellFactAttribute()
    {
        if (!PwshRunner.IsAvailable && Environment.GetEnvironmentVariable("NTLIKE_REQUIRE_PWSH") != "1")
        {
            Skip = "pwsh est introuvable.";
        }
    }
}

/// <summary>Test avec des outils simulés par des scripts shell (robocopy, oscdimg) : hors Windows et avec <c>pwsh</c>.</summary>
public sealed class UnixPowerShellFactAttribute : FactAttribute
{
    public UnixPowerShellFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "Outils simulés par des scripts shell : hors Windows uniquement.";
        }
        else if (!PwshRunner.IsAvailable && Environment.GetEnvironmentVariable("NTLIKE_REQUIRE_PWSH") != "1")
        {
            Skip = "pwsh est introuvable.";
        }
    }
}
