using System.Buffers.Binary;
using System.Text.RegularExpressions;
using Ntlike.Core.Conversion;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.Conversion.ConversionTestKit;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary>
/// <c>tests/EndToEnd/Test-Convert.ps1</c> ne se lance que sur un vrai Windows. Sa syntaxe, et celles de ses lectures qui se passent de DISM, sont
/// contrôlées ici : un essai qui lit mal accuse NTLike à tort.
/// </summary>
public sealed class TestConvertTests
{
    /// <summary>Définit les fonctions du script sans lancer l'essai.</summary>
    private const string Functions = """
        Set-StrictMode -Version Latest
        . (Join-Path $env:SCRIPTS 'Common.ps1')
        $tree = [Management.Automation.Language.Parser]::ParseFile((Join-Path $env:SCRIPTS 'Test-Convert.ps1'), [ref] $null, [ref] $null)
        foreach ($function in $tree.FindAll({ $args[0] -is [Management.Automation.Language.FunctionDefinitionAst] }, $false)) { . ([scriptblock]::Create($function.Extent.Text)) }

        """;

    private static string Scripts => PresetTestFiles.InRepo("tests", "EndToEnd");

    [Fact]
    public void Script_is_valid_in_powershell_51()
    {
        var path = Path.Combine(Scripts, "Test-Convert.ps1");

        Assert.True(File.ReadAllBytes(path) is [0xEF, 0xBB, 0xBF, ..], "Windows PowerShell 5.1 lit les accents d'un script seulement avec un BOM.");
        ScriptChecks.AssertPowerShell51(File.ReadAllText(path));
    }

    /// <summary>
    /// PowerShell ne distingue pas les majuscules, et une fonction lit les variables de qui l'appelle : un état partagé entre les parties de
    /// l'essai qui porte le nom d'un autre, d'un chemin du script ou d'un état de <c>Common.ps1</c> et <c>Images.ps1</c> prend sa place sans
    /// erreur, et un paramètre du script repris dans une fonction ou un bloc trompe celles de ces deux fichiers.
    /// </summary>
    [PowerShellFact]
    public void Names_AreNeverTakenTwice()
    {
        var run = PwshRunner.RunSeven("""
            $variable = [Management.Automation.Language.VariableExpressionAst]
            function Get-Tree([string] $Name) { [Management.Automation.Language.Parser]::ParseFile((Join-Path $env:SCRIPTS $Name), [ref] $null, [ref] $null) }
            function Get-Target($Left) {
                if ($Left -is $variable) { $Left.VariablePath.UserPath }
                elseif ($Left -is [Management.Automation.Language.AttributedExpressionAst]) { Get-Target $Left.Child }
                elseif ($Left -is [Management.Automation.Language.ArrayLiteralAst]) { $Left.Elements | ForEach-Object { Get-Target $_ } }
            }
            $reserved = @('Common.ps1', 'Images.ps1' | ForEach-Object { (Get-Tree $_).FindAll({ $args[0] -is $variable -and $args[0].VariablePath.IsScript }, $true) } | ForEach-Object { $_.VariablePath.UserPath -replace '^script:' } | Sort-Object -Unique)
            $tree = Get-Tree 'Test-Convert.ps1'
            $shared = @($tree.FindAll({ $args[0] -is $variable -and $args[0].VariablePath.IsScript }, $true) | ForEach-Object { $_.VariablePath.UserPath -replace '^script:' } | Sort-Object -Unique -CaseSensitive)
            $parameters = @($tree.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
            # Variables que le script crée ou change : affectations, boucles et paramètres ; au niveau du script ($own), ou dans une fonction ou un bloc.
            $own = @(); $inside = @()
            foreach ($node in $tree.FindAll({ $args[0] -is [Management.Automation.Language.AssignmentStatementAst] -or $args[0] -is [Management.Automation.Language.ForEachStatementAst] -or $args[0] -is [Management.Automation.Language.ParameterAst] }, $true)) {
                $names = @(if ($node -is [Management.Automation.Language.AssignmentStatementAst]) { Get-Target $node.Left } elseif ($node -is [Management.Automation.Language.ForEachStatementAst]) { $node.Variable.VariablePath.UserPath } else { $node.Name.VariablePath.UserPath })
                $above = $node.Parent
                while ($above -ne $tree -and $above -isnot [Management.Automation.Language.FunctionDefinitionAst] -and $above -isnot [Management.Automation.Language.ScriptBlockAst]) { $above = $above.Parent }
                if ($above -eq $tree) { $own += $names } else { $inside += $names }
            }
            Write-Host "états : $($shared.Count) ; variables du script : $(@($own | Sort-Object -Unique).Count) ; réservées par les fichiers partagés : $($reserved.Count)"
            Write-Host "écrits de deux façons : $(@($shared | Group-Object { $_.ToLowerInvariant() } | Where-Object Count -gt 1 | ForEach-Object Name) -join ' ')"
            # L'adresse de l'ISO devient son chemin une fois téléchargée : le seul paramètre que l'essai change en cours de route.
            Write-Host "déjà pris par le script : $(@($shared | Where-Object { $own -contains $_ -and $_ -ne 'Image' }) -join ' ')"
            Write-Host "pris aux fichiers partagés : $(@($own + $inside | Where-Object { $reserved -contains ($_ -replace '^script:') } | Sort-Object -Unique) -join ' ')"
            Write-Host "paramètres cachés dans une fonction ou un bloc : $(@($inside | Where-Object { $parameters -contains $_ } | Sort-Object -Unique) -join ' ')"
            """, new Dictionary<string, string> { ["SCRIPTS"] = Scripts });

        Assert.True(run.Succeeded, run.Output);
        var lines = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Matches(@"^états : [1-9]\d* ; variables du script : [1-9]\d* ; réservées par les fichiers partagés : [1-9]\d*$", lines[0]);
        Assert.Equal(
            ["écrits de deux façons :", "déjà pris par le script :", "pris aux fichiers partagés :", "paramètres cachés dans une fonction ou un bloc :"],
            lines[1..]);
    }

    /// <summary>L'essai relit chaque résultat dans le fichier lui-même, sans DISM ni NTLike : nombre d'éditions, noms, parties, compression.</summary>
    [PowerShellFact]
    public void Reader_TellsWhatTheImageFilesHold()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-convert-");
        try
        {
            // L'édition qui démarre est à l'octet 120 de l'en-tête (format publié par Microsoft) ; wimlib-imagex lit la même valeur.
            var boot = Path.Combine(folder.FullName, "boot.wim");
            var bytes = File.ReadAllBytes(Data("install.wim"));
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(120), 2);
            File.WriteAllBytes(boot, bytes);

            var run = PwshRunner.RunSeven(Functions + """
                foreach ($file in (Join-Path $env:IMAGES 'install.wim'), $env:BOOT, (Join-Path $env:IMAGES 'install.esd')) {
                    $wim = Read-Wim $file
                    Write-Host ('{0} : {1}/{2}, {3} éditions, démarre sur {4}, intégrité {5}, {6}' -f (Split-Path -Leaf $file), $wim.Part, $wim.Parts, $wim.Count, $wim.Boot, $wim.Integrity, $wim.Compression)
                    foreach ($edition in $wim.Editions) { Write-Host ('{0} | {1} | {2} | {3} | {4}' -f $edition.Index, $edition.Name, $edition.Description, $edition.DisplayName, $edition.Flags) }
                }
                $parts = @(Get-ChildItem -Path (Join-Path $env:IMAGES 'swm') -Filter '*.swm' | Sort-Object { [int] ($_.BaseName -replace '\D') } | ForEach-Object { Read-Wim $_.FullName })
                Write-Host ('parties : {0} ; jeux : {1} ; éditions : {2}' -f (@($parts | ForEach-Object { "$($_.Part)/$($_.Parts)" }) -join ' '), @($parts | ForEach-Object Id | Sort-Object -Unique).Count, (@($parts[0].Editions | ForEach-Object Name) -join ' | '))
                try { $null = Read-Wim (Join-Path $env:SCRIPTS 'Common.ps1') } catch { Write-Host 'un script n''est pas une image' }
                """, new Dictionary<string, string> { ["SCRIPTS"] = Scripts, ["IMAGES"] = Data(), ["BOOT"] = boot });

            Assert.True(run.Succeeded, run.Output);
            string[] editions =
            [
                "1 | Windows 11 Famille | Windows 11 Famille | Windows 11 Famille | Core",
                "2 | Windows 11 Professionnel | Windows 11 Professionnel | Windows 11 Professionnel | Professional",
                "3 | Windows 11 Entreprise | Windows 11 Entreprise |  | Enterprise",
            ];
            Assert.Equal(
                [
                    "install.wim : 1/1, 3 éditions, démarre sur 0, intégrité True, LZX", .. editions,
                    "boot.wim : 1/1, 3 éditions, démarre sur 2, intégrité True, LZX", .. editions,
                    "install.esd : 1/1, 3 éditions, démarre sur 0, intégrité True, LZMS", .. editions,
                    "parties : 1/4 2/4 3/4 4/4 ; jeux : 1 ; éditions : Windows Server 2025",
                    "un script n'est pas une image",
                ],
                run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd()));
            Assert.Equal(2, ConversionSourceReader.Read(boot).BootIndex);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Un support dont les éditions ne sont plus celles de l'ISO : ce que NTLike prévoit d'écrire dans <c>ei.cfg</c> et de faire de
    /// <c>PID.txt</c> passe le contrôle de l'essai ; un support laissé tel quel ne le passe pas.
    /// </summary>
    [PowerShellFact]
    public void EditionFileCheck_AcceptsWhatNtlikePlans_AndRefusesTheRest()
    {
        const string Forced = "[EditionID]\r\nEnterpriseEval\r\n[Channel]\r\n_Default\r\n[VL]\r\n0\r\n";
        var folder = Directory.CreateTempSubdirectory("ntlike-convert-");
        try
        {
            // Le support que NTLike laisserait : ei.cfg et PID.txt de l'ISO, changés par les actions du plan.
            void Plan(string name, string? config, bool key, params ConversionEdition[] editions)
            {
                var media = Source(@"D:\Win11.iso", InstallImageFormat.Wim, ConversionSourceKind.Iso, Image(1, "Entreprise", "EnterpriseEval")) with { EditionConfig = config, HasProductKeyFile = key };
                var plan = ConversionPlanner.BuildPlan(new ConversionRequest
                {
                    Sources = [media, Source(@"D:\autre.wim", images: Image(1, "Autre"))],
                    Editions = [.. editions],
                    Destination = @"D:\support",
                    Result = ConversionResult.Folder,
                    WorkspaceRoot = @"C:\NTLike",
                    Timestamp = new DateTimeOffset(2026, 5, 4, 10, 0, 0, TimeSpan.Zero),
                });
                Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
                var actions = plan.Steps.SelectMany(s => s.Actions).ToList();
                Write(name, actions.OfType<WriteTextFileAction>().SingleOrDefault(a => a.Path.EndsWith("ei.cfg", StringComparison.Ordinal))?.Content ?? config,
                    key && !actions.Any(a => a is DeletePathAction { Path: var path } && path.EndsWith("PID.txt", StringComparison.Ordinal)));
            }

            void Write(string name, string? config, bool key)
            {
                var sources = folder.CreateSubdirectory(name).CreateSubdirectory("sources").FullName;
                if (config is not null)
                {
                    File.WriteAllText(Path.Combine(sources, "ei.cfg"), config);
                }

                if (key)
                {
                    File.WriteAllText(Path.Combine(sources, "PID.txt"), "[PID]\r\nValue=AAAAA-BBBBB-CCCCC-DDDDD-EEEEE\r\n");
                }
            }

            Plan("impose-deux", Forced, key: true, new ConversionEdition(0, 1), new ConversionEdition(1, 1));
            Plan("impose-une", Forced, key: true, new ConversionEdition(1, 1));
            Plan("rien-deux", null, key: false, new ConversionEdition(0, 1), new ConversionEdition(1, 1));
            Plan("rien-une", null, key: false, new ConversionEdition(1, 1));
            Write("intact", Forced, key: true);
            Write("vide", "[Channel]\r\nRetail\r\n", key: false);
            Write("sans", null, key: false);

            var run = PwshRunner.RunSeven(Functions + """
                function Test-Media([string] $Name, $Original, [bool] $Key, [int] $Sources, [int] $Count) {
                    Write-Host "== $Name"
                    $script:EditionFile = $Original
                    $script:IsoFiles = @('setup.exe|10') + @(if ($Key) { 'sources\PID.txt|44' })
                    Confirm-EditionFile $Name (Join-Path $env:MEDIA $Name) $Sources $Count
                }
                $forced = "[EditionID]`r`nEnterpriseEval`r`n[Channel]`r`n_Default`r`n[VL]`r`n0`r`n"
                Test-Media 'impose-deux' $forced $true 2 2
                Test-Media 'impose-une' $forced $true 1 1
                Test-Media 'rien-deux' $null $false 2 2
                Test-Media 'rien-une' $null $false 1 1
                Test-Media 'intact' $forced $true 2 2
                Test-Media 'vide' $forced $false 2 2
                Test-Media 'sans' $null $false 2 2
                """, new Dictionary<string, string> { ["SCRIPTS"] = Scripts, ["MEDIA"] = folder.FullName });

            Assert.True(run.Succeeded, run.Output);
            var parts = run.Output.Split("== ").Skip(1).ToDictionary(p => p.Split('\n')[0].Trim(), p => Regex.Matches(p, @"^\[(OK|ECHEC|IGNORE) *\]", RegexOptions.Multiline).Select(m => m.Groups[1].Value));
            Assert.Equal(["OK", "OK", "OK"], parts["impose-deux"]);
            Assert.Equal(["OK", "OK", "OK"], parts["impose-une"]);
            Assert.Equal(["OK"], parts["rien-deux"]);
            Assert.Equal(["OK"], parts["rien-une"]);

            // L'édition encore imposée et la clé encore là ; le reste d'ei.cfg perdu ; aucun ei.cfg ajouté.
            Assert.Equal(["ECHEC", "OK", "ECHEC"], parts["intact"]);
            Assert.Equal(["OK", "ECHEC"], parts["vide"]);
            Assert.Equal(["ECHEC"], parts["sans"]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Les programmes qu'une conversion tuée doit emporter : ceux qu'elle a lancés, pas un programme plus ancien qui porte un numéro réemployé.</summary>
    [PowerShellFact]
    public void Family_IsMadeOfProgramsStartedByTheConversion()
    {
        var run = PwshRunner.RunSeven(Functions + """
            $start = [DateTime] '2026-05-04T10:00:00'
            function New-Program([int] $Id, [int] $Parent, [int] $Seconds, [string] $Name) { [pscustomobject]@{ ProcessId = $Id; ParentProcessId = $Parent; CreationDate = $start.AddSeconds($Seconds); Name = $Name } }
            $all = @(
                (New-Program 10 1 0 'ntlike.exe'), (New-Program 11 10 1 'powershell.exe'), (New-Program 12 11 2 'dism.exe'), (New-Program 13 12 3 'dismhost.exe'),
                (New-Program 14 10 -3600 'ancien.exe'), (New-Program 15 99 2 'autre.exe'), (New-Program 16 14 5 'enfant-de-l-ancien.exe')
            )
            Write-Host (@(Get-Descendant $all 10 $start | ForEach-Object Name) -join ' ')
            """, new Dictionary<string, string> { ["SCRIPTS"] = Scripts });

        Assert.True(run.Succeeded, run.Output);
        Assert.Equal("powershell.exe dism.exe dismhost.exe", run.Output.Trim());
    }
}
