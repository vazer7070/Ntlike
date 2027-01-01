using System.Text.RegularExpressions;
using Ntlike.Core.Compose;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Updates;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary>
/// <c>tests/EndToEnd/Test-Compose.ps1</c> ne se lance que sur un vrai Windows. Sa syntaxe, ses presets, ce qu'il attend de NTLike et celles de ses
/// lectures qui se passent de DISM sont contrôlés ici : un essai qui lit mal accuse NTLike à tort.
/// </summary>
public sealed class TestComposeTests
{
    /// <summary>Définit les fonctions du script sans lancer l'essai.</summary>
    private const string Functions = """
        Set-StrictMode -Version Latest
        . (Join-Path $env:SCRIPTS 'Common.ps1')
        . (Join-Path $env:SCRIPTS 'Images.ps1')
        $tree = [Management.Automation.Language.Parser]::ParseFile((Join-Path $env:SCRIPTS 'Test-Compose.ps1'), [ref] $null, [ref] $null)
        foreach ($function in $tree.FindAll({ $args[0] -is [Management.Automation.Language.FunctionDefinitionAst] }, $false)) { . ([scriptblock]::Create($function.Extent.Text)) }

        """;

    private static string Scripts => PresetTestFiles.InRepo("tests", "EndToEnd");

    private static string Trial => Path.Combine(Scripts, "Test-Compose.ps1");

    [Fact]
    public void Script_is_valid_in_powershell_51()
    {
        Assert.True(File.ReadAllBytes(Trial) is [0xEF, 0xBB, 0xBF, ..], "Windows PowerShell 5.1 lit les accents d'un script seulement avec un BOM.");
        ScriptChecks.AssertPowerShell51(File.ReadAllText(Trial));
    }

    /// <summary>
    /// PowerShell ne distingue pas les majuscules, et une fonction lit les variables de qui l'appelle : un état partagé entre les parties de
    /// l'essai qui porte le nom d'un chemin du script ou d'un état de <c>Common.ps1</c> et <c>Images.ps1</c> prend sa place sans erreur, et un
    /// paramètre du script repris dans une fonction ou un bloc trompe celles de ces deux fichiers.
    /// </summary>
    [PowerShellFact]
    public void Names_AreNeverTakenTwice()
    {
        var run = PwshRunner.RunSeven("""
            $variable = [Management.Automation.Language.VariableExpressionAst]
            $block = [Management.Automation.Language.ScriptBlockAst]
            function Get-Tree([string] $Name) { [Management.Automation.Language.Parser]::ParseFile((Join-Path $env:SCRIPTS $Name), [ref] $null, [ref] $null) }
            function Get-State($Tree) { $Tree.FindAll({ $args[0] -is $variable -and $args[0].VariablePath.IsScript }, $true) | ForEach-Object { $_.VariablePath.UserPath -replace '^script:' } | Sort-Object -Unique -CaseSensitive }
            function Get-Target($Left) {
                if ($Left -is $variable) { $Left.VariablePath.UserPath }
                elseif ($Left -is [Management.Automation.Language.AttributedExpressionAst]) { Get-Target $Left.Child }
                elseif ($Left -is [Management.Automation.Language.ArrayLiteralAst]) { $Left.Elements | ForEach-Object { Get-Target $_ } }
            }
            $reserved = @('Common.ps1', 'Images.ps1' | ForEach-Object { Get-State (Get-Tree $_) })
            $tree = Get-Tree 'Test-Compose.ps1'
            $shared = @(Get-State $tree)
            $parameters = @($tree.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
            # Variables que le script crée ou change : au niveau du script ($own), ou dans une fonction ou un bloc.
            $own = @(); $inside = @()
            foreach ($node in $tree.FindAll({ $args[0].GetType().Name -in 'AssignmentStatementAst', 'ForEachStatementAst', 'ParameterAst' }, $true)) {
                $names = @(switch ($node.GetType().Name) { 'AssignmentStatementAst' { Get-Target $node.Left } 'ForEachStatementAst' { Get-Target $node.Variable } 'ParameterAst' { Get-Target $node.Name } })
                $above = $node.Parent
                while ($above -isnot $block) { $above = $above.Parent }
                if ($above -eq $tree) { $own += $names } else { $inside += $names }
            }
            Write-Host "états : $($shared.Count) ; variables du script : $($own.Count) ; des fonctions et des blocs : $($inside.Count) ; réservées : $($reserved.Count)"
            Write-Host "écrits de deux façons : $(@($shared | Group-Object { $_.ToLowerInvariant() } | Where-Object Count -gt 1 | ForEach-Object Name) -join ' ')"
            Write-Host "déjà pris par le script : $(@($shared | Where-Object { $own + $inside -contains $_ }) -join ' ')"
            Write-Host "pris aux fichiers partagés : $(@($own + $inside | Where-Object { $reserved -contains ($_ -replace '^script:') } | Sort-Object -Unique) -join ' ')"
            Write-Host "paramètres cachés dans une fonction ou un bloc : $(@($inside | Where-Object { $parameters -contains $_ } | Sort-Object -Unique) -join ' ')"
            """, new Dictionary<string, string> { ["SCRIPTS"] = Scripts });

        Assert.True(run.Succeeded, run.Output);
        var lines = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Matches(@"^états : [1-9]\d* ; variables du script : [1-9]\d* ; des fonctions et des blocs : [1-9]\d* ; réservées : [1-9]\d*$", lines[0]);
        Assert.Equal(
            ["écrits de deux façons :", "déjà pris par le script :", "pris aux fichiers partagés :", "paramètres cachés dans une fonction ou un bloc :"],
            lines[1..]);
    }

    /// <summary>L'essai juge les refus et le niveau de l'image par ces codes.</summary>
    [Fact]
    public void Codes_AreThoseOfTheProgram()
    {
        string[] codes =
        [
            ComposeIssueCodes.NotPublished, ComposeIssueCodes.InvalidSource, ComposeIssueCodes.InvalidOutput, ComposeIssueCodes.KeptImageUnread,
            ExecutionErrorCodes.InterruptedBuild, UpdateIssueCodes.OnlineToDownload, UpdateIssueCodes.OnlineAlreadyThere,
        ];

        Assert.Equal(codes.Order(StringComparer.Ordinal), Regex.Matches(File.ReadAllText(Trial), @"NTL-[A-Z]+-\d{3}").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal));
    }

    /// <summary>Les presets que l'essai écrit n'ont pas de faute, et la construction qu'il coupe passe par l'étape qu'il attend.</summary>
    [PowerShellFact]
    public void Presets_AreValid_AndReachTheStepWhereTheTrialCuts()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-compose-");
        try
        {
            var run = PwshRunner.RunSeven(Functions + """
                $WorkDirectory = $env:WORK
                $wanted = 'smaller', 'lighter', 'apps'
                foreach ($line in $tree.FindAll({ $args[0] -is [Management.Automation.Language.AssignmentStatementAst] -and $wanted -contains "$($args[0].Left)".TrimStart('$') }, $false)) { . ([scriptblock]::Create($line.Extent.Text)) }
                foreach ($line in $tree.FindAll({ $args[0] -is [Management.Automation.Language.InvokeMemberExpressionAst] -and "$($args[0].Member)" -eq 'WriteAllText' -and $wanted -contains "$($args[0].Arguments[0])".TrimStart('$') }, $true)) { . ([scriptblock]::Create($line.Extent.Text)) }
                """, new Dictionary<string, string> { ["SCRIPTS"] = Scripts, ["WORK"] = folder.FullName });
            Assert.True(run.Succeeded, run.Output);

            var presets = folder.GetFiles().ToDictionary(f => f.Name, f => PresetSerializer.LoadFile(f.FullName));

            Assert.Equal(["allege.ntlike.json", "petites.ntlike.json"], presets.Keys.Order(StringComparer.Ordinal));
            Assert.All(presets.Values, p => Assert.DoesNotContain(p.Issues.Concat(PresetValidator.Validate(p.Preset)), i => i.Severity >= IssueSeverity.Warning));
            Assert.Equal([UpdateKind.DotNet, UpdateKind.SafeOS, UpdateKind.SetupDynamicUpdate], presets["petites.ntlike.json"].Preset.Updates.Online!.Kinds!);
            var plan = new PlanBuilder().Build(presets["allege.ntlike.json"].Preset, TestContexts.WimRequest(indexes: 1));
            var awaited = Regex.Matches(File.ReadAllText(Trial), "':([a-z.-]+):'").Select(m => m.Groups[1].Value).Distinct().ToList();
            Assert.NotEmpty(awaited);
            Assert.All(awaited, name => Assert.Contains(plan.Steps, s => s.Id.Contains($":{name}:", StringComparison.Ordinal)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Numéro KB annoncé ou déjà dans l'image, révision la plus haute d'une famille de paquets, listes comparées, mise à jour que l'image de départ
    /// peut déjà avoir, lecture impossible, fichier remplacé par un autre de même taille.
    /// </summary>
    [PowerShellFact]
    public void Readings_TellWhatTheAnswersAndTheImagesHold()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-compose-");
        try
        {
            var run = PwshRunner.RunSeven(Functions + """
                function New-Answer([string[]] $Updates) {
                    $items = @([ordered]@{ kind = 'image'; name = 'install.wim' }) + @($Updates | ForEach-Object { [ordered]@{ kind = 'update'; name = $_ } })
                    [pscustomobject]@{ Code = 0; Result = ([ordered]@{ state = 'planned'; items = $items; issues = @() } | ConvertTo-Json -Depth 5 | ConvertFrom-Json) }
                }
                Write-Host "cumulative : $(Get-Cumulative (New-Answer "KB5099002 ($env:SAFEOS)", "KB5143899 ($env:CUMULATIVE)"))"
                Write-Host "aucune : $(Get-Cumulative (New-Answer "KB5099002 ($env:SAFEOS)"))"
                Write-Host "sans réponse : $(Get-Cumulative ([pscustomobject]@{ Code = 8; Result = $null }))"
                function New-Issue([string[]] $Messages) { [pscustomobject]@{ Code = 0; Result = ([ordered]@{ issues = @($Messages | ForEach-Object { [ordered]@{ code = 'NTL-UPD-030'; message = $_ } }) } | ConvertTo-Json -Depth 5 | ConvertFrom-Json) } }
                Write-Host "déjà là : $(Get-Present (New-Issue "Déjà dans l'image : KB5099001 ($env:SAFEOS).", "Déjà dans l'image : KB5143899 ($env:CUMULATIVE), KB5099002 ($env:SAFEOS).")) ; $(Get-Present (New-Issue "Déjà dans l'image : KB5099001 ($env:SAFEOS).")) ; $(Get-Present ([pscustomobject]@{ Code = 8; Result = $null }))"
                Write-Host "état : $(Get-State (New-Answer 'KB1 (essai)')) | $(Get-State ([pscustomobject]@{ Code = 3; Result = ('{ "state": "refused", "issues": [ { "severity": "warning", "code": "A" }, { "severity": "error", "code": "B" } ] }' | ConvertFrom-Json) }))"
                $packages = 'Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.10253.1.3', 'Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.9445.1.20', 'Package_for_DotNetRollup_481~31bf3856ad364e35~amd64~~10.0.9340.1'
                Write-Host "paquets : $(Get-PackageVersion $packages 'RollupFix') $(Get-PackageVersion $packages 'DotNetRollup') $(Get-PackageVersion $packages 'SafeOSDU')"
                Write-Host "listes : $(@(Compare-List @('a', 'b') @('B', 'c')) -join ' ') ; $(@(Compare-List @() @()).Count) ; $(@(Compare-List @('a') @('A')).Count)"
                $detail = "2026-12 Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB5143899) (26200.10253)`n2025-08 Cumulative Update for .NET Framework 3.5 and 4.8.1 for Windows 11, version 25H2 for x64 (KB5064401)"
                $script:titles = @(Get-Title ([pscustomobject]@{ Code = 0; Result = ([ordered]@{ issues = @([ordered]@{ code = 'NTL-UPD-023'; detail = $detail }) } | ConvertTo-Json -Depth 5 | ConvertFrom-Json) }))
                Write-Host "titres : $($script:titles.Count) ; $((Find-Title "KB5143899 ($env:CUMULATIVE)").Split(' ')[-1]) ; $(Find-Title 'KB5143 (autre)')"
                $script:published = [pscustomobject]@{ Date = [DateTime] '2025-09-15T19:55:08' }
                Confirm-Added 'KB5143899 (x)' 'WinRE' $true $false 'a'
                Confirm-Added 'KB5143899 (x)' 'WinRE' $false $true 'b'
                Confirm-Added 'KB5064401 (x)' 'install.wim' $false $true 'c'
                Confirm-Added 'KB5064401 (x)' 'install.wim' $false $false 'd'
                Confirm-Added 'KB1 (x)' 'install.wim' $false $true 'e'
                Write-Host "lectures : $(Read-Safely 'WinRE' { 'lu' }) ; $(Read-Safely 'registre' { throw 'illisible' })"
                $file = Join-Path $env:WORK 'image.wim'
                $bytes = New-Object byte[] 3MB
                [IO.File]::WriteAllBytes($file, $bytes)
                $date = [IO.File]::GetLastWriteTimeUtc($file)
                $first = Get-FileState $file
                [IO.File]::SetAttributes($file, 'ReadOnly')
                Write-Host "même fichier : $($first -eq (Get-FileState $file))"
                [IO.File]::SetAttributes($file, 'Normal')
                foreach ($place in 100, (3MB - 1)) { $bytes[$place] = 1; [IO.File]::WriteAllBytes($file, $bytes); [IO.File]::SetLastWriteTimeUtc($file, $date); Write-Host "autre octet : $($first -eq (Get-FileState $file))"; $bytes[$place] = 0 }
                [IO.File]::WriteAllBytes($file, $bytes); [IO.File]::SetLastWriteTimeUtc($file, $date.AddSeconds(2))
                Write-Host "autre date : $($first -eq (Get-FileState $file))"
                """, new Dictionary<string, string>
            {
                ["SCRIPTS"] = Scripts, ["WORK"] = folder.FullName,
                ["CUMULATIVE"] = UpdateClassifier.KindLabel(UpdateKind.Cumulative), ["SAFEOS"] = UpdateClassifier.KindLabel(UpdateKind.SafeOS),
            });

            Assert.True(run.Succeeded, run.Output);
            Assert.Equal(
                [
                    "cumulative : KB5143899", "aucune :", "sans réponse :", "déjà là : KB5143899 ;  ;", "état : 0 planned | 3 refused B",
                    "paquets : 26100.10253.1.3 10.0.9340.1", "listes : - a + c ; 0 ; 0", "titres : 2 ; (26200.10253) ;",
                    "[OK    ] KB5143899 (x) : WinRE : a", "[ECHEC ] KB5143899 (x) : WinRE : b",
                    "[IGNORE] KB5064401 (x) : install.wim : déjà dans l'image de départ : c", "[ECHEC ] KB5064401 (x) : install.wim : d",
                    "[ECHEC ] KB1 (x) : install.wim : e",
                    "[ECHEC ] Lecture de l'image : registre : illisible", "lectures : lu ;",
                    "même fichier : True", "autre octet : False", "autre octet : False", "autre date : False",
                ],
                run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
