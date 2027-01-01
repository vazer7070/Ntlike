using System.Text.RegularExpressions;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Unattend;

/// <summary>Fonction PowerShell de calcul des noms par modèle : syntaxe 5.1 et comportement (exécutée par pwsh s'il est installé).</summary>
public sealed class ComputerNamePatternScriptTests
{
    [Fact]
    public void Definition_is_windows_powershell_51() => ScriptChecks.AssertPowerShell40(ComputerNamePatternScript.Definition);

    /// <summary>Fonctions données à <c>tests/EndToEnd/Test-ComputerName.ps1</c>, dans le dossier de NTLIKE_WRITE_NAMING_SCRIPTS.</summary>
    [Fact]
    public void NamingScripts_AreWrittenForTheEndToEndTest()
    {
        var scripts = new Dictionary<string, string>
        {
            ["nom.ps1"] = ComputerNamePatternScript.Definition,
            ["attente.ps1"] = Ntlike.Core.Domain.DomainJoinWait.Functions,
            ["secrets.ps1"] = string.Join('\n', new[] { "Read-NtlikeHookSecrets", "Copy-NtlikeHookSecrets", "Test-NtlikeMutexInUse" }.Select(f => ScriptChecks.Function("PostSetup/Common.ps1", f))),
        };
        Assert.All(scripts.Values, ScriptChecks.AssertPowerShell51);
        if (Environment.GetEnvironmentVariable("NTLIKE_WRITE_NAMING_SCRIPTS") is { Length: > 0 } folder)
        {
            foreach (var (name, text) in scripts)
            {
                File.WriteAllText(Path.Combine(folder, name), text, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            }
        }
    }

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

    // Ordinateurs de l'essai de réception : portable avec station d'accueil, sans carte filaire, deux cartes intégrées.
    private static readonly string Dock = Adapter(1, "00:50:B6:00:00:01", @"USB\VID_17E9&PID_6000", 2);
    private static readonly string Wifi = Adapter(2, "0A:00:00:00:00:02", @"PCI\WIFI", 2);
    private static readonly string Wired = Adapter(3, "0A:00:00:00:00:03", @"PCI\LAN1", 7);
    private static readonly string SecondWired = Adapter(4, "0A:00:00:00:00:04", @"PCI\LAN2", 2);

    [Theory]
    [InlineData("portable", "BuiltInWiredFirst", false, "0A0000000003")]
    [InlineData("portable", "BuiltInWiredOnly", false, "0A0000000003")]
    [InlineData("portable", "AnyConnected", false, "0A0000000002")]
    [InlineData("portable", "AnyConnected", true, "0A0000000002")]
    [InlineData("sans carte", "BuiltInWiredFirst", false, "0A0000000002")]
    [InlineData("sans carte", "BuiltInWiredOnly", false, "")]
    [InlineData("station seule", "BuiltInWiredFirst", false, "0050B6000001")]
    [InlineData("station seule", "BuiltInWiredFirst", true, "")]
    [InlineData("station seule", "BuiltInWiredOnly", false, "")]
    [InlineData("deux cartes", "BuiltInWiredFirst", false, "0A0000000004")]
    [InlineData("deux cartes", "BuiltInWiredOnly", false, "0A0000000004")]
    public void The_rule_of_the_preset_chooses_the_card_and_the_log_says_why(string computer, string rule, bool ignoresDock, string expected)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        string[] adapters = computer switch
        {
            "portable" => [Dock, Wifi, Wired],
            "sans carte" => [Dock, Wifi],
            "station seule" => [Dock],
            _ => [Wired, SecondWired],
        };
        var output = RunRule(new ComputerNameRule("UC{MAC:12}", Enum.Parse<ComputerNameAddress>(rule), ignoresDock ? ["0050B6"] : [], ComputerNameFallback.None), "5CG1", null, adapters);

        if (expected.Length == 0)
        {
            Assert.DoesNotContain(output, l => l.StartsWith("UC", StringComparison.Ordinal));
            Assert.Contains("LOG|Warning|Adresse de référence : aucune carte réseau ne convient.", output);
            Assert.Contains("LOG|Error|Nom de l'ordinateur : adresse MAC absent, ignoré ou générique, et aucun nom de repli.", output);
            return;
        }

        Assert.Equal("UC" + expected, output[^1]);
        Assert.Contains(output, l => l.StartsWith("LOG|Info|Adresse de référence : " + expected + ", carte ", StringComparison.Ordinal));
        if (ignoresDock)
        {
            Assert.Contains("LOG|Info|Adresse 0050B6000001 ignorée (carte filaire USB, connectée).", output);
        }
    }

    /// <summary>L'adresse principale de l'hôte FOG vient du fichier déposé par FOS ; sans lui, la carte filaire intégrée, ou aucun nom.</summary>
    [Fact]
    public void The_address_of_the_FOG_host_is_used_when_FOS_left_it()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var rule = new ComputerNameRule("UC{MAC:12}", ComputerNameAddress.FogHost, ["0050B6"], ComputerNameFallback.OtherIdentifier);

        var known = RunRule(rule, "", "name=UCA4BBCC010203\r\nmac=a4:bb:cc:01:02:03\r\n", Wired);
        Assert.Equal("UCA4BBCC010203", known[^1]);
        Assert.Contains("LOG|Info|Adresse de référence : A4BBCC010203, adresse principale de l'hôte FOG.", known);
        Assert.Equal("UC0A0000000003", RunRule(rule, "", null, Wired)[^1]);
        Assert.Equal("UC0A0000000003", RunRule(rule, "", "name=X\r\nmac=00:50:b6:01:02:03\r\n", Wired)[^1]);

        // 02 : adresse fabriquée par FOG derrière un dock partagé.
        Assert.Equal("UC0A0000000003", RunRule(rule, "", "name=X\r\nmac=02:bb:cc:01:02:03\r\n", Wired)[^1]);
        Assert.DoesNotContain(RunRule(rule with { Fallback = ComputerNameFallback.None }, "5CG1", null, Wired), l => l.StartsWith("UC", StringComparison.Ordinal));
    }

    private static List<string> RunRule(ComputerNameRule rule, string serial, string? fogHost, params string[] adapters)
    {
        using var windows = new Execution.TempDirectory();
        if (fogHost is not null)
        {
            Directory.CreateDirectory(Path.Combine(windows.FullName, "Setup"));
            File.WriteAllText(Path.Combine(windows.FullName, ComputerNamePatternScript.FogHostFile.Replace('\\', Path.DirectorySeparatorChar)), fogHost);
        }

        var script = $"$env:SystemRoot = {PowerShellLiteral.Quote(windows.FullName)}\n" + Log + ComputerNamePatternScript.Definition + "\n"
            + "function Get-CimInstance { param($Namespace, $ClassName, $Filter, $ErrorAction)\n"
            + "if ($ClassName -eq 'Win32_BIOS') { [pscustomobject]@{ SerialNumber = " + PowerShellLiteral.Quote(serial) + " } }\n"
            + "elseif ($ClassName -eq 'MSFT_NetAdapter') { [pscustomobject]@{ PNPDeviceID = 'PCI\\WIFI'; NdisPhysicalMedium = 9 }; [pscustomobject]@{ PNPDeviceID = 'PCI\\LAN1'; NdisPhysicalMedium = 14 } }\n"
            + "elseif ($ClassName -eq 'Win32_NetworkAdapter') { " + string.Join("; ", adapters) + " } }\n"
            + ComputerNamePatternScript.Invocation(rule) + "\n";
        var run = PowerShellRunner.Run(script);
        Assert.True(run.ExitCode == 0, run.StandardError);
        return run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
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
