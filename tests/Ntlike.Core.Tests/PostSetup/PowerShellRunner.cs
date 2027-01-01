using System.Diagnostics;
using System.Text;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>Résultat de l'exécution d'un script.</summary>
internal sealed record PowerShellRun(int ExitCode, string StandardOutput, string StandardError);

/// <summary>
/// Exécute un script avec Windows PowerShell 5.1 sous Windows, avec <c>pwsh</c> (PowerShell 7) ailleurs, pour vérifier le comportement des
/// scripts générés. Les tests qui l'utilisent s'arrêtent sans échec si <c>pwsh</c> est absent
/// (<see cref="TestSupport.ScriptChecks.PowerShellAvailable"/>).
/// </summary>
internal static class PowerShellRunner
{
    /// <summary>
    /// Lance le script demandé après avoir forcé la sortie en UTF-8 : sous Windows, la sortie redirigée suit
    /// sinon la page de codes OEM de la console (437, 850…) et les accents ne sont pas relus correctement.
    /// </summary>
    private const string Utf8Launcher = """
        param([Parameter(Mandatory = $true)][string]$Path, [switch]$Resume, [string]$Trigger)
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)

        """ + PowerShellEngine.Prepare + """

        if ($Resume) { & $Path -Resume } elseif ($Trigger) { & $Path -Trigger $Trigger } else { & $Path }
        exit $LASTEXITCODE
        """;

    /// <summary>
    /// Ligne à exécuter avant de remplacer <c>%SystemRoot%</c> : Windows y cherche ses fournisseurs réseau à la première connexion.
    /// </summary>
    public static string Connect(string url) => $$"""
        & {
            try { [void][Net.WebRequest]::Create('{{url}}').GetResponse() } catch { }
            $listener = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Loopback, 0)
            $listener.Start()
            $request = [Net.WebRequest]::Create('http://127.0.0.1:' + $listener.LocalEndpoint.Port + '/')
            $request.Method = 'POST'
            $request.ContentLength = 2
            $stream = $request.GetRequestStream()
            $stream.Write([byte[]](123, 125), 0, 2)
            $stream.Close()
            $request.Abort()
            $listener.Stop()
        }

        """;

    /// <summary>
    /// Écrit le script (UTF-8 avec BOM) dans un dossier temporaire et l'exécute. Sans <c>exit</c> explicite, le code de sortie
    /// est 0 (1 après une erreur bloquante), quels que soient les programmes lancés par le script.
    /// </summary>
    public static PowerShellRun Run(string script, IReadOnlyDictionary<string, string>? environment = null) => Run(script, environment, null);

    /// <summary>De même avec Windows PowerShell 5.1, hors duquel le script n'a pas de sens.</summary>
    public static PowerShellRun RunWindowsPowerShell(string script) =>
        Run(script, null, PowerShellEngine.Desktop ?? throw new InvalidOperationException("Windows PowerShell 5.1 n'existe que sous Windows."));

    /// <summary>De même avec PowerShell 7.</summary>
    public static PowerShellRun RunSeven(string script, IReadOnlyDictionary<string, string>? environment = null) =>
        Run(script, environment, PowerShellEngine.Seven ?? throw new InvalidOperationException("pwsh est introuvable."));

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
        var engine = executable ?? PowerShellEngine.Product ?? throw new InvalidOperationException("pwsh est introuvable.");
        var launcherDirectory = Directory.CreateTempSubdirectory("ntlike-pwsh-launcher-");
        try
        {
            var launcher = Path.Combine(launcherDirectory.FullName, "launcher.ps1");
            File.WriteAllText(launcher, Utf8Launcher, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            return Start(engine, launcher, path, environment, resume, trigger);
        }
        finally
        {
            launcherDirectory.Delete(recursive: true);
        }
    }

    private static PowerShellRun Start(string engine, string launcher, string path, IReadOnlyDictionary<string, string>? environment, bool resume, string? trigger)
    {
        string[] arguments = ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", launcher, path, .. resume ? new[] { "-Resume" } : [], .. trigger is null ? [] : new[] { "-Trigger", trigger }];
        var start = new ProcessStartInfo(engine, arguments)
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
        PowerShellEngine.Apply(start, engine, environment);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Impossible de lancer PowerShell.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        TestProgram.End(process, 120, stdout, stderr);
        return new PowerShellRun(process.ExitCode, stdout.Result, stderr.Result);
    }
}
