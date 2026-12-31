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
    /// <summary>
    /// Lance le script demandé après avoir forcé la sortie en UTF-8 : sous Windows, la sortie redirigée de <c>pwsh</c> suit
    /// sinon la page de codes OEM de la console (437, 850…) et les accents ne sont pas relus correctement.
    /// </summary>
    private const string Utf8Launcher = """
        param([Parameter(Mandatory = $true)][string]$Path, [switch]$Resume, [string]$Trigger)
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
        if ($Resume) { & $Path -Resume } elseif ($Trigger) { & $Path -Trigger $Trigger } else { & $Path }
        exit $LASTEXITCODE
        """;

    private static readonly Lazy<string?> Pwsh = new(Find);

    /// <summary>
    /// Ligne à exécuter avant de remplacer <c>%SystemRoot%</c> : Windows y cherche ses fournisseurs réseau à la première connexion.
    /// </summary>
    public static string Connect(string url) => $"try {{ [void][Net.WebRequest]::Create('{url}').GetResponse() }} catch {{ }}\n";

    /// <summary>
    /// Écrit le script (UTF-8 avec BOM) dans un dossier temporaire et l'exécute. Sans <c>exit</c> explicite, le code de sortie
    /// est 0 (1 après une erreur bloquante), quels que soient les programmes lancés par le script.
    /// </summary>
    public static PowerShellRun Run(string script, IReadOnlyDictionary<string, string>? environment = null) => Run(script, environment, null);

    /// <summary>De même avec Windows PowerShell 5.1.</summary>
    public static PowerShellRun RunWindowsPowerShell(string script) =>
        Run(script, null, Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));

    private static PowerShellRun Run(string script, IReadOnlyDictionary<string, string>? environment, string? executable)
    {
        var directory = Directory.CreateTempSubdirectory("ntlike-pwsh-");
        try
        {
            var path = Path.Combine(directory.FullName, "script.ps1");
            File.WriteAllText(path, script + "\r\nexit 0\r\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            return RunFile(path, environment, executable: executable);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Exécute un fichier .ps1 existant (sortie console en UTF-8, délai maximal de deux minutes), avec <c>-Resume</c>, <c>-Trigger</c>, ou sans rien.</summary>
    public static PowerShellRun RunFile(string path, IReadOnlyDictionary<string, string>? environment = null, bool resume = false, string? trigger = null, string? executable = null)
    {
        var pwsh = executable ?? Pwsh.Value ?? throw new InvalidOperationException("pwsh est introuvable.");
        var launcherDirectory = Directory.CreateTempSubdirectory("ntlike-pwsh-launcher-");
        try
        {
            var launcher = Path.Combine(launcherDirectory.FullName, "launcher.ps1");
            File.WriteAllText(launcher, Utf8Launcher, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            return Start(pwsh, launcher, path, environment, resume, trigger);
        }
        finally
        {
            launcherDirectory.Delete(recursive: true);
        }
    }

    private static PowerShellRun Start(string pwsh, string launcher, string path, IReadOnlyDictionary<string, string>? environment, bool resume, string? trigger)
    {
        string[] arguments = ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", launcher, path, .. resume ? new[] { "-Resume" } : [], .. trigger is null ? [] : new[] { "-Trigger", trigger }];
        var start = new ProcessStartInfo(pwsh, arguments)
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
        if (Path.GetFileName(pwsh) == "powershell.exe")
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
