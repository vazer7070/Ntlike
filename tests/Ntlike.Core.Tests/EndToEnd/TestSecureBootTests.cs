using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary><c>tests/EndToEnd/Test-SecureBoot.ps1</c> ne se lance que sur un vrai Windows : sa syntaxe est contrôlée ici.</summary>
public sealed class TestSecureBootTests
{
    [Fact]
    public void Script_is_valid_in_powershell_51() =>
        ScriptChecks.AssertPowerShell51(File.ReadAllText(Path.Combine(PresetTestFiles.Root, "tests", "EndToEnd", "Test-SecureBoot.ps1")));
}
