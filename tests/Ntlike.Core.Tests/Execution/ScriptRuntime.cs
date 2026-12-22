using System.Diagnostics;
using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Dossier temporaire supprimé à la fin du test.</summary>
public sealed class TempDirectory : IDisposable
{
    public TempDirectory(string prefix = "ntlike-exec-")
    {
        FullName = Directory.CreateTempSubdirectory(prefix).FullName;
    }

    public string FullName { get; }

    public string Combine(params string[] parts) => Path.Combine([FullName, .. parts]);

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(FullName, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(FullName, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Résultat d'un script exécuté par <c>pwsh</c>.</summary>
public sealed record ScriptRun(int ExitCode, string Output, string Errors)
{
    public override string ToString() => $"code {ExitCode}{Environment.NewLine}{Output}{Environment.NewLine}{Errors}";
}

/// <summary>
/// Exécution réelle des scripts exportés par <c>pwsh</c> (hors Windows, avec <c>/bin/sh</c> pour les commandes des plans
/// de test). Les tests concernés se terminent sans rien vérifier si l'environnement ne le permet pas, sauf si
/// <c>NTLIKE_REQUIRE_PWSH=1</c>.
/// </summary>
public static class ScriptRuntime
{
    public const string Shell = "/bin/sh";

    private static readonly Lazy<string?> PwshPath = new(FindPwsh);

    public static string Pwsh => PwshPath.Value ?? throw new InvalidOperationException("pwsh introuvable.");

    /// <summary>Vrai si les scripts peuvent être exécutés ici ; sinon le test doit s'arrêter (succès sans vérification).</summary>
    public static bool Available()
    {
        if (!OperatingSystem.IsWindows() && File.Exists(Shell) && PwshPath.Value is not null)
        {
            return true;
        }

        if (!OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("NTLIKE_REQUIRE_PWSH") == "1")
        {
            Assert.Fail("pwsh et /bin/sh sont requis (NTLIKE_REQUIRE_PWSH=1) mais introuvables.");
        }

        return false;
    }

    /// <summary>Outils du script : DISM et reg.exe factices éventuels, <c>pwsh</c> à la place de <c>powershell.exe</c>.</summary>
    public static TestTools Tools(string? dismPath = null, string? regPath = null) => new()
    {
        DismPath = dismPath ?? "dism-absent",
        RegPath = regPath ?? "reg-absent",
        PowerShellPath = Pwsh,
    };

    /// <summary>Exporte le plan (sans exigence d'administrateur) et l'exécute avec un journal et un dossier temporaire locaux.</summary>
    public static ScriptRun Export(BuildPlan plan, TempDirectory directory, ScriptExportOptions? options = null, params string[] arguments)
    {
        var script = new PowerShellScriptExporter().Export(plan, options ?? new ScriptExportOptions { RequireAdministrator = false, Tools = Tools() });
        return RunLocal(script, directory, arguments);
    }

    /// <summary>Exécute un script exporté avec un journal et un dossier temporaire locaux.</summary>
    public static ScriptRun RunLocal(string script, TempDirectory directory, params string[] arguments) =>
        Run(script, directory, ["-LogPath", directory.Combine("journal.log"), "-TempDirectory", directory.Combine("temp"), .. arguments]);

    /// <summary>Insère du code entre les fonctions communes et le plan : il peut remplacer des fonctions propres à Windows.</summary>
    public static string InsertBeforePlan(string script, string code)
    {
        const string start = "try {\r\n    Initialize-NtlRun";
        var index = script.IndexOf(start, StringComparison.Ordinal);
        Assert.True(index > 0 && script.IndexOf(start, index + 1, StringComparison.Ordinal) < 0, "Début du plan introuvable dans le script exporté.");
        return script[..index] + code + "\r\n" + script[index..];
    }

    /// <summary>Enregistre le script (UTF-8 avec BOM) puis l'exécute par <c>pwsh -NoProfile -NonInteractive -File</c>.</summary>
    public static ScriptRun Run(string script, TempDirectory directory, IEnumerable<string> arguments)
    {
        var path = directory.Combine("plan.ps1");
        File.WriteAllText(path, script, PowerShellScriptExporter.FileEncoding);
        var start = new ProcessStartInfo(Pwsh)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = directory.FullName,
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-File", path }.Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["NO_COLOR"] = "1";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Impossible de lancer pwsh.");
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("Script exporté trop long.");
        }

        return new ScriptRun(process.ExitCode, output.Result, errors.Result);
    }

    /// <summary>Commande <c>/bin/sh -c "…"</c> (arguments au format MSVCRT, comme dans un plan).</summary>
    public static RunProcessAction Sh(string command) => new(Shell, "-c " + CommandLine.QuoteAlways(command));

    /// <summary>Ajoute une ligne au fichier <paramref name="file"/>.</summary>
    public static RunProcessAction Append(string file, string text) => Sh($"echo {text} >> '{file}'");

    /// <summary>Lignes d'un fichier, ou aucune s'il n'existe pas.</summary>
    public static IReadOnlyList<string> Lines(string file) =>
        File.Exists(file) ? File.ReadAllLines(file) : [];

    /// <summary>Rend un fichier exécutable (script DISM factice).</summary>
    public static void MakeExecutable(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static string? FindPwsh()
    {
        var name = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
