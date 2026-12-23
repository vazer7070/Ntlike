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
    [InlineData("PC-{SERIAL:6}", "^PC-[A-HJ-NP-Z2-9]{6}$", true)]
    [InlineData("SALLE-{MAC:4}-", "^SALLE-[A-HJ-NP-Z2-9]{4}$", true)]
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
        var serials = ComputerNameRules.ReservedNameList.Split(' ').Where(n => n.Distinct().Count() > 1).Concat(["2012345678901234", "PC", "a-b"]).ToList();
        var script = Log + ComputerNamePatternScript.Definition + "\n"
            + "function Get-CimInstance { param($ClassName, $Filter, $ErrorAction) if ($ClassName -eq 'Win32_BIOS') { [pscustomobject]@{ SerialNumber = $script:serial } } }\n"
            + $"foreach ($script:serial in {PowerShellLiteral.Array(serials)}) {{ Write-Output ('{{0}}={{1}}' -f $script:serial, ({ComputerNamePatternScript.Invocation("{SERIAL:15}")})) }}\n";

        var run = PowerShellRunner.Run(script);

        Assert.True(run.ExitCode == 0, run.StandardError);
        var names = run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.Split('=')).ToList();
        Assert.Equal(serials.Count, names.Count);
        Assert.All(names, n => Assert.Null(ComputerNameRules.Check(n[1])));
        Assert.All(names.Take(serials.Count - 3), n => Assert.Equal(ComputerNameRules.SafePrefix + n[0], n[1]));
        Assert.Equal(["PC2345678901234", "PC", "AB"], names.TakeLast(3).Select(n => n[1]));
    }

    /// <summary>Identifiants absents ou laissés par défaut par le constructeur : l'autre identifiant, sinon des caractères aléatoires.</summary>
    [Theory]
    [InlineData("WS-{SERIAL:7}", "To be filled by O.E.M.", "", "^WS-[A-HJ-NP-Z2-9]{7}$", true)]
    [InlineData("WS-{SERIAL:7}", "Default string", "00:15:5D:01:AB:CD", "^WS-D01ABCD$", true)]
    [InlineData("WS-{SERIAL:7}", " system serial number ", "00:15:5D:01:AB:CD", "^WS-D01ABCD$", true)]
    [InlineData("WS-{SERIAL:7}", "0", "00:15:5D:01:AB:CD", "^WS-D01ABCD$", true)]
    [InlineData("WS-{SERIAL:7}", "0000-0000", "00:00:00:00:00:00", "^WS-[A-HJ-NP-Z2-9]{7}$", true)]
    [InlineData("WS-{SERIAL:7}", "5CG1234XYZ", "", "^WS-1234XYZ$", false)]
    [InlineData("COMPTA-{MAC:6}", "5CG1234XYZ", "", "^COMPTA-234XYZ$", true)]
    [InlineData("COMPTA-{MAC:6}", "None", "", "^COMPTA-[A-HJ-NP-Z2-9]{6}$", true)]
    [InlineData("COMPTA-{MAC:6}", "None", "00:15:5D:01:AB:CD", "^COMPTA-01ABCD$", false)]
    [InlineData("COMPTA-{MAC}", "", "00:15:5D:01:AB:CD", "^COMPTA-5D01ABCD$", false)]
    [InlineData("{SERIAL}-{MAC}", "5CG1234XYZ", "00:15:5D:01:AB:CD", "^1234XYZ-D01ABCD$", false)]
    public void Unusable_identifiers_never_give_the_same_name_to_every_computer(string pattern, string serial, string mac, string expected, bool warned)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var output = RunWith(pattern, serial, mac.Length == 0 ? "" : Adapter(1, mac, @"PCI\VEN_8086", 7));

        Assert.Matches(expected, output[^1]);
        Assert.Null(UnattendValidation.CheckComputerName(output[^1]));
        Assert.Equal(warned, output.Any(l => l.StartsWith("LOG|Warning|", StringComparison.Ordinal)));
    }

    /// <summary>Adresse MAC : carte du poste avant un adaptateur USB partagé, connectée d'abord ; jamais une carte virtuelle.</summary>
    [Fact]
    public void The_mac_address_belongs_to_the_computer()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var root = Adapter(1, "0A:00:00:00:00:01", @"ROOT\VMS_MP\0000", 2);
        var bluetooth = Adapter(2, "0A:00:00:00:00:02", @"BTH\MS_BTHPAN\7", 7);
        var usb = Adapter(3, "0A:00:00:00:00:03", @"USB\VID_0BDA&PID_8153", 2);
        var unplugged = Adapter(4, "0A:00:00:00:00:04", @"PCI\VEN_8086&DEV_15B7", 7);
        var connected = Adapter(5, "0A:00:00:00:00:05", @"PCI\VEN_8086&DEV_2725", 2);

        Assert.Equal("LAB-000005", RunWith("LAB-{MAC:6}", "", root, bluetooth, usb, unplugged, connected)[^1]);
        Assert.Equal("LAB-000004", RunWith("LAB-{MAC:6}", "", root, bluetooth, usb, unplugged)[^1]);
        Assert.Equal("LAB-000003", RunWith("LAB-{MAC:6}", "", root, bluetooth, usb)[^1]);
    }

    private const string Log = "function Write-NtlikeLog { param([string]$Message, [string]$Level = 'Info') [Console]::Out.WriteLine('LOG|' + $Level + '|' + $Message) }\n";

    private static string Adapter(int index, string mac, string device, int status) =>
        $"[pscustomobject]@{{ Index = {index}; MACAddress = '{mac}'; PNPDeviceID = '{device}'; NetConnectionStatus = {status} }}";

    private static List<string> RunWith(string pattern, string serial, params string[] adapters)
    {
        var script = Log + ComputerNamePatternScript.Definition + "\n"
            + "function Get-CimInstance { param($ClassName, $Filter, $ErrorAction) if ($ClassName -eq 'Win32_BIOS') { [pscustomobject]@{ SerialNumber = "
            + PowerShellLiteral.Quote(serial) + " } } elseif ($ClassName -eq 'Win32_NetworkAdapter') { " + string.Join("; ", adapters) + " } }\n"
            + ComputerNamePatternScript.Invocation(pattern) + "\n";
        var run = PowerShellRunner.Run(script);
        Assert.True(run.ExitCode == 0, run.StandardError);
        return run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    /// <summary>Exécute la fonction avec pwsh (sans carte réseau ni BIOS interrogeables : valeurs vides) ; null si pwsh est absent.</summary>
    private static string? Run(string pattern)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return null;
        }

        var run = PowerShellRunner.Run(Log + ComputerNamePatternScript.Definition + "\n" + ComputerNamePatternScript.Invocation(pattern) + "\n");
        Assert.True(run.ExitCode == 0, run.StandardError);
        return run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? string.Empty;
    }
}
