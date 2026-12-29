using System.Runtime.CompilerServices;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary>Scripts de <c>tests/EndToEnd</c> qui montent une image, lancés seulement sur un vrai Windows.</summary>
public sealed class ImageTrialScriptTests
{
    [Theory]
    [InlineData("Image.ps1")]
    [InlineData("Test-Updates.ps1")]
    [InlineData("Test-Drivers.ps1")]
    public void Script_RunsUnderWindowsPowerShell51(string name)
    {
        var bytes = File.ReadAllBytes(ScriptPath(name));

        Assert.True(bytes is [0xEF, 0xBB, 0xBF, ..], "Windows PowerShell 5.1 lit les accents d'un script seulement avec un BOM.");
        ScriptChecks.AssertPowerShell51(File.ReadAllText(ScriptPath(name)));
    }

    private static string ScriptPath(string name, [CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "EndToEnd", name));
}
