using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary><c>tests/EndToEnd/Test-UsbKey.ps1</c> ne se lance que sur un vrai Windows : ce qui s'en passe est contrôlé ici.</summary>
public sealed class TestUsbKeyTests
{
    private static string Scripts => PresetTestFiles.InRepo("tests", "EndToEnd");

    [Fact]
    public void Script_IsValidInPowerShell51()
    {
        var path = Path.Combine(Scripts, "Test-UsbKey.ps1");

        Assert.True(File.ReadAllBytes(path) is [0xEF, 0xBB, 0xBF, ..], "Windows PowerShell 5.1 lit les accents d'un script seulement avec un BOM.");
        ScriptChecks.AssertPowerShell51(File.ReadAllText(path));
    }

    /// <summary>FAT32 arrondit les dates à deux secondes ; tout autre écart entre la clé et l'ISO est une faute.</summary>
    [PowerShellFact]
    public void Comparison_ToleratesOnlyTheDatesOfFat32()
    {
        var run = PwshRunner.RunSeven("""
            Set-StrictMode -Version Latest
            $tree = [Management.Automation.Language.Parser]::ParseFile((Join-Path $env:SCRIPTS 'Test-UsbKey.ps1'), [ref] $null, [ref] $null)
            . ([scriptblock]::Create($tree.Find({ $args[0] -is [Management.Automation.Language.FunctionDefinitionAst] -and $args[0].Name -eq 'Compare-File' }, $false).Extent.Text))
            function File([long] $Length, [string] $Hash, [int] $Second) { [pscustomobject]@{ Length = $Length; Hash = $Hash; Date = [datetime]'2026-01-01' + [timespan]::FromSeconds($Second) } }
            $iso = @{ 'boot\bcd' = (File 1 'A' 1); 'bootmgr' = (File 2 'B' 0); 'setup.exe' = (File 3 'C' 0); 'autorun.inf' = (File 4 'D' 0); 'efi\boot' = (File 5 'E' 0) }
            $key = @{ 'BOOT\BCD' = (File 1 'A' 2); 'bootmgr' = (File 9 'B' 0); 'setup.exe' = (File 3 'Z' 0); 'autorun.inf' = (File 4 'D' 60); 'virus.exe' = (File 1 'V' 0) }
            Compare-File $iso $key | Sort-Object | ForEach-Object { Write-Host $_ }
            """, new Dictionary<string, string> { ["SCRIPTS"] = Scripts });

        Assert.True(run.Succeeded, run.Output);
        var lines = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(5, lines.Length);
        Assert.Contains("bootmgr : 9 octets au lieu de 2", lines);
        Assert.Contains("setup.exe : contenu différent", lines);
        Assert.Contains(@"manque efi\boot", lines);
        Assert.Contains("en trop virus.exe", lines);
        Assert.Contains(lines, l => l.StartsWith("autorun.inf : daté du", StringComparison.Ordinal));
    }
}
