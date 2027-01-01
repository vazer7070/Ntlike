using System.Text.RegularExpressions;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary>Scripts de <c>tests/EndToEnd</c> qui montent une image, lancés seulement sur un vrai Windows.</summary>
public sealed partial class ImageTrialScriptTests
{
    private static readonly string Folder = PresetTestFiles.InRepo("tests", "EndToEnd");

    [Theory]
    [InlineData("Image.ps1")]
    [InlineData("Test-Updates.ps1")]
    [InlineData("Test-Drivers.ps1")]
    [InlineData("Test-Servicing.ps1")]
    public void Script_RunsUnderWindowsPowerShell51(string name)
    {
        var path = Path.Combine(Folder, name);

        Assert.True(File.ReadAllBytes(path) is [0xEF, 0xBB, 0xBF, ..], "Windows PowerShell 5.1 lit les accents d'un script seulement avec un BOM.");
        ScriptChecks.AssertPowerShell51(File.ReadAllText(path));
    }

    /// <summary>Une fonction déplacée d'un fichier à l'autre reste connue de tous les scripts qui l'appellent.</summary>
    [Fact]
    public void FunctionsOfTheScripts_AreInTheFilesLoadedByThoseWhoCallThem()
    {
        var scripts = Directory.EnumerateFiles(Folder, "*.ps1").ToDictionary(f => Path.GetFileName(f), f => Comment().Replace(File.ReadAllText(f), string.Empty));
        var functions = scripts.ToDictionary(s => s.Key, s => Function().Matches(s.Value).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase));
        var shared = functions.Values.SelectMany(f => f).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var unknown =
            from script in scripts
            let loaded = Loaded().Matches(script.Value).Select(m => m.Groups[1].Value).Append("Common.ps1").Append(script.Key).SelectMany(f => functions[f]).ToHashSet(StringComparer.OrdinalIgnoreCase)
            from name in Name().Matches(script.Value).Select(m => m.Value).Distinct()
            where shared.Contains(name) && !loaded.Contains(name)
            select $"{script.Key} : {name}";

        Assert.Contains("Invoke-Part", functions["Image.ps1"]);
        Assert.Empty(unknown);
    }

    [GeneratedRegex(@"<#.*?#>|(?m:^[ \t]*#[^\n]*)", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"\bfunction ([A-Z]\w+-\w+)")]
    private static partial Regex Function();

    [GeneratedRegex(@"Join-Path \$PSScriptRoot '(\w+\.ps1)'")]
    private static partial Regex Loaded();

    [GeneratedRegex(@"(?<![\w$'.\\/-])[A-Z][a-z]+-[A-Z]\w+(?![\w.-])")]
    private static partial Regex Name();
}
