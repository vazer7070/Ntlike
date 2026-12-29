using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary><c>tests/EndToEnd/Test-Assistant.ps1</c> se lance surtout sur un vrai Windows : sa syntaxe est contrôlée ici.</summary>
public sealed class TestAssistantTests
{
    [Fact]
    public void Script_is_valid_in_powershell_51() =>
        ScriptChecks.AssertPowerShell51(File.ReadAllText(Path.Combine(PresetTestFiles.Root, "tests", "EndToEnd", "Test-Assistant.ps1")));
}
