using System.Text;
using Ntlike.Core.Imaging;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary>
/// <c>tests/EndToEnd/Test-OtherImages.ps1</c> ne se lance que sur un vrai Windows, avec une image à télécharger. Ce qui ne demande ni l'un ni
/// l'autre est contrôlé ici.
/// </summary>
public sealed class TestOtherImagesTests
{
    /// <summary>Définit les fonctions du script sans lancer l'essai.</summary>
    private const string Functions = """
        Set-StrictMode -Version Latest
        . (Join-Path $env:SCRIPTS 'Common.ps1')
        . (Join-Path $env:SCRIPTS 'Images.ps1')
        $tree = [Management.Automation.Language.Parser]::ParseFile((Join-Path $env:SCRIPTS 'Test-OtherImages.ps1'), [ref] $null, [ref] $null)
        foreach ($function in $tree.FindAll({ $args[0] -is [Management.Automation.Language.FunctionDefinitionAst] }, $false)) { . ([scriptblock]::Create($function.Extent.Text.Replace('$PSScriptRoot', '$env:SCRIPTS'))) }

        """;

    private static string Scripts => PresetTestFiles.InRepo("tests", "EndToEnd");

    [Fact]
    public void Script_IsValidInPowerShell51()
    {
        var path = Path.Combine(Scripts, "Test-OtherImages.ps1");

        Assert.True(File.ReadAllBytes(path) is [0xEF, 0xBB, 0xBF, ..], "Windows PowerShell 5.1 lit les accents d'un script seulement avec un BOM.");
        ScriptChecks.AssertPowerShell51(File.ReadAllText(path));
    }

    /// <summary>L'essai lance les commandes de la « Première image » telles que le README les écrit : il doit les y trouver.</summary>
    [PowerShellFact]
    public void Readme_HasTheCommandsOfTheTrial()
    {
        var run = PwshRunner.RunSeven(Functions + "Read-Readme | ForEach-Object { Write-Host $_ }", new Dictionary<string, string> { ["SCRIPTS"] = Scripts });

        Assert.True(run.Succeeded, run.Output);
        var lines = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(5, lines.Length);
        Assert.Contains("windows11-consumer --language fr-FR", lines[0], StringComparison.Ordinal);
        Assert.Contains("Where-Object editionId -eq 'Professional'", lines[1], StringComparison.Ordinal);
        Assert.Contains(@"C:\NTLike\", lines[4], StringComparison.Ordinal);
    }

    /// <summary>
    /// L'essai attend du registre des valeurs que NTLike y écrit bien pour l'édition installée : plusieurs réglages du preset du README ne
    /// visent que Entreprise et Éducation.
    /// </summary>
    [PowerShellFact]
    public void ExpectedValues_AreWrittenForTheEditionsOfTheTrial()
    {
        var run = PwshRunner.RunSeven(Functions + """
            $values = $tree.Find({ $args[0] -is [Management.Automation.Language.AssignmentStatementAst] -and $args[0].Left.Extent.Text -eq '$tweakValues' }, $false)
            . ([scriptblock]::Create($values.Extent.Text))
            foreach ($id in $tweakValues.Keys) { Write-Host "$id|HKLM\$($tweakValues[$id] -join '|')" }
            """, new Dictionary<string, string> { ["SCRIPTS"] = Scripts });

        Assert.True(run.Succeeded, run.Output);
        var lines = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.NotEmpty(lines);
        Assert.All(lines, line =>
        {
            var parts = line.Split('|');
            var edition = parts[0].StartsWith("server.", StringComparison.Ordinal)
                ? new WimImageInfo { EditionId = "ServerStandardEval", InstallationType = "Server" }
                : new WimImageInfo { EditionId = "Professional", InstallationType = "Client" };
            var resolution = Assert.IsType<TweakEntry>(TweakCatalog.Default.Find(parts[0])).Resolve(null, edition);

            Assert.Equal(TweakApplicability.Applicable, resolution.Applicability);
            Assert.Contains(line, resolution.Operations.Select(o => $"{parts[0]}|{o.Key}|{o.Name}|{o.Data}"));
        });
    }

    /// <summary>Le pilote ajouté doit aller à la version de Windows de l'image, d'après les sections de son .inf.</summary>
    [PowerShellFact]
    public void Driver_FitsTheBuildOfTheImage()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-images-");
        try
        {
            foreach (var (name, models, size) in new[] { ("recent", "NTamd64.10.0...22000", 10), ("ancien", "NTamd64.6.1", 200), ("autre", "NTx86", 1), ("dix", "NTamd64.10.0", 150), ("double", "NTamd64.10.0...26100, NTamd64.10.0...17763", 100) })
            {
                var driver = folder.CreateSubdirectory(name).FullName;
                File.WriteAllText(Path.Combine(driver, name + ".inf"), $"[Manufacturer]\r\n%M%=Std,{models}\r\n[I.Services]\r\nAddService = {name}svc, 0x2, S\r\n", Encoding.Unicode);
                File.WriteAllBytes(Path.Combine(driver, name + ".sys"), new byte[size * 1000]);
            }

            var run = PwshRunner.RunSeven(Functions + """
                function Get-WindowsDriver([switch] $Online) { foreach ($file in Get-ChildItem -Path $env:DRIVERS -Recurse -Filter '*.inf') { [pscustomobject]@{ Driver = "$($file.BaseName)"; OriginalFileName = $file.FullName } } }
                function Invoke-Logged([string] $FilePath, [string[]] $Arguments) { 0 }
                foreach ($build in 26100, 17763, 14393, 9600) { $found = Export-Driver $build (Join-Path $env:DRIVERS 'sortie'); Write-Host "$build $($found.Inf) $($found.Services)" }
                """, new Dictionary<string, string> { ["SCRIPTS"] = Scripts, ["DRIVERS"] = folder.FullName, ["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot") ?? "/" });

            Assert.True(run.Succeeded, run.Output);
            Assert.Equal(
                ["26100 recent.inf recentsvc", "17763 double.inf doublesvc", "14393 dix.inf dixsvc", "9600 ancien.inf anciensvc"],
                run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Hyper-V n'ouvre pas de session dans Windows Server 2012 R2 : la machine est lue sur son disque. Ce qui ne s'y lit pas est ignoré, pas
    /// réussi ; ce qui s'y lit est comparé comme dans une machine en marche.
    /// </summary>
    [PowerShellFact]
    public void OldServer_IsReadOnItsDisk()
    {
        ReadOldServer(isRight: true);
        ReadOldServer(isRight: false);
    }

    private static void ReadOldServer(bool isRight)
    {
        var disk = Directory.CreateTempSubdirectory("ntlike-images-");
        try
        {
            File.WriteAllText(Path.Combine(disk.CreateSubdirectory(Path.Combine("Windows", "System32", "config")).FullName, "SYSTEM"), string.Empty);
            if (isRight)
            {
                File.WriteAllText(Path.Combine(disk.FullName, "fait.txt"), "fait\r\n");
            }

            var run = PwshRunner.RunSeven(Functions + """
                $isOld = $true; $isReadme = $false; $System = 'server-2012r2'; $marker = 'NTLikeEssai'; $machineName = 'ESSAI-VM'; $tweakValues = @{}
                $script:language = 'en-US'; $script:installedBuild = '9600'
                $script:chosenEdition = [pscustomobject]@{ EditionId = 'ServerStandardEval'; InstallationType = 'Server'; Build = 9600 }
                $script:journal = [pscustomobject]@{ id = 'B1' }
                $script:asked = [pscustomobject]@{ Accounts = @('Testeur'); Software = @('Commande'); Apps = @(); Capabilities = @(); FeaturesOff = @('SMB1Protocol'); FeaturesOn = @('TelnetClient')
                    Tasks = @('\Microsoft\Un'); ServicesOff = @('Spooler'); ServicesGone = @('WalletService'); Tweaks = @(); Driver = $null }
                function Add-Check([string] $Name, [string] $Result, [string] $Detail) { Write-Host "$Result|$Name|$Detail" }
                function Get-VM { [pscustomobject]@{ State = 'Off' } }
                function Read-MachineDisk([string] $Machine, [scriptblock] $Reading) { & $Reading $env:DISK }
                function Use-Hive([string] $Path, [string] $Name, [scriptblock] $Action) {
                    $keys = [pscustomobject]@{} | Add-Member -PassThru ScriptMethod GetSubKeyNames { 'en-US' } | Add-Member -PassThru ScriptMethod Close { }
                    & $Action ([pscustomobject]@{ Hive = $Name } | Add-Member -PassThru ScriptMethod OpenSubKey { $keys }.GetNewClosure())
                }
                function Get-RegistryValue($Hive, [string] $Path, [string] $ValueName) {
                    switch ("$($Hive.Hive)\$Path\$ValueName") {
                        'SYSTEM\Select\Current' { 1 }
                        'SYSTEM\ControlSet001\Control\ComputerName\ComputerName\ComputerName' { 'ESSAI-VM' }
                        'SOFTWARE\Microsoft\Windows NT\CurrentVersion\EditionID' { 'ServerStandardEval' }
                        'SOFTWARE\Microsoft\Windows NT\CurrentVersion\InstallationType' { 'Server' }
                        'SOFTWARE\Microsoft\Windows NT\CurrentVersion\CurrentBuild' { '9600' }
                        'SOFTWARE\NTLikeEssai\Image' { 'server-2012r2' }
                    }
                }
                function Get-BuildIdentity { 'B1' }
                function Get-ServiceList { [pscustomobject]@{ Name = 'Spooler'; Start = 4 } }
                function Get-TaskList { '\Microsoft\Deux' }
                function Get-AppxProvisionedPackage { throw 'refusée' }
                function Get-WindowsDriver { }
                function Get-WindowsOptionalFeature { [pscustomobject]@{ FeatureName = 'TelnetClient'; State = 'Enabled' } }
                Confirm-Guest 'NTLike-Essai-1'
                """, new Dictionary<string, string> { ["SCRIPTS"] = Scripts, ["DISK"] = disk.FullName });

            Assert.True(run.Succeeded, run.Output);
            var lines = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(isRight ? [] : ["Dans la machine : commande de la post-installation"], lines.Where(l => l.StartsWith("ECHEC|", StringComparison.Ordinal)).Select(l => l.Split('|')[1]));
            Assert.Contains(lines, l => l.StartsWith("IGNORE|Dans la machine : compte administrateur|non lu", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.StartsWith("IGNORE|Dans la machine : capacités retirées|non lu", StringComparison.Ordinal));
            foreach (var name in new[] { "nom", "édition, type, build", "langue", "construction", "fonctionnalités désactivées", "tâches retirées", "fonctionnalités activées", "services", "valeurs du registre" })
            {
                Assert.Contains(lines, l => l.StartsWith($"OK|Dans la machine : {name}|", StringComparison.Ordinal));
            }
        }
        finally
        {
            disk.Delete(recursive: true);
        }
    }

    /// <summary>Le lancement sur GitHub propose toutes les images que le script sait essayer.</summary>
    [Fact]
    public void Workflow_OffersTheImagesOfTheScript()
    {
        var script = File.ReadAllText(Path.Combine(Scripts, "Test-OtherImages.ps1"));
        var known = script.Split("[ValidateSet(")[1].Split(")]")[0].Split(',').Select(v => v.Trim(' ', '\'')).ToList();
        Assert.Contains("server-2012r2", known);
        Assert.Contains($"options: [{string.Join(", ", known)}]", File.ReadAllText(PresetTestFiles.InRepo(".github", "workflows", "end-to-end.yml")), StringComparison.Ordinal);
    }
}
