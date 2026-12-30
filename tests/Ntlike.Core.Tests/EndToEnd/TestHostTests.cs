using System.Text.RegularExpressions;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Installed;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary><c>tests/EndToEnd/Test-Host.ps1</c>, lancé seulement sur un vrai Windows.</summary>
public sealed class TestHostTests : IDisposable
{
    private static readonly string Script = PresetTestFiles.InRepo("tests", "EndToEnd", "Test-Host.ps1");
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ntlike-installe-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void Script_RunsUnderWindowsPowerShell51()
    {
        Assert.True(File.ReadAllBytes(Script) is [0xEF, 0xBB, 0xBF, ..], "Windows PowerShell 5.1 lit les accents d'un script seulement avec un BOM.");
        ScriptChecks.AssertPowerShell51(File.ReadAllText(Script));
    }

    /// <summary>Chaque preset que l'essai écrit est lu sans remarque, et corrige la machine d'essai par les sections dont le script relit l'effet.</summary>
    [PowerShellFact]
    public void PresetsOfTheTrial_AreUnderstood_AndPlanWhatItReads()
    {
        var run = PwshRunner.Run("""
            Set-StrictMode -Version Latest
            $WorkDirectory = $env:PRESETS
            $Utf8 = New-Object System.Text.UTF8Encoding $false
            $ast = [Management.Automation.Language.Parser]::ParseFile($env:SCRIPT, [ref] $null, [ref] $null)
            . ([scriptblock]::Create($ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Write-Preset' }, $true).Extent.Text))
            $key = 'SOFTWARE\NTLikeEssai'
            $wanted = 'ServerStandard'
            $feature = 'TelnetClient'
            $name = $app = 'Clipchamp.Clipchamp'
            $stopped = 'MapsBroker'
            $original = 'en-US'
            foreach ($call in $ast.FindAll({ param($node) $node -is [Management.Automation.Language.CommandAst] -and $node.GetCommandName() -eq 'Write-Preset' }, $true)) { $null = & ([scriptblock]::Create($call.Extent.Text)) }
            """, new Dictionary<string, string> { ["SCRIPT"] = Script, ["PRESETS"] = _folder.FullName });

        Assert.True(run.Succeeded, run.Output);
        var server = InstalledPlanTests.Pc with { EditionId = "ServerDatacenter", Release = "24H2", Build = 26100, InstallationType = "Server", Language = "en-US", Languages = ["en-US"] };
        var planned = _folder.GetFiles("*.ntlike.json").OrderBy(f => f.Name, StringComparer.Ordinal).Select(file =>
        {
            var load = PresetSerializer.LoadFile(file.FullName);
            Assert.Empty(load.Issues);
            var plan = InstalledPlanTests.Build(load.Preset, server, users: true);
            Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
            var sections = plan.Steps.CommandLines().Select(c => Regex.Match(c, "-Section ([a-z-]+)").Groups[1].Value).Where(s => s.Length > 0).Distinct();
            return $"{file.Name.Split('.')[0]} : {string.Join(' ', sections)}".TrimEnd();
        });
        Assert.Equal(
            [
                "activer : features",
                "application : apps",
                "desactiver : features",
                "edition :",
                "eteint : apps paths services registry",
                "langue-ajoutee : languages",
                "langue-d-origine : languages",
                "langue-par-defaut : languages",
                "langue-retiree : languages",
                "retraits : paths tasks services registry",
            ],
            planned);
    }
}
