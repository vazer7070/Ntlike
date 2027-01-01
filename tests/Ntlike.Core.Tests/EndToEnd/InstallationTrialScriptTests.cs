using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.PostSetup;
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

    /// <summary>Carte débranchée, telle que l'essai du 1er janvier 2027 l'a vue : DHCP n'est retiré qu'au raccordement.</summary>
    [PowerShellFact]
    public void The_fixed_address_is_judged_before_and_after_the_card_is_plugged()
    {
        var run = Run("""
            foreach ($name in 'Test-FixedCard', 'Test-PluggedCard') { . ([scriptblock]::Create((Get-ScriptFunction $name))) }
            $address = '192.0.2.50/255.255.255.0'
            Test-FixedCard "DHCP 1 | $address | DNS 192.0.2.53" 'DHCP retiré au raccordement 1 | interface Disabled' $address
            Test-FixedCard "DHCP 0 | $address | DNS 192.0.2.53" 'DHCP retiré au raccordement  | interface Disabled' $address
            Test-FixedCard "DHCP 1 | $address | DNS 192.0.2.53" 'DHCP retiré au raccordement  | interface Enabled' $address
            Test-FixedCard 'DHCP 0 |  | DNS 192.0.2.53' 'DHCP retiré au raccordement  | interface Disabled' $address
            '-'
            $plugged = { param($Dhcp, $Lines) Test-PluggedCard ([pscustomobject]@{ Dhcp = $Dhcp; Fixe = $Lines }) '192.0.2.50' }
            & $plugged '0' @('Up', '192.0.2.50 Preferred')
            & $plugged '1' @('Up', '192.0.2.50 Preferred')
            & $plugged '0' @('Up', '192.0.2.50 Tentative')
            & $plugged '0' @('Up', '192.0.2.50 Preferred', '169.254.173.158 Preferred')
            & $plugged '0' @('Up', '192.168.77.51 Preferred', '192.0.2.50 Preferred')
            & $plugged '0' @('Disconnected', '192.0.2.50 Preferred')
            """);

        Assert.Equal("True True False False - True False False False False False", string.Join(' ', run));
    }

    /// <summary>Fenêtre de console de Windows, fenêtre du Terminal ; ni l'Explorateur, ni un autre programme.</summary>
    [PowerShellFact]
    public void A_console_window_is_recognized()
    {
        var run = Run("""
            . ([scriptblock]::Create((Get-ScriptFunction 'Find-ConsoleWindow')))
            Find-ConsoleWindow @(
                'fenêtre|Shell_TrayWnd|explorer|', 'fenêtre|Progman|explorer|Program Manager', 'fenêtre|Notepad|notepad|WindowsTerminal|x',
                'fenêtre|ConsoleWindowClass|powershell|1', 'fenêtre|CASCADIA_HOSTING_WINDOW_CLASS|WindowsTerminal|2', 'fenêtre|Autre|WindowsTerminal|3', 'lecteurs|1234')
            """);

        Assert.Equal(["fenêtre|ConsoleWindowClass|powershell|1", "fenêtre|CASCADIA_HOSTING_WINDOW_CLASS|WindowsTerminal|2", "fenêtre|Autre|WindowsTerminal|3"], run);
    }

    /// <summary>Valeurs lues dans le catalogue pour la version installée, comme NTLike les confie au script de chaque utilisateur.</summary>
    [PowerShellFact]
    public void The_user_classes_of_the_tweaks_are_expected()
    {
        var run = Run("""
            # Dans un bloc créé à la volée, $PSScriptRoot est vide.
            $text = (Get-ScriptFunction 'Get-UserClasses').Replace('(Join-Path $PSScriptRoot ''..\..\src\Ntlike.Core\Catalog\Data\tweaks.json'')', '$env:CATALOG')
            $script:Utf8 = New-Object System.Text.UTF8Encoding $false
            . ([scriptblock]::Create($text))
            Get-UserClasses @('shell.classic-context-menu', 'shell.explorer-hide-gallery', 'system.enable-long-paths') 26200
            '-'
            Get-UserClasses @('shell.classic-context-menu', 'shell.explorer-hide-gallery') 19045
            """);

        Assert.Equal(
            [@"CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32||", @"CLSID\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}|System.IsPinnedToNameSpaceTree|0", "-"],
            run);
    }

    /// <summary>La lecture des fenêtres se compile et finit sous Windows PowerShell 5.1 ; la session du test n'a pas forcément de bureau.</summary>
    [WindowsFact]
    public void The_windows_of_the_session_are_listed()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-fenetres-");
        try
        {
            var text = File.ReadAllText(Path.Combine(Folder, "Test-Installation.ps1"));
            var start = text.IndexOf("$listWindows = {", StringComparison.Ordinal) + "$listWindows = {".Length;
            var block = text[start..text.IndexOf("\n}\r\n\r\n# ", start, StringComparison.Ordinal)];
            Assert.Contains("Start-Sleep -Seconds 15", block, StringComparison.Ordinal);
            var path = Path.Combine(folder.FullName, "fenetres.ps1");
            File.WriteAllText(path, block.Replace("Start-Sleep -Seconds 15", string.Empty, StringComparison.Ordinal), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var run = PowerShellRunner.RunFile(path, executable: Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));

            var list = Path.Combine(folder.FullName, "fenetres.txt");
            Assert.True(SpinWait.SpinUntil(() => File.Exists(list), TimeSpan.FromSeconds(60)), run.StandardOutput + run.StandardError);
            Assert.All(File.ReadAllLines(list), l => Assert.Matches(@"^(fenêtre\|[^|]*\|[^|]+\||lecteurs\|\d+$)", l));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Lignes écrites par un bloc qui emploie les fonctions de Test-Installation.ps1, prises dans son texte.</summary>
    private static List<string> Run(string body)
    {
        var environment = new Dictionary<string, string>
        {
            ["SCRIPT"] = Path.Combine(Folder, "Test-Installation.ps1"),
            ["CATALOG"] = PresetTestFiles.InRepo("src", "Ntlike.Core", "Catalog", "Data", "tweaks.json"),
        };
        var run = PowerShellRunner.Run(
            """
            $ErrorActionPreference = 'Stop'
            $ast = [System.Management.Automation.Language.Parser]::ParseFile($env:SCRIPT, [ref]$null, [ref]$null)
            function Get-ScriptFunction([string] $Name) {
                $found = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $Name }, $true))
                if ($found.Count -ne 1) { throw "$Name : $($found.Count) définition(s) dans le script." }
                $found[0].Extent.Text
            }

            """ + body,
            environment);
        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        return [.. run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r'))];
    }

    [GeneratedRegex(@"(?:Join-Path (?<from>\$PSScriptRoot|\$repository|\$tests|\(Split-Path -Parent \$PSScriptRoot\))|Invoke-Script) '(?<file>[^']+)'")]
    private static partial Regex NamedFile();
}
