using System.Text.RegularExpressions;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary>Scripts de <c>tests/EndToEnd</c> lancés seulement sur un vrai Windows : une faute n'y serait vue qu'après une heure de machine.</summary>
public sealed partial class InstallationTrialScriptTests
{
    private static readonly string Folder = Path.Combine(PresetTestFiles.Root, "tests", "EndToEnd");

    [Theory]
    [InlineData("Common.ps1")]
    [InlineData("Removals.ps1")]
    [InlineData("Invoke-FullTest.ps1")]
    [InlineData("New-TestInputs.ps1")]
    [InlineData("Test-Installation.ps1")]
    [InlineData("Test-Wds.ps1")]
    [InlineData("linux/Test-Wds.ps1")]
    [InlineData("linux/Test-Wsl.ps1")]
    public void Script_RunsUnderWindowsPowerShell51(string name)
    {
        var path = Path.Combine(Folder, name);

        Assert.True(File.ReadAllBytes(path) is [0xEF, 0xBB, 0xBF, ..], "Windows PowerShell 5.1 lit les accents d'un script seulement avec un BOM.");
        ScriptChecks.AssertPowerShell51(File.ReadAllText(path));
    }

    /// <summary>Un script déplacé ou renommé doit l'être aussi dans ceux qui l'emploient.</summary>
    [Fact]
    public void Files_named_by_the_scripts_exist()
    {
        var named = (
            from script in Directory.EnumerateFiles(Folder, "*.ps1", SearchOption.AllDirectories)
            from Match match in NamedFile().Matches(File.ReadAllText(script))
            let folder = match.Groups["from"].Value switch
            {
                "$repository" => PresetTestFiles.Root,
                "$PSScriptRoot" or "" => Path.GetDirectoryName(script)!,
                _ => Path.GetDirectoryName(Path.GetDirectoryName(script))!,
            }
            select (Name: $"{Path.GetFileName(script)} : {match.Groups["file"].Value}", Path: Path.Combine(folder, match.Groups["file"].Value.TrimEnd('*').Replace('\\', Path.DirectorySeparatorChar)))).ToList();

        Assert.Contains(named, n => n.Name == "Invoke-FullTest.ps1 : Test-Installation.ps1");
        Assert.Empty(named.Where(n => !Path.Exists(n.Path)).Select(n => n.Name));
    }

    /// <summary>Nom tapé au clavier de la machine virtuelle : lettres placées de même sur les claviers français, anglais et allemand.</summary>
    [Fact]
    public void The_typed_name_does_not_depend_on_the_keyboard()
    {
        var name = Regex.Match(File.ReadAllText(Path.Combine(Folder, "Invoke-FullTest.ps1")), "AskedName = .*'demande'\\) \\{ '([^']+)' \\}").Groups[1].Value;
        var installation = File.ReadAllText(Path.Combine(Folder, "Test-Installation.ps1"));

        Assert.Null(ComputerNameRules.Check(name));
        Assert.DoesNotContain(name + "B", c => "AMQWYZ-0123456789".Contains(c, StringComparison.Ordinal));
        Assert.Matches(Regex.Match(installation, "ValidatePattern\\('([^']+)'\\)\\] \\[string\\] \\$AskedName").Groups[1].Value, name);

        // Le premier nom tapé doit être refusé.
        Assert.Contains("Send-Name 'B' ", installation, StringComparison.Ordinal);
        Assert.NotNull(ComputerNameRules.Check("B"));
    }

    [GeneratedRegex(@"(?:Join-Path (?<from>\$PSScriptRoot|\$repository|\$tests|\(Split-Path -Parent \$PSScriptRoot\))|Invoke-Script) '(?<file>[^']+)'")]
    private static partial Regex NamedFile();
}
