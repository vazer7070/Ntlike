using Ntlike.Core.Presets;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Tests.Unattend;

/// <summary>Nom attendu d'un ordinateur : mêmes règles que le script exécuté sur le poste.</summary>
public sealed class ComputerNameExpectationTests
{
    private static ComputerNameRule Rule(string pattern, ComputerNameFallback fallback = ComputerNameFallback.OtherIdentifier, params string[] ignored) =>
        new(pattern, ComputerNameAddress.BuiltInWiredFirst, NetworkAddress.Prefixes(ignored), fallback);

    [Theory]
    [InlineData("UC{MAC:12}", "a4:bb:cc:01:02:03", null, "UCA4BBCC010203")]
    [InlineData("UC{MAC:12}", "A4-BB-CC-01-02-03", null, "UCA4BBCC010203")]
    [InlineData("LAB-{MAC:6}", "a4bbcc010203", null, "LAB-010203")]
    [InlineData("WS-{SERIAL:7}", null, "5CG1234XYZ", "WS-1234XYZ")]
    [InlineData("WS-{SERIAL}", null, "5cg-1234-xyz", "WS-5CG1234XYZ")]
    [InlineData("WS-{SERIAL:7}", "00:15:5D:01:AB:CD", "To be filled by O.E.M.", "WS-D01ABCD")]
    [InlineData("{SERIAL}-{MAC}", "00:15:5D:01:AB:CD", "5CG1234XYZ", "1234XYZ-D01ABCD")]
    [InlineData("{SERIAL:15}", null, "2012345678901234", "PC2345678901234")]
    [InlineData("{SERIAL:2}", null, "XBA", "PC-BA")]
    public void The_name_is_known_from_the_address_or_the_serial_number(string pattern, string? mac, string? serial, string expected) =>
        Assert.Equal(new ExpectedComputerName(expected, null), ComputerNameExpectation.Compute(Rule(pattern), mac, serial));

    [Theory]
    [InlineData("UC{MAC:12}", null, "5CG1234XYZ", "adresse absente ou ignorée")]
    [InlineData("UC{MAC:12}", "00:50:B6:01:02:03", "5CG1234XYZ", "adresse absente ou ignorée")]
    [InlineData("UC{MAC:12}", "00:00:00:00:00:00", "5CG1234XYZ", "adresse absente ou ignorée")]
    [InlineData("WS-{SERIAL:7}", "a4:bb:cc:01:02:03", "Default string", "numéro de série absent ou générique")]
    public void Without_fallback_a_missing_identifier_gives_no_name(string pattern, string? mac, string? serial, string reason) =>
        Assert.Equal(new ExpectedComputerName(null, reason), ComputerNameExpectation.Compute(Rule(pattern, ComputerNameFallback.None, "00:50:B6"), mac, serial));

    [Fact]
    public void A_random_name_cannot_be_expected()
    {
        Assert.Equal("nom aléatoire", ComputerNameExpectation.Compute(Rule("PC-{RANDOM:5}"), "a4:bb:cc:01:02:03").Reason);
        Assert.Null(ComputerNameExpectation.Compute(Rule("PC-{SERIAL:5}"), null).Name);
    }

    [Fact]
    public void The_preset_gives_the_rule_only_when_a_pattern_is_used()
    {
        var preset = new Preset { Unattend = { Enabled = true, ComputerNameMode = ComputerNameMode.Pattern, ComputerName = " UC{MAC:12} ", ComputerNameIgnoredAddresses = ["00:50:b6", "", "xyz", "0050B6"] } };

        Assert.Equal("UCA4BBCC010203", ComputerNameExpectation.FromPreset(preset, "a4:bb:cc:01:02:03")!.Name);
        Assert.Equal(["0050B6"], ComputerNameRule.FromPreset(preset)!.IgnoredAddresses);

        preset.Unattend.ComputerName = "UC{MAC:99}";
        Assert.Null(ComputerNameExpectation.FromPreset(preset, "a4:bb:cc:01:02:03"));
        preset.Unattend.ComputerName = "UC{MAC:12}";
        preset.Unattend.CustomAnswerFile = "autounattend.xml";
        Assert.Null(ComputerNameExpectation.FromPreset(preset, "a4:bb:cc:01:02:03"));
    }

    /// <summary>Le même nom ici et sur le poste, pour des modèles, des adresses et des numéros de série tirés au hasard (graine fixe).</summary>
    [Fact]
    public void The_script_and_the_expectation_give_the_same_name()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var cases = Samples(300).ToList();
        var script = new System.Text.StringBuilder()
            .AppendLine("function Write-NtlikeLog { param([string]$Message, [string]$Level = 'Info') }")
            .AppendLine(ComputerNamePatternScript.Definition)
            .AppendLine("function Get-CimInstance { param($ClassName, $Filter, $ErrorAction) if ($ClassName -eq 'Win32_BIOS') { [pscustomobject]@{ SerialNumber = $script:serial } } elseif ($script:mac) { [pscustomobject]@{ Index = 1; MACAddress = $script:mac; PNPDeviceID = 'PCI\\1'; NetConnectionStatus = 2 } } }");
        foreach (var (rule, mac, serial) in cases)
        {
            script.AppendLine($"$script:mac = {PowerShellLiteral.Quote(mac)}; $script:serial = {PowerShellLiteral.Quote(serial)}; Write-Output ('=' + ({ComputerNamePatternScript.Invocation(rule)}))");
        }

        var run = PowerShellRunner.Run(script.ToString());

        Assert.True(run.ExitCode == 0, run.StandardError);
        var names = run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(cases.Count, names.Length);
        for (var i = 0; i < cases.Count; i++)
        {
            var expected = ComputerNameExpectation.Compute(cases[i].Rule, cases[i].Mac, cases[i].Serial);
            if (expected.Name is null && !cases[i].Rule.IsStrict)
            {
                Assert.True(names[i].Length > 1, cases[i].ToString());
                continue;
            }

            Assert.True("=" + expected.Name == names[i], $"{cases[i]} : {expected} / {names[i]}");
        }
    }

    internal static IEnumerable<(ComputerNameRule Rule, string Mac, string Serial)> Samples(int count)
    {
        var random = new Random(20261228);
        string[] patterns = ["UC{MAC:12}", "{MAC}", "PC-{SERIAL}", "PC-{SERIAL:8}", "{SERIAL}-{MAC}", "A-{MAC:4}-B", "{SERIAL:15}", "-{MAC:3}", "{MAC:1}", "{serial:2}", "LAB{MAC:6}{SERIAL:4}", "SALLE-101-{MAC}"];
        string[] serials = ["", "5CG1234XYZ", "None", "0", "2012345678901234", "ab-cd.12", "BA", "é-12", "VMware-56 4d 12", "Default string"];
        string[] macs = ["", "A4:BB:CC:01:02:03", "00:50:B6:9A:00:01", "00:00:00:00:00:00", "00:15:5D:01:AB:CD", "12:34:56:78:90:12"];
        for (var i = 0; i < count; i++)
        {
            yield return (Rule(
                patterns[random.Next(patterns.Length)],
                random.Next(2) == 0 ? ComputerNameFallback.None : ComputerNameFallback.OtherIdentifier,
                random.Next(2) == 0 ? ["00:50:B6"] : []), macs[random.Next(macs.Length)], serials[random.Next(serials.Length)]);
        }
    }
}
