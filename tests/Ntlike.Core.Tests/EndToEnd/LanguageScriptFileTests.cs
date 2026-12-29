using System.Runtime.CompilerServices;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary><c>tests/EndToEnd/Test-Languages.ps1</c>, lancé seulement sur un vrai Windows.</summary>
public sealed class LanguageScriptFileTests
{
    [Fact]
    public void Script_RunsUnderWindowsPowerShell51()
    {
        var bytes = File.ReadAllBytes(ScriptPath());

        Assert.True(bytes is [0xEF, 0xBB, 0xBF, ..], "Windows PowerShell 5.1 lit les accents d'un script seulement avec un BOM.");
        ScriptChecks.AssertPowerShell51(File.ReadAllText(ScriptPath()));
    }

    private static string ScriptPath([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "EndToEnd", "Test-Languages.ps1"));
}
