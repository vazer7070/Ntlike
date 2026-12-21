using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Tests.Unattend;

/// <summary>Fonction PowerShell de calcul des noms par modèle : syntaxe 5.1 et comportement (exécutée par pwsh s'il est installé).</summary>
public sealed class ComputerNamePatternScriptTests
{
    [Fact]
    public void Definition_is_windows_powershell_51() => ScriptChecks.AssertPowerShell51(ComputerNamePatternScript.Definition);

    [Fact]
    public void Invocation_quotes_the_pattern()
    {
        Assert.Equal("Get-NtlikeComputerNameFromPattern -Pattern 'PC-{SERIAL:8}'", ComputerNamePatternScript.Invocation("PC-{SERIAL:8}"));
        Assert.Equal("Get-NtlikeComputerNameFromPattern -Pattern 'L''ECOLE-{RANDOM}'", ComputerNamePatternScript.Invocation("L'ECOLE-{RANDOM}"));
    }

    [Theory]
    [InlineData("PC-{RANDOM:4}", "^PC-[A-HJ-NP-Z2-9]{4}$", false)]
    [InlineData("lab-{random}", "^LAB-[A-HJ-NP-Z2-9]{6}$", false)]
    [InlineData("{RANDOM:15}-SUFFIXE", "^[A-HJ-NP-Z2-9]{15}$", false)]
    [InlineData("{SERIAL}", "^PC$", true)]
    [InlineData("SALLE-{MAC:4}-", "^SALLE-?$", true)]
    public void Names_follow_the_documented_rules(string pattern, string expected, bool hardwareDependent)
    {
        var name = Run(pattern);
        if (name is null)
        {
            return;
        }

        // Sous Windows, le numéro de série et l'adresse MAC réels sont lus : seule la validité du nom est vérifiable.
        if (!hardwareDependent || !OperatingSystem.IsWindows())
        {
            Assert.Matches(new Regex(expected), name);
        }

        Assert.Null(UnattendValidation.CheckComputerName(name));
    }

    /// <summary>Exécute la fonction avec pwsh (sans carte réseau ni BIOS interrogeables : valeurs vides) ; null si pwsh est absent.</summary>
    private static string? Run(string pattern)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return null;
        }

        var directory = Directory.CreateTempSubdirectory("ntlike-name-");
        try
        {
            var path = Path.Combine(directory.FullName, "name.ps1");
            File.WriteAllText(path, ComputerNamePatternScript.Definition + "\n" + ComputerNamePatternScript.Invocation(pattern) + "\n", new UTF8Encoding(true));
            var start = new ProcessStartInfo("pwsh", ["-NoProfile", "-NonInteractive", "-File", path])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60_000))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("pwsh ne répond pas.");
            }

            Assert.True(process.ExitCode == 0, error.Result);
            return output.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? string.Empty;
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
