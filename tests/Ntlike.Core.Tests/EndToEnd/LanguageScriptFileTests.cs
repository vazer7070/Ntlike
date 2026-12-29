using System.Runtime.CompilerServices;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Media;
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

    /// <summary>Le preset de l'essai demande bien tout ce que le script relit : WinRE et boot.wim sont traités.</summary>
    [UnixPowerShellFact]
    public void ThePresetOfTheTrial_HasNoRemark()
    {
        var script = File.ReadAllText(ScriptPath());
        var start = script.IndexOf("$content = [ordered]@{", StringComparison.Ordinal);
        var content = script[start..script.IndexOf("[IO.File]::WriteAllText($preset", start, StringComparison.Ordinal)];

        var result = PwshRunner.Run("$Source = 'D:\\LOF.iso'; $Language = 'de-DE'; $Capabilities = @('OpenSSH.Server~~~~0.0.1.0')\n" + content + "\n$content | ConvertTo-Json -Depth 8");

        Assert.True(result.Succeeded, result.Output);
        var preset = PresetSerializer.Load(result.Output).Preset;
        Assert.True(preset.BootImage is { Enabled: true, ProcessSetup: true, ServiceWinRE: true });
        Assert.Empty(PresetValidator.Validate(preset));
    }

    private static string ScriptPath([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "EndToEnd", "Test-Languages.ps1"));
}
