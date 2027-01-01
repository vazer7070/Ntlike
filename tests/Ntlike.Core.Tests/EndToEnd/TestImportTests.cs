using Ntlike.Core.Registry;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary><c>tests/EndToEnd/Test-Import.ps1</c> ne se lance que sur un vrai Windows : sa syntaxe et sa règle des éditions sont contrôlées ici.</summary>
public sealed class TestImportTests
{
    private static readonly string Script = Path.Combine(PresetTestFiles.Root, "tests", "EndToEnd", "Test-Import.ps1");

    [Fact]
    public void Script_is_valid_in_powershell_51() => ScriptChecks.AssertPowerShell51(File.ReadAllText(Script));

    /// <summary>Le script relit un réglage avec les valeurs de l'édition : il range chaque édition dans la même famille que le programme.</summary>
    [PowerShellFact]
    public void Script_NamesTheFamilyOfAnEdition_AsTheProgramDoes()
    {
        string[] editions =
        [
            "Core", "CoreSingleLanguage", "Professional", "ProfessionalWorkstation", "Education", "ProfessionalEducation", "Enterprise", "EnterpriseS", "EnterpriseEval",
            "IoTEnterprise", "IoTEnterpriseS", "ServerRdsh", "ServerRdshCore", "ServerStandard", "ServerDatacenter", "ServerDatacenterEval", "Cloud",
        ];
        var run = PwshRunner.RunSeven("""
            Set-StrictMode -Version Latest
            $ast = [Management.Automation.Language.Parser]::ParseFile($env:SCRIPT, [ref] $null, [ref] $null)
            $rule = $ast.Find({ param($node) $node -is [Management.Automation.Language.AssignmentStatementAst] -and $node.Left.Extent.Text -eq '$family' }, $true).Extent.Text
            foreach ($edition in $env:EDITIONS.Split(' ')) { . ([scriptblock]::Create($rule)); "$edition=$family" }
            """, new Dictionary<string, string> { ["SCRIPT"] = Script, ["EDITIONS"] = string.Join(' ', editions) });

        Assert.True(run.Succeeded, run.Output);
        Assert.Equal(editions.Select(e => $"{e}={WindowsEditions.FamilyOf(e)}"), run.Output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
    }
}
