using System.Text.RegularExpressions;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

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

    [Fact]
    public void Reserved_numeric_or_single_character_results_are_avoided()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        // Une fonction du même nom que la cmdlet est prioritaire : le numéro de série lu est celui du scénario.
        var serials = ComputerNameRules.ReservedNameList.Split(' ').Concat(["x", "7", "0123456789012345", "---", "", "PC", "é", "a-", "Default string"]).ToList();
        var script = ComputerNamePatternScript.Definition + "\n"
            + "function Get-CimInstance { param($ClassName, $Filter, $ErrorAction) if ($ClassName -eq 'Win32_BIOS') { [pscustomobject]@{ SerialNumber = $script:serial } } }\n"
            + $"foreach ($script:serial in {PowerShellLiteral.Array(serials)}) {{ Write-Output ('{{0}}={{1}}' -f $script:serial, ({ComputerNamePatternScript.Invocation("{SERIAL:15}")})) }}\n";

        var run = PowerShellRunner.Run(script);

        Assert.True(run.ExitCode == 0, run.StandardError);
        var names = run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.Split('=')).ToList();
        Assert.Equal(serials.Count, names.Count);
        Assert.All(names, n => Assert.Null(ComputerNameRules.Check(n[1])));
        Assert.All(names.Take(serials.Count - 9), n => Assert.Equal(ComputerNameRules.SafePrefix + n[0], n[1]));
        Assert.Equal(["PC-X", "PC7", "PC1234567890123", "PC", "PC", "PC", "PC", "PC-A", "DEFAULTSTRING"], names.TakeLast(9).Select(n => n[1]));
    }

    /// <summary>Exécute la fonction avec pwsh (sans carte réseau ni BIOS interrogeables : valeurs vides) ; null si pwsh est absent.</summary>
    private static string? Run(string pattern)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return null;
        }

        var run = PowerShellRunner.Run(ComputerNamePatternScript.Definition + "\n" + ComputerNamePatternScript.Invocation(pattern) + "\n");
        Assert.True(run.ExitCode == 0, run.StandardError);
        return run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? string.Empty;
    }
}
