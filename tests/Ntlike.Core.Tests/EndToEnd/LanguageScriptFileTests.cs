using System.Text.Json;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Languages;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary><c>tests/EndToEnd/Test-Languages.ps1</c>, lancé seulement sur un vrai Windows.</summary>
public sealed class LanguageScriptFileTests : IDisposable
{
    private const string Iso = @"D:\Langues\26100.1_LOF.iso";
    private static readonly string Script = PresetTestFiles.InRepo("tests", "EndToEnd", "Test-Languages.ps1");
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ntlike-langues-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void Script_RunsUnderWindowsPowerShell51()
    {
        Assert.True(File.ReadAllBytes(Script) is [0xEF, 0xBB, 0xBF, ..], "Windows PowerShell 5.1 lit les accents d'un script seulement avec un BOM.");
        ScriptChecks.AssertPowerShell51(File.ReadAllText(Script));
    }

    /// <summary>Les deux presets de l'essai demandent, sans remarque, tout ce que le script relit : les quatre images, puis l'édition qu'il a montée.</summary>
    [PowerShellFact]
    public void PresetsOfTheTrial_HaveNoRemark_AndPlanWhatItReads()
    {
        var run = PwshRunner.RunSeven("""
            Set-StrictMode -Version Latest
            if (-not $env:SystemRoot) { $env:SystemRoot = '/' }
            foreach ($file in 'Common.ps1', 'Image.ps1') { . (Join-Path (Split-Path -Parent $env:SCRIPT) $file) }
            $ReportDirectory = $env:PRESETS
            $Source = $env:SOURCE
            $Language = 'de-DE'
            $removed = @('fr-FR')
            $ast = [Management.Automation.Language.Parser]::ParseFile($env:SCRIPT, [ref] $null, [ref] $null)
            $Capabilities = & ([scriptblock]::Create(($ast.ParamBlock.Parameters | Where-Object { "$($_.Name)" -eq '$Capabilities' }).DefaultValue.Extent.Text))
            $tables = $ast.FindAll({ param($node) $node -is [Management.Automation.Language.ConvertExpressionAst] -and $node.Extent.Text -match '^\[ordered\]@\{\s*(features|languages) = \[ordered\]' }, $true)
            foreach ($table in $tables) { Save-Preset "$($table.Extent.StartLineNumber)" (& ([scriptblock]::Create($table.Extent.Text))) }
            """, new Dictionary<string, string> { ["SCRIPT"] = Script, ["PRESETS"] = _folder.FullName, ["SOURCE"] = Iso });

        Assert.True(run.Succeeded, run.Output);
        var presets = Directory.GetFiles(_folder.FullName).OrderBy(f => int.Parse(Path.GetFileName(f).Split('.')[0])).ToList();
        Assert.Equal(2, presets.Count);
        var added = Steps(presets[0], TestContexts.IsoRequest(1), "fr-FR");
        foreach (var step in new[]
                 {
                     "install#1:languages-add", "install#1:capabilities-add", "install#1:languages.media", "winre#1:languages-add", "boot#1:languages-add",
                     "boot#2:languages-add", "boot#2:languages.setup",
                 })
        {
            Assert.Contains(added, id => id.StartsWith(step + ":", StringComparison.Ordinal));
        }

        var mounted = TestContexts.WimRequest(indexes: 1);
        mounted.ExistingMountDirectory = @"D:\ntlike-langues\montage-construit";
        var removed = Steps(presets[1], mounted, "de-DE", "fr-FR");
        Assert.Contains(removed, id => id.StartsWith("install#1:languages-remove:", StringComparison.Ordinal));
        Assert.DoesNotContain(removed, id => id.StartsWith("winre", StringComparison.Ordinal) || id.StartsWith("boot", StringComparison.Ordinal));
    }

    /// <summary>
    /// Quand NTLike ne garde pas l'ISO, l'essai la prend lui-même : la même que lui, sous le même nom de fichier, même si l'adresse est une
    /// redirection ; rien sans connaître la version de l'image, et ce que NTLike avait commencé de recevoir ne reste pas.
    /// </summary>
    [PowerShellFact]
    public void WithoutTheProgram_TheTrialTakesTheSameIso_UnderTheSameName()
    {
        var left = Path.Combine(_folder.CreateSubdirectory("supports").FullName, "support.iso.recu.partiel");
        File.WriteAllText(left, "x");
        var environment = new Dictionary<string, string> { ["SCRIPT"] = Script, ["WORK"] = _folder.FullName };
        foreach (var build in new[] { 26100, 26200, 99999 })
        {
            environment[$"MEDIA_{build}"] = JsonSerializer.Serialize(LanguageCatalog.Media.Where(m => m.MinBuild <= build && build <= m.MaxBuild).Select(m => new
            {
                id = m.Id,
                system = m.System,
                content = m.Content.Select(c => JsonNamingPolicy.CamelCase.ConvertName($"{c}")),
                address = m.Address,
            }));
        }

        var run = PwshRunner.RunSeven("""
            Set-StrictMode -Version Latest
            $ErrorActionPreference = 'Stop'
            $ast = [Management.Automation.Language.Parser]::ParseFile($env:SCRIPT, [ref] $null, [ref] $null)
            . ([scriptblock]::Create($ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Save-LanguageIso' }, $true).Extent.Text))
            $WorkDirectory = $env:WORK
            function Read-Answer([string[]] $Arguments) { (Get-Item "env:MEDIA_$($Arguments[-1])").Value | ConvertFrom-Json | ForEach-Object { $_ } }
            function curl.exe { }
            function Invoke-Program([string[]] $Arguments) { [pscustomobject]@{ Code = 8; Text = ''; Errors = 'Erreur : refusé'; Seconds = 1 } }
            function Add-Check([string] $Name, [string] $State, [string] $Detail) { }
            function Save-Download([string] $Url, [string] $Path) { Write-Host "$Url > $(Split-Path -Leaf $Path)" }
            foreach ($case in @(26200, $false), @(26100, $false), @(26100, $true), @(99999, $false), @(0, $false)) {
                $script:build, $script:isServer = $case
                try { $null = Save-LanguageIso } catch { Write-Host "refus : $($_.Exception.Message)" }
            }
            """, environment);

        Assert.True(run.Succeeded, run.Output);
        static string Taken(int build, bool isServer)
        {
            var media = LanguageCatalog.MediaFor(build, isServer, ImageArchitecture.Amd64)
                .First(m => m.Content.Contains(LanguageMediaContent.Languages) && m.Content.Contains(LanguageMediaContent.Features));
            return $"{media.Address} > {media.FileName}";
        }

        var lines = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(5, lines.Length);
        Assert.Equal([Taken(26200, false), Taken(26100, false), Taken(26100, true)], lines[..3]);
        Assert.EndsWith(".iso", lines[2], StringComparison.Ordinal);
        Assert.StartsWith("refus : NTLike ne connaît pas d'ISO", lines[3], StringComparison.Ordinal);
        Assert.StartsWith("refus : Version de l'image inconnue", lines[4], StringComparison.Ordinal);
        Assert.False(File.Exists(left));
    }

    /// <summary>Étapes prévues pour une image qui a ces langues, la première par défaut.</summary>
    private static List<string> Steps(string file, BuildRequest request, params string[] languages)
    {
        var load = PresetSerializer.Load(File.ReadAllText(file));
        Assert.Empty(load.Issues);
        Assert.Empty(PresetValidator.Validate(load.Preset));
        var image = TestContexts.Windows11Pro(1);
        image.Languages = [.. languages];
        image.DefaultLanguage = languages[0];
        request.KnownImages = [image];
        var inputs = new InMemoryPlanInputs()
            .AddFile(request.SourcePath, 5L << 30)
            .AddImage(Iso, [.. LanguageFiles.Media("de-DE"), @"x64\WinPE_OCs\de-de\WinPE-Setup_de-de.cab", @"LanguagesAndOptionalFeatures\Microsoft-Windows-DNS-Tools-FoD-Package" + LanguageFiles.Token]);
        var plan = new PlanBuilder(inputs: inputs).Build(load.Preset, request);
        Assert.Empty(plan.Issues.Where(i => i.Severity != Validation.IssueSeverity.Info).Select(i => i.Message));
        return [.. plan.Steps.Select(s => s.Id)];
    }
}
