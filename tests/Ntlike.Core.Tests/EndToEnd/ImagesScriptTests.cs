using System.Text.RegularExpressions;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary><c>tests/EndToEnd/Images.ps1</c>, commun à Test-Protection.ps1 et à Test-Resume.ps1, lancés seulement sur un vrai Windows.</summary>
public sealed class ImagesScriptTests
{
    private static string ScriptPath(string name) => PresetTestFiles.InRepo("tests", "EndToEnd", name);

    [Fact]
    public void Script_RunsUnderWindowsPowerShell51()
    {
        var path = ScriptPath("Images.ps1");

        Assert.True(File.ReadAllBytes(path) is [0xEF, 0xBB, 0xBF, ..], "Windows PowerShell 5.1 lit les accents d'un script seulement avec un BOM.");
        ScriptChecks.AssertPowerShell51(File.ReadAllText(path));
    }

    [PowerShellFact]
    public void Comparison_FailsOnProgramsServicesAndPackages_NotOnGeneratedNamesNorCaches()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-images-");
        try
        {
            void Write(string image, string files, string services, string dism)
            {
                var target = folder.CreateSubdirectory(image).FullName;
                File.WriteAllText(Path.Combine(target, "fichiers.txt"), files);
                File.WriteAllText(Path.Combine(target, "services.txt"), services);
                File.WriteAllText(Path.Combine(target, "applications.txt"), "Applications|Microsoft.Paint_1");
                File.WriteAllText(Path.Combine(target, "dism.txt"), dism);
            }

            Write("reference", "Windows\\a.dll|10\r\nWindows\\{11111111-2222-3333-4444-555555555555}\\b.exe|5\r\nWindows\\cache.dat|7", "Spooler|16|2||RPCSS", "paquet|A|Installed");
            Write("pareille", "WINDOWS\\a.dll|10\r\nWindows\\{66666666-7777-8888-9999-000000000000}\\b.exe|5\r\nWindows\\cache.dat|8", "Spooler|16|2||RPCSS", "paquet|A|Installed");
            Write("differente", "Windows\\a.dll|11\r\nWindows\\{66666666-7777-8888-9999-000000000000}\\b.exe|5\r\nWindows\\cache.dat|7", "Spooler|16|4||RPCSS", "paquet|A|Staged");
            var run = PwshRunner.RunSeven("""
                Set-StrictMode -Version Latest
                . (Join-Path $env:SCRIPTS 'Common.ps1')
                . (Join-Path $env:SCRIPTS 'Images.ps1')
                foreach ($image in 'pareille', 'differente') {
                    Write-Host "== $image"
                    Compare-ImageContent (Join-Path $env:IMAGES 'reference') (Join-Path $env:IMAGES $image)
                }
                Write-Host '== vide'
                Confirm-None 'Obligatoire' @() 0 'fichiers'
                Confirm-None 'Facultatif' @() 0 'fichiers' -Optional
                """, new Dictionary<string, string> { ["SCRIPTS"] = PresetTestFiles.InRepo("tests", "EndToEnd"), ["IMAGES"] = folder.FullName });

            Assert.True(run.Succeeded, run.Output);
            var parts = run.Output.Split("== ").ToDictionary(p => p.Split('\n')[0].Trim(), p => Regex.Matches(p, @"^\[(OK|ECHEC|IGNORE) *\]", RegexOptions.Multiline).Select(m => m.Groups[1].Value));
            Assert.Equal(["OK", "OK", "OK", "OK"], parts["pareille"]);
            Assert.Equal(["ECHEC", "ECHEC", "OK", "ECHEC"], parts["differente"]);
            Assert.Equal(["ECHEC", "IGNORE"], parts["vide"]);
            Assert.Contains("- Windows\\cache.dat|7", run.Output);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>DISM peut tenir une ruche un instant après sa dernière commande : c'est alors sa copie qui est refusée.</summary>
    [PowerShellFact]
    public void Hive_HeldByAnotherProgram_IsReadOnceReleased()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-images-");
        try
        {
            var run = PwshRunner.RunSeven("""
                Set-StrictMode -Version Latest
                . (Join-Path $env:SCRIPTS 'Common.ps1')
                . (Join-Path $env:SCRIPTS 'Images.ps1')
                $WorkDirectory = $env:IMAGES
                $config = Join-Path $WorkDirectory 'Windows/System32/config'
                $null = New-Item -ItemType Directory -Path $config
                function Start-Sleep { $script:waits++; if ($script:waits -eq $script:until) { $script:held.Close() } }
                function reg.exe {
                    $global:LASTEXITCODE = 0
                    if ($args[0] -eq 'load') { Write-Host "chargée : $([IO.File]::ReadAllText($args[2]))" }
                }
                foreach ($until in 2, 99) {
                    $waits = 0
                    [IO.File]::WriteAllText((Join-Path $config "RUCHE$until"), "contenu $until")
                    $held = [IO.File]::Open((Join-Path $config "RUCHE$until"), 'Open', 'ReadWrite', 'None')
                    try { Use-Hive $WorkDirectory "RUCHE$until" { } } catch { if ("$_" -match 'ruche .*RUCHE\d+ impossible') { Write-Host 'jamais chargée' } }
                    Write-Host "attentes : $waits, copies : $(@(Get-ChildItem -LiteralPath $WorkDirectory -Filter '*.hiv').Count)"
                }
                """, new Dictionary<string, string> { ["SCRIPTS"] = PresetTestFiles.InRepo("tests", "EndToEnd"), ["IMAGES"] = folder.FullName });

            Assert.True(run.Succeeded, run.Output);
            Assert.Equal(
                ["chargée : contenu 2", "attentes : 2, copies : 0", "jamais chargée", "attentes : 9, copies : 0"],
                run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Test-Resume.ps1 attend ces étapes pour couper la construction et pour juger la reprise.</summary>
    [Fact]
    public void StepsAwaitedByTheResumeTrial_AreInThePlan()
    {
        var awaited = Regex.Matches(File.ReadAllText(ScriptPath("Test-Resume.ps1")), "':([a-z.-]+):'").Select(m => m.Groups[1].Value).Distinct().ToList();
        var preset = new Preset
        {
            Components = { RemoveAppx = { "Microsoft.BingWeather" } },
            Features = { EnableFeatures = { "NetFx3" }, FeatureSource = @"{media}\sources\sxs" },
        };

        var plan = new PlanBuilder().Build(preset, TestContexts.IsoRequest(1));

        Assert.NotEmpty(awaited);
        Assert.All(awaited, name => Assert.Contains(plan.Steps, s => s.Id.Contains($":{name}:", StringComparison.Ordinal)));
    }
}
