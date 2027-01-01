using System.Diagnostics;
using System.Text;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Media;

/// <summary>Résultat de l'exécution d'un script par <see cref="PwshRunner"/>.</summary>
public sealed record PwshResult(int ExitCode, string Output)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>
/// Exécute réellement un script PowerShell (tests de comportement des scripts générés, sur des dossiers temporaires et des outils simulés) :
/// avec Windows PowerShell 5.1 sous Windows, avec <c>pwsh</c> ailleurs. Sous Linux, les cmdlets de fichiers de PowerShell acceptent « \ »
/// comme séparateur, ce qui permet d'exécuter les scripts du module sans Windows.
/// </summary>
public static class PwshRunner
{
    private const string Launcher = """
        param([Parameter(Mandatory = $true)][string]$Path)

        """ + PowerShellEngine.RestoreVariables + """

        $global:LASTEXITCODE = 0
        & $Path
        exit $LASTEXITCODE
        """;

    public static bool IsAvailable => PowerShellEngine.Product is not null;

    /// <summary>Exécute le script (fichier temporaire UTF-8 avec BOM) ; <paramref name="environment"/> complète l'environnement.</summary>
    public static PwshResult Run(string script, IReadOnlyDictionary<string, string>? environment = null, string? workingDirectory = null) =>
        Run(PowerShellEngine.Product, script, environment, workingDirectory);

    /// <summary>De même avec PowerShell 7, qui lance les scripts de <c>tests/EndToEnd</c>.</summary>
    public static PwshResult RunSeven(string script, IReadOnlyDictionary<string, string>? environment = null, string? workingDirectory = null) =>
        Run(PowerShellEngine.Seven, script, environment, workingDirectory);

    private static PwshResult Run(string? executable, string script, IReadOnlyDictionary<string, string>? environment, string? workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(script);
        var engine = executable ?? throw new InvalidOperationException("pwsh est introuvable.");
        var directory = Directory.CreateTempSubdirectory("ntlike-run-");
        try
        {
            var path = Path.Combine(directory.FullName, "script.ps1");
            var launcher = Path.Combine(directory.FullName, "launcher.ps1");
            File.WriteAllText(path, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            var start = new ProcessStartInfo(engine)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = workingDirectory ?? directory.FullName,
            };
            start.Environment["NO_COLOR"] = "1";
            string[] file = [path];
            if (PowerShellEngine.Apply(start, engine, environment))
            {
                File.WriteAllText(launcher, Launcher, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                file = [launcher, path];
            }

            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File" }.Concat(file))
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start) ?? throw new InvalidOperationException("Impossible de lancer PowerShell.");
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

/// <summary>Voir <see cref="PowerShellFactAttribute"/>.</summary>
public sealed class PowerShellTheoryAttribute : TheoryAttribute
{
    public PowerShellTheoryAttribute() => Skip = new PowerShellFactAttribute().Skip;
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
