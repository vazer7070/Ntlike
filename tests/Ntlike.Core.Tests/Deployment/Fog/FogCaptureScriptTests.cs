using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ntlike.Core.Catalog;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>
/// Comportement de <c>prepare-capture.ps1</c>, exécuté par <c>pwsh</c> avec des commandes Windows simulées : compte refusé pour
/// sysprep, préparation du client FOG, nettoyage des fichiers de réponses et lignes ajoutées à SetupComplete.cmd.
/// </summary>
public sealed partial class FogCaptureScriptTests : IDisposable
{
    /// <summary>Premier passage, sur les postes déployés, du script qui efface les mots de passe du fichier de réponses.</summary>
    private const string CleanupLines =
        "rem NTLike : nettoyage du fichier de reponses\r\n"
        + @"if exist ""%SystemRoot%\Setup\Scripts\NTLikeClone.ps1"" ""%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"" "
        + @"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""%SystemRoot%\Setup\Scripts\NTLikeClone.ps1"" >nul 2>&1"
        + "\r\n";

    /// <summary>Première instruction exécutée par le script, après toutes ses fonctions.</summary>
    private const string BodyStart = "if (-not (Test-NtlikeAdministrator)) {";

    /// <summary>Commandes simulées, définies après les fonctions du script : elles les remplacent et laissent une trace sur la sortie.</summary>
    private const string Mocks = """
        $env:SystemRoot = Join-Path $env:NTL_TEST_ROOT 'Windows'
        $env:ProgramData = Join-Path $env:NTL_TEST_ROOT 'ProgramData'
        $env:SystemDrive = 'Z:'
        function Test-NtlikeAdministrator { return $true }
        function Test-NtlikeLocalSystem { return ($env:NTL_TEST_SYSTEM -eq '1') }
        function Get-NtlikeLocalMacs { return $env:NTL_TEST_MACS -split ',' }
        function Read-Host {
            param([string]$Prompt)
            Write-Host "ASK|$Prompt"
            if (-not $env:NTL_TEST_ANSWER) { throw 'PowerShell is in NonInteractive mode.' }
            return $env:NTL_TEST_ANSWER
        }
        function Get-CimInstance { param($Namespace, $ClassName, $Filter, $ErrorAction) }
        function Get-Service { param([string]$Name, $ErrorAction) if (($env:NTL_TEST_SERVICES -split ',') -contains $Name) { return $Name } }
        function Stop-Service { param([string]$Name, [switch]$Force, $ErrorAction) Write-Host "STOP|$Name" }
        function Set-Service { param([string]$Name, [string]$StartupType) Write-Host "SET|$Name|$StartupType" }
        function schtasks.exe {
            $xml = [Array]::IndexOf($args, '/xml')
            if ($xml -ge 0) { Copy-Item -LiteralPath $args[$xml + 1] -Destination (Join-Path $env:NTL_TEST_ROOT 'task.xml'); $args[$xml + 1] = '<xml>' }
            Write-Host ('TASK|' + ($args -join ' ')); $global:LASTEXITCODE = [int]$env:NTL_TEST_TASK_CODE
        }
        function reg.exe { Write-Host ('REG|' + ($args -join ' ')) }
        $script:NtlSleeps = -1
        function Get-ScheduledTask {
            param([string]$TaskPath, [string]$TaskName, $ErrorAction)
            if (-not $env:NTL_TEST_RESETBASE -or ($env:NTL_TEST_RESETBASE -eq 'done' -and $script:NtlSleeps -ge 3)) { return }
            return [pscustomobject]@{ State = $(if ($script:NtlSleeps -ge 0 -and $script:NtlSleeps -lt 3) { 'Running' } else { 'Ready' }) }
        }
        function Enable-ScheduledTask { param([string]$TaskPath, [string]$TaskName, $ErrorAction) Write-Host "SCHEDULED|enable|$TaskPath$TaskName" }
        function Disable-ScheduledTask { param([string]$TaskPath, [string]$TaskName, $ErrorAction) Write-Host "SCHEDULED|disable|$TaskPath$TaskName" }
        function Start-ScheduledTask {
            param([string]$TaskPath, [string]$TaskName, $ErrorAction)
            if ($env:NTL_TEST_RESETBASE -eq 'refused') { throw 'Accès refusé.' }
            $script:NtlSleeps = 0
            Write-Host "SCHEDULED|start|$TaskPath$TaskName"
        }
        function Unregister-ScheduledTask { param([string]$TaskPath, [string]$TaskName, [switch]$Confirm, $ErrorAction) Write-Host "ENDTASK|$TaskPath$TaskName" }
        function Start-Sleep { param([int]$Seconds) if ($script:NtlSleeps -ge 0) { $script:NtlSleeps++ }; Write-Host 'SLEEP' }
        function Remove-Item {
            param([string]$LiteralPath, [switch]$Recurse, [switch]$Force, $ErrorAction)
            if ($LiteralPath -like 'HKLM:*') { Write-Host "DELETE|$LiteralPath" } else { Microsoft.PowerShell.Management\Remove-Item @PSBoundParameters }
        }
        function Start-Process {
            param([string]$FilePath, [string]$ArgumentList, [switch]$Wait, [switch]$PassThru, [switch]$NoNewWindow)
            Write-Host "RUN|$(Split-Path -Leaf $FilePath)|$ArgumentList"
            return [pscustomobject]@{ ExitCode = 0 }
        }

        """;

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ntlike-capture-");

    public FogCaptureScriptTests()
    {
        var sysprep = Directory.CreateDirectory(Path.Combine(Windows, "System32", "Sysprep"));
        File.WriteAllText(Path.Combine(sysprep.FullName, "sysprep.exe"), string.Empty);
        var agent = Directory.CreateDirectory(Path.Combine(_root.FullName, "ProgramData", "FOG", "agent"));
        File.WriteAllText(Path.Combine(agent.FullName, "key.pem"), "clé");
        File.WriteAllText(Path.Combine(agent.FullName, "cert.pem"), "certificat");
        File.WriteAllText(Path.Combine(agent.FullName, "agent.toml"), "configuration");
    }

    private string Windows => Path.Combine(_root.FullName, "Windows");

    private string SetupComplete => Path.Combine(Windows, "Setup", "Scripts", "SetupComplete.cmd");

    private string CloneScript => Path.Combine(Windows, "Setup", "Scripts", "NTLikeClone.ps1");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void Local_system_account_cannot_run_sysprep()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var lines = Run(system: true);

        var error = Assert.Single(lines, l => l.StartsWith("THROW|", StringComparison.Ordinal));
        Assert.Contains("compte système local", error);
        Assert.Contains("jamais depuis un snapin FOG, une tâche planifiée SYSTEM ou SetupComplete.cmd", error);

        // Rien n'a été modifié avant le refus.
        Assert.DoesNotContain(lines, l => l.StartsWith("STOP|", StringComparison.Ordinal) || l.StartsWith("SET|", StringComparison.Ordinal) || l.StartsWith("RUN|", StringComparison.Ordinal));
        Assert.False(File.Exists(SetupComplete));
        Assert.True(File.Exists(Path.Combine(_root.FullName, "ProgramData", "FOG", "agent", "key.pem")));
    }

    [Fact]
    public void Local_system_account_may_prepare_the_client_without_sysprep()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var lines = Run(system: true, arguments: "-SkipSysprep");

        Assert.DoesNotContain(lines, l => l.StartsWith("THROW|", StringComparison.Ordinal) || l.StartsWith("RUN|", StringComparison.Ordinal));
        Assert.Contains("SET|fog-agent|Disabled", lines);
    }

    [Fact]
    public void Administrator_session_prepares_the_client_then_runs_sysprep()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var lines = Run();

        Assert.DoesNotContain(lines, l => l.StartsWith("THROW|", StringComparison.Ordinal) || l.StartsWith("WARN|", StringComparison.Ordinal));
        var stop = IndexOf(lines, "STOP|fog-agent");
        var disable = IndexOf(lines, "SET|fog-agent|Disabled");
        var sysprep = lines.ToList().FindIndex(l => l.StartsWith("RUN|sysprep.exe|/generalize /oobe /shutdown /unattend:\"", StringComparison.Ordinal));
        Assert.True(stop < disable && disable < sysprep, string.Join(Environment.NewLine, lines));

        // L'identité de l'agent est supprimée, pas sa configuration.
        var agent = Path.Combine(_root.FullName, "ProgramData", "FOG", "agent");
        Assert.Equal(["agent.toml"], Directory.GetFiles(agent).Select(f => Path.GetFileName(f)).ToArray());
    }

    /// <summary>Le nettoyage remis au premier démarrage est fini avant sysprep ; sinon il est suspendu et chaque clone le reprend.</summary>
    [Theory]
    [InlineData("done", 3)]
    [InlineData("late", 3)]
    [InlineData("refused", 1)]
    public void Component_store_cleanup_ends_before_sysprep_or_is_left_to_the_clones(string outcome, int waits)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        const string task = @"\NTLike\ResetBase", again = @"schtasks.exe /change /tn ""\NTLike\ResetBase"" /enable >nul 2>&1";
        const string tries = @"DELETE|HKLM:\SOFTWARE\NTLike\ResetBase";
        var lines = Run(resetBase: outcome);

        Assert.DoesNotContain(lines, l => l.StartsWith("THROW|", StringComparison.Ordinal));
        var sysprep = lines.ToList().FindIndex(l => l.StartsWith("RUN|sysprep.exe|", StringComparison.Ordinal));
        Assert.Equal(waits, lines.Take(sysprep).Count(l => l == "SLEEP"));
        Assert.Equal(outcome == "refused" ? 0 : 1, lines.Take(sysprep).Count(l => l == "SCHEDULED|start|" + task));
        Assert.True(IndexOf(lines, tries) < IndexOf(lines, "SCHEDULED|enable|" + task));
        var clone = File.ReadAllText(Path.ChangeExtension(CloneScript, ".cmd"));
        if (outcome == "done")
        {
            Assert.DoesNotContain(lines, l => l.StartsWith("WARN|", StringComparison.Ordinal) || l.StartsWith("SCHEDULED|disable", StringComparison.Ordinal));
            Assert.DoesNotContain(again, File.ReadAllText(SetupComplete) + clone);
            return;
        }

        Assert.Contains(lines, l => l.StartsWith("WARN|Nettoyage du magasin de composants non terminé", StringComparison.Ordinal));
        Assert.Equal(2, lines.Count(l => l == tries));
        Assert.True(IndexOf(lines, "SCHEDULED|disable|" + task) < sysprep);
        Assert.Contains(again, File.ReadAllText(SetupComplete));
        Assert.Contains(again, clone);
    }

    [Fact]
    public void Services_are_enabled_again_with_their_original_start_type()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        _ = Run(services: "fog-agent,FOGService", configure: p => p.PostSetup.CleanupAnswerFiles = false);

        Assert.Equal(
            "@echo off\r\n"
            + "rem NTLike : reactivation du service fog-agent\r\n"
            + "sc config fog-agent start= auto >nul\r\n"
            + "net start fog-agent >nul 2>&1\r\n"
            + "rem NTLike : reactivation du service FOGService\r\n"
            + "sc config FOGService start= delayed-auto >nul\r\n"
            + "net start FOGService >nul 2>&1\r\n",
            File.ReadAllText(SetupComplete));
    }

    /// <summary>
    /// Avec une clé OEM, Windows ignore SetupComplete.cmd : une tâche exécute les mêmes lignes sur le clone, une fois
    /// l'installation finie, puis se supprime. Sans elle, l'agent FOG resterait désactivé.
    /// </summary>
    [Fact]
    public void Clone_task_runs_the_same_lines_when_windows_ignores_setupcomplete()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var lines = Run();
        Run();

        var clone = File.ReadAllText(Path.Combine(Windows, "Setup", "Scripts", "NTLikeClone.cmd"));
        ScriptChecks.AssertBatchFile(clone);
        Assert.True(IndexOf(lines, @"TASK|/create /tn \NTLike\CloneSetup /xml <xml> /f") < lines.ToList().FindIndex(l => l.StartsWith("RUN|sysprep.exe", StringComparison.Ordinal)));

        // Un ordinateur portable sur batterie exécute la tâche, et une OOBE laissée ouverte des jours ne l'arrête pas.
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var task = XDocument.Load(Path.Combine(_root.FullName, "task.xml")).Root!;
        string Value(string name) => task.Descendants(ns + name).Single().Value;
        Assert.Equal(["false", "false", "PT0S", "S-1-5-18"], new[] { Value("DisallowStartIfOnBatteries"), Value("StopIfGoingOnBatteries"), Value("ExecutionTimeLimit"), Value("UserId") });
        Assert.Equal(@"/d /q /c %SystemRoot%\Setup\Scripts\NTLikeClone.cmd", Value("Arguments"));
        Assert.Equal(["BootTrigger", "LogonTrigger"], task.Element(ns + "Triggers")!.Elements().Select(e => e.Name.LocalName));
        Assert.Equal("PT30M", Value("Delay"));
        Assert.False(File.Exists(Path.Combine(Windows, "Setup", "Scripts", "NTLikeClone.xml")));

        var cleanup = clone.IndexOf("-File \"%~dpn0.ps1\" -Trigger Startup", StringComparison.Ordinal);
        var wait = clone.IndexOf("if %ERRORLEVEL% NEQ 0 goto ntl_wait", StringComparison.Ordinal);
        var enable = clone.IndexOf("sc config fog-agent start= auto >nul\r\nnet start fog-agent >nul 2>&1\r\n", StringComparison.Ordinal);
        var delete = clone.IndexOf("schtasks.exe /delete /tn \"\\NTLike\\CloneSetup\" /f", StringComparison.Ordinal);
        var keep = clone.IndexOf("if not \"%NTL_CODE%\"==\"0\" exit /b 0", StringComparison.Ordinal);
        Assert.True(cleanup > 0 && cleanup < wait && wait < enable && enable < keep && keep < delete, clone);
        Assert.Equal(1, clone.Split("sc config fog-agent").Length - 1);
        Assert.EndsWith("del /f /q \"%~f0\" & exit /b 0\r\n", clone, StringComparison.Ordinal);
    }

    /// <summary>
    /// Pilotes par modèle : la tâche existe même sans rien d'autre à faire, les installe d'abord, et les clones cherchent aussi leurs
    /// pilotes dans le dossier que remplit FOS.
    /// </summary>
    [Fact]
    public void Clone_task_installs_the_drivers_of_the_model()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        WriteWindowsFiles("Setup/NTLikeDrivers/ancien.inf", "Setup/NTLikeDrivers.restart");
        var lines = Run(services: string.Empty, configure: p =>
        {
            p.PostSetup.CleanupAnswerFiles = false;
            p.Deployment.Fog.ModelDrivers.Enabled = true;
            p.Deployment.Fog.ModelDrivers.Models.Add(new FogModelDrivers { Model = "Latitude 5450", Path = @"D:\Pilotes\Dell" });
        });

        Assert.Contains(@"TASK|/create /tn \NTLike\CloneSetup /xml <xml> /f", lines);
        Assert.Contains(@"REG|add HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion /v DevicePath /t REG_EXPAND_SZ /d %SystemRoot%\inf;%SystemRoot%\Setup\NTLikeDrivers /f", lines);
        Assert.False(Directory.Exists(Path.Combine(Windows, "Setup", "NTLikeDrivers")));
        Assert.False(File.Exists(Path.Combine(Windows, "Setup", "NTLikeDrivers.restart")));
        Assert.False(File.Exists(SetupComplete));
        var clone = File.ReadAllLines(Path.Combine(Windows, "Setup", "Scripts", "NTLikeClone.cmd"));
        ScriptChecks.AssertBatchFile(string.Join("\r\n", clone) + "\r\n");
        Assert.Equal(
            @"if exist ""%SystemRoot%\Setup\NTLikeDrivers\install.cmd"" (call ""%SystemRoot%\Setup\NTLikeDrivers\install.cmd"" >nul 2>&1 && rd /s /q ""%SystemRoot%\Setup\NTLikeDrivers"" 2>nul)",
            clone[3]);
        Assert.StartsWith("if exist \"%~dpn0.ps1\"", clone[4]);

        // Redémarrage demandé par un pilote : une fois l'installation finie, une seule fois, et jamais devant quelqu'un.
        int At(string start) => Array.FindIndex(clone, l => l.StartsWith(start, StringComparison.Ordinal));
        int[] order =
        [
            At("if %ERRORLEVEL% NEQ 0 goto ntl_wait"),
            At("if not \"%NTL_CODE%\"==\"0\" exit /b 0"),
            At(@"if not exist ""%SystemRoot%\Setup\NTLikeDrivers.restart"" goto ntl_clean"),
            At(@"reg.exe query ""HKLM\SOFTWARE\NTLikeDriversRestart"" >nul 2>&1"),
            At("if %ERRORLEVEL% NEQ 0 goto ntl_clean"),
            At(@"for /f ""delims="" %%s in ('reg.exe query HKU ^| findstr.exe /c:""S-1-5-21-"" /c:""S-1-12-1-""') do reg.exe query ""%%s\Volatile Environment"" >nul 2>&1 && exit /b 0"),
            At("set \"NTL_RESTART=1\""),
            At(":ntl_clean"),
            At("schtasks.exe /delete"),
            At("del /f /q \"%~dpn0.ok\""),
            At("if defined NTL_RESTART shutdown.exe /r"),
            At("del /f /q \"%~f0\""),
        ];
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
        Assert.Contains(@"\Setup\NTLikeDrivers.restart""", clone[order[9]], StringComparison.Ordinal);
    }

    [Fact]
    public void Commands_are_inserted_before_the_final_exit_of_the_ntlike_file_once()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var original = PostSetupPlanner.Preview(TestContexts.Create(Deploy.Preset(p =>
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Réglages", Content = "Write-Output 'ok'" })))).Files.Single(f => f.FileName == "SetupComplete.cmd").Content;
        Assert.EndsWith("endlocal\r\nexit /b 0\r\n", original);
        WriteSetupComplete(Encoding.ASCII.GetBytes(original));

        var first = Run(services: "fog-agent,FOGService");
        var updated = File.ReadAllText(SetupComplete);
        var second = Run(services: "fog-agent,FOGService");

        Assert.DoesNotContain(first, l => l.StartsWith("WARN|", StringComparison.Ordinal));
        Assert.StartsWith(original[..^"exit /b 0\r\n".Length] + CleanupLines + "rem NTLike : reactivation du service fog-agent\r\n", updated);
        Assert.EndsWith("net start FOGService >nul 2>&1\r\nexit /b 0\r\n", updated);
        ScriptChecks.AssertBatchFile(updated);
        Assert.Equal(updated, File.ReadAllText(SetupComplete));
        Assert.Contains(second, l => l.Contains("SetupComplete.cmd contient déjà les lignes « nettoyage du fichier de reponses »", StringComparison.Ordinal));
        Assert.Contains(second, l => l.Contains("SetupComplete.cmd contient déjà les lignes « reactivation du service FOGService »", StringComparison.Ordinal));
    }

    [Fact]
    public void Answer_file_kept_by_windows_is_removed_from_the_deployed_machines()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        // Avant la réactivation du client FOG, qui peut redémarrer le poste.
        _ = Run();

        Assert.Equal(File.ReadAllText(Path.Combine(_root.FullName, "Kit", "clone-cleanup.ps1")), File.ReadAllText(CloneScript));
        Assert.Equal(
            "@echo off\r\n" + CleanupLines + "rem NTLike : reactivation du service fog-agent\r\nsc config fog-agent start= auto >nul\r\nnet start fog-agent >nul 2>&1\r\n",
            File.ReadAllText(SetupComplete));
    }

    /// <summary>
    /// Fichiers de réponses gardés à la demande de l'administrateur : le script des clones ne part dans l'image que pour le mot de passe
    /// de l'ouverture automatique. Celui d'une capture précédente ne reste pas.
    /// </summary>
    [Theory]
    [InlineData("<AutoLogon><Enabled>true</Enabled></AutoLogon>", true)]
    [InlineData("<u:AutoLogon xmlns:u=\"urn:schemas-microsoft-com:unattend\"/>", true)]
    [InlineData("<FirstLogonCommands><SynchronousCommand/></FirstLogonCommands>", false)]
    public void Clone_script_follows_the_automatic_logon_when_answer_files_are_kept(string setting, bool installed)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        WriteWindowsFiles("Setup/Scripts/NTLikeClone.ps1");

        _ = Run(answerFile: "<unattend>" + setting + "</unattend>", configure: p => p.PostSetup.CleanupAnswerFiles = false);

        Assert.Equal(installed, File.Exists(CloneScript));
        Assert.Equal(installed, File.ReadAllText(SetupComplete).Contains("NTLikeClone.ps1", StringComparison.Ordinal));
        if (installed)
        {
            Assert.DoesNotContain("Remove-NtlikeAnswerFiles)", File.ReadAllText(CloneScript));
        }
    }

    [Fact]
    public void Old_answer_files_of_the_reference_machine_are_not_captured()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        // Windows en garde aussi dans les sous-dossiers de ses journaux ; un autre fichier XML n'est pas concerné.
        string[] logged = ["Panther/UnattendGC/copie.xml", "System32/Sysprep/Panther/copie.xml"];
        string[] old = ["Panther/unattend.xml", "Panther/unattend-original.xml", "Panther/Unattend/autounattend.xml", .. logged];
        WriteWindowsFiles([.. old, "Panther/setupact.log", "Panther/autre.xml", "System32/Sysprep/unattend.xml"]);
        foreach (var file in logged)
        {
            File.WriteAllText(Path.Combine(Windows, file), "<unattend xmlns=\"urn:schemas-microsoft-com:unattend\"/>");
        }

        // Rien n'est supprimé sans sysprep ; le fichier passé à sysprep est conservé, où qu'il soit.
        // Le nom saisi pour cet ordinateur ne part pas non plus : la question se pose sur chaque clone.
        const string asked = "Setup/NTLike/State/ComputerName.txt";
        WriteWindowsFiles([asked]);

        // Une jonction en attente garde son mot de passe : elle ne part jamais dans l'image, avec ou sans sysprep.
        string[] joins = ["Setup/NTLike/State/Waiting/DomainJoin.ps1", "Setup/NTLike/State/Waiting/DomainJoin.ps1.secrets"];
        WriteWindowsFiles(joins);
        Assert.Contains(@"ENDTASK|\NTLike\DomainJoin", Run(arguments: "-SkipSysprep"));
        Assert.All([.. old, asked], f => Assert.True(File.Exists(Path.Combine(Windows, f)), f));
        Assert.All(joins, f => Assert.False(File.Exists(Path.Combine(Windows, f)), f));
        WriteWindowsFiles(joins);
        var lines = Run(arguments: "-AnswerFile (Join-Path $env:NTL_TEST_ROOT 'Windows/System32/Sysprep/unattend.xml')");

        Assert.All([.. old, asked, .. joins], f => Assert.False(File.Exists(Path.Combine(Windows, f)), f));
        Assert.Contains(@"ENDTASK|\NTLike\DomainJoin", lines);
        Assert.True(File.Exists(Path.Combine(Windows, "Panther", "setupact.log")));
        Assert.True(File.Exists(Path.Combine(Windows, "Panther", "autre.xml")));
        Assert.True(File.Exists(Path.Combine(Windows, "System32", "Sysprep", "unattend.xml")));
        var removed = lines.Select((l, i) => (l, i)).Where(x => x.l.Contains("Ancien fichier de réponses supprimé : ", StringComparison.Ordinal)).Select(x => x.i).ToList();
        Assert.Equal(old.Length, removed.Count);
        Assert.True(removed.Max() < lines.ToList().FindIndex(l => l.StartsWith("RUN|sysprep.exe|", StringComparison.Ordinal)), string.Join(Environment.NewLine, lines));
    }

    /// <summary>Le rapport de la machine de référence est retiré avant sysprep : chaque clone fait le sien.</summary>
    [Fact]
    public void Report_of_the_reference_machine_is_not_captured()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        Assert.DoesNotContain(Run(), l => l.Contains("Report", StringComparison.Ordinal));
        var folder = Directory.CreateDirectory(Path.Combine(Windows, "Setup", "NTLike", "Report"));
        File.WriteAllText(Path.Combine(folder.FullName, "Report.ps1"), string.Empty);

        // Sysprep lancé à la main ensuite : l'image est capturée quand même.
        Assert.Contains(Run(arguments: "-SkipSysprep"), l => l.EndsWith("Report.ps1\" -Trigger Prepare", StringComparison.Ordinal));

        var lines = Run().ToList();
        var prepared = lines.FindIndex(l => l.StartsWith("RUN|", StringComparison.Ordinal) && l.EndsWith("Report.ps1\" -Trigger Prepare", StringComparison.Ordinal));
        Assert.True(prepared >= 0 && prepared < lines.FindIndex(l => l.StartsWith("RUN|sysprep.exe|", StringComparison.Ordinal)), string.Join(Environment.NewLine, lines));
    }

    /// <summary>Le kit de capture et la post-installation nettoient les mêmes copies du fichier de réponses.</summary>
    [Fact]
    public void Answer_file_copies_are_those_of_the_post_setup_library()
    {
        var library = EmbeddedTemplates.ReadText("PostSetup/Maintenance.ps1");
        var capture = EmbeddedTemplates.ReadText("Deployment/Fog-PrepareCapture.ps1");
        var list = capture[capture.IndexOf("$AnswerFileCopies = @(", StringComparison.Ordinal)..];

        var expected = LibraryCopy().Matches(library).Select(m => $@"%{m.Groups[1].Value}%\{m.Groups[2].Value}").ToList();

        Assert.Equal(7, expected.Count);
        Assert.Equal(expected, CaptureCopy().Matches(list[..list.IndexOf("\n)", StringComparison.Ordinal)]).Select(m => m.Groups[1].Value));
    }

    [Theory]
    [InlineData("@echo off\r\necho x\r\n@EXIT 0", "@echo off\r\necho x\r\n", "@EXIT 0", false)]
    [InlineData("@echo off\r\necho x\r\ngoto :eof\r\n\r\n", "@echo off\r\necho x\r\n", "goto :eof\r\n\r\n", false)]
    [InlineData("@echo off\r\necho x", "@echo off\r\necho x\r\n", "", false)]
    [InlineData("@echo off\r\nif exist a exit /b 1\r\necho exit\r\n", "@echo off\r\nif exist a exit /b 1\r\necho exit\r\n", "", false)]
    [InlineData("exit /b 0\r\n", "", "exit /b 0\r\n", false)]
    [InlineData("call :log\r\nexit /b 0\r\n:log\r\necho x\r\nexit /b\r\n", "call :log\r\nexit /b 0\r\n:log\r\necho x\r\n", "exit /b\r\n", true)]
    [InlineData("  shutdown /r /t 0\r\necho x\r\n", "  shutdown /r /t 0\r\necho x\r\n", "", true)]
    public void Commands_are_placed_where_they_run(string original, string before, string after, bool warning)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        WriteSetupComplete(Encoding.ASCII.GetBytes(original));

        var lines = Run(arguments: "-SkipSysprep");

        Assert.Equal(
            before + "rem NTLike : reactivation du service fog-agent\r\nsc config fog-agent start= auto >nul\r\nnet start fog-agent >nul 2>&1\r\n" + after,
            File.ReadAllText(SetupComplete));
        Assert.Equal(warning, lines.Any(l => l.StartsWith("WARN|", StringComparison.Ordinal) && l.Contains("contient exit ou shutdown", StringComparison.Ordinal)));
    }

    [Fact]
    public void Other_bytes_of_the_existing_file_are_kept()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        // « é » en page de codes 850 (0x82), un octet indéfini en ANSI (0x81) et « é » en UTF-8.
        byte[] original = [.. "rem "u8, 0x82, 0x81, 0xC3, 0xA9, .. "\r\nexit\r\n"u8];
        WriteSetupComplete(original);

        _ = Run(arguments: "-SkipSysprep");

        var updated = File.ReadAllBytes(SetupComplete);
        Assert.Equal(original[..10], updated[..10]);
        Assert.Equal("exit\r\n"u8.ToArray(), updated[^6..]);
        Assert.Contains("reactivation du service fog-agent", Encoding.Latin1.GetString(updated));
    }

    [Fact]
    public void Service_stays_enabled_when_the_client_is_not_delayed()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var lines = Run(configure: p =>
        {
            p.Deployment.Fog.DelayClientUntilSetupComplete = false;
            p.PostSetup.CleanupAnswerFiles = false;
        });

        Assert.Contains("STOP|fog-agent", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("SET|", StringComparison.Ordinal));
        Assert.False(File.Exists(SetupComplete));
    }

    private static int IndexOf(IReadOnlyList<string> lines, string line)
    {
        var index = lines.ToList().IndexOf(line);
        Assert.True(index >= 0, $"Ligne absente : {line}{Environment.NewLine}{string.Join(Environment.NewLine, lines)}");
        return index;
    }

    private void WriteSetupComplete(byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SetupComplete)!);
        File.WriteAllBytes(SetupComplete, content);
    }

    private void WriteWindowsFiles(params string[] files)
    {
        foreach (var file in files.Select(f => Path.Combine(Windows, f)))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "<unattend/>");
        }
    }

    // ----- Tâche de capture -----

    /// <summary>Le certificat de FOG vient de sa propre autorité, que Windows ne connaît pas.</summary>
    [Theory]
    [InlineData("empreinte")]
    [InlineData("fichier")]
    [InlineData("sans contrôle")]
    public void Capture_task_trusts_the_authority_of_the_preset(string trust)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var authority = FogCertificatePinningTests.CreateCa("CN=FOG Server CA");
        using var server = CaptureServer(authority);
        File.WriteAllBytes(Path.Combine(_root.FullName, "fog-ca.crt"), authority.RawData);

        var lines = Run(arguments: "-CreateCaptureTask -SkipSysprep", configure: p =>
        {
            var fog = p.Deployment.Fog;
            fog.ServerUrl = server.Url;
            fog.CaFingerprint = trust == "empreinte" ? "sha256:" + FogCertificatePinning.ComputeFingerprint(authority) : null;
            fog.CaCertificatePath = trust == "fichier" ? @"D:\FOG\ca.cert.der" : null;
            fog.IgnoreCertificateErrors = trust == "sans contrôle";
        });

        Assert.True(lines.Any(l => l.Contains("Tâche de capture créée (n° 9)", StringComparison.Ordinal)), string.Join('\n', lines));
        Assert.Equal(trust == "sans contrôle", lines.Contains("WARN|Certificat du serveur FOG non vérifié."));
        var created = Assert.Single(server.Requests, r => r.StartsWith("POST /fog/api/v1/image ", StringComparison.Ordinal));
        Assert.Contains("Authorization: Bearer fog_essai", created, StringComparison.Ordinal);
        Assert.Contains("\"osID\"", created, StringComparison.Ordinal);
        Assert.DoesNotContain(server.Requests, r => r.Contains("/management/other/", StringComparison.Ordinal) && r.Contains("Bearer", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("inconnue", "donnez l'empreinte de l'autorité de FOG avec -CaFingerprint")]
    [InlineData("autre signataire", "donnez l'empreinte de l'autorité de FOG avec -CaFingerprint")]
    [InlineData("autre nom", "donnez l'empreinte de l'autorité de FOG avec -CaFingerprint")]
    [InlineData("autre empreinte", "n'a pas l'empreinte attendue")]
    public void Capture_task_never_sends_the_token_to_another_server(string problem, string message)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var authority = FogCertificatePinningTests.CreateCa("CN=FOG Server CA");
        using var other = FogCertificatePinningTests.CreateCa("CN=FOG Server CA");
        using var server = CaptureServer(authority, problem == "autre signataire" ? other : null, problem == "autre nom" ? "autre.example.test" : "localhost");

        var lines = Run(arguments: "-CreateCaptureTask -SkipSysprep", configure: p =>
        {
            p.Deployment.Fog.ServerUrl = server.Url;
            p.Deployment.Fog.CaFingerprint = problem == "inconnue" ? null : FogCertificatePinning.ComputeFingerprint(problem == "autre empreinte" ? other : authority);
        });

        Assert.Contains(message, Assert.Single(lines, l => l.StartsWith("THROW|", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.DoesNotContain(server.Requests, r => r.Contains("fog_essai", StringComparison.Ordinal));
    }

    [Fact]
    public void Capture_task_shows_the_problem_that_FOG_reports()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var authority = FogCertificatePinningTests.CreateCa("CN=FOG Server CA");
        using var server = CaptureServer(authority);
        server.Routes.Remove("POST api/v1/host/5/task");

        var lines = Run(arguments: "-CreateCaptureTask -SkipSysprep", configure: p =>
        {
            p.Deployment.Fog.ServerUrl = server.Url;
            p.Deployment.Fog.CaFingerprint = FogCertificatePinning.ComputeFingerprint(authority);
        });

        Assert.Contains("THROW|API FOG, POST host/5/task : Introuvable (route.not_found) : rien ici", lines);
    }

    [Theory]
    [InlineData("macaddressassociation", """{"data":[{"hostID":5,"mac":"00:15:5d:aa:bb:dd"}]}""", "adresse MAC")]
    [InlineData("macaddressassociation", """{"data":[{"hostID":5,"mac":"00:15:5d:aa:bb:cc","imageIgnore":"1"}]}""", "adresse MAC")]
    [InlineData("macaddressassociation", """{"data":[{"hostID":5,"mac":"00:15:5d:aa:bb:cc"},{"hostID":6,"mac":"00:15:5d:aa:bb:cc"}]}""", "plusieurs hôtes")]
    [InlineData("host/5", """{"id":6,"name":"autre","imageID":0}""", "hôte demandé")]
    [InlineData("host/5", """{"id":5,"name":"REFERENCE","pending":"1"}""", "hôte demandé")]
    [InlineData("task/current", """{"data":[{"id":8,"hostID":5}]}""", "tâche active")]
    [InlineData("image", """{"data":[{"id":7,"name":"Poste NTLike","protected":"1"}]}""", "protégée")]
    [InlineData("image", """{"data":[{"id":7,"name":"Poste NTLike"},{"id":8,"name":"Poste NTLike"}]}""", "Plusieurs images")]
    [InlineData("image", """{"data":[{"id":0,"name":"Poste NTLike"}]}""", "identifiant")]
    [InlineData("image", """{}""", "liste")]
    public void Capture_preflight_refuses_uncertain_state_before_writing(string route, string json, string message)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var authority = FogCertificatePinningTests.CreateCa("CN=FOG Server CA");
        using var server = CaptureServer(authority);
        server.Routes["GET api/v1/" + route] = json;

        var lines = TryCapture(server, authority);

        Assert.Contains(lines, line => line.StartsWith("THROW|", StringComparison.Ordinal) && line.Contains(message, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(server.Requests, r => !r.StartsWith("GET ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Capture_preflight_checks_other_cards_and_later_pages(bool otherCard)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var authority = FogCertificatePinningTests.CreateCa("CN=FOG Server CA");
        using var server = CaptureServer(authority);
        server.Routes["GET api/v1/task/current"] = """{"data":[{"hostID":9}],"page":{"start":0},"links":{"next":"?start=1"}}""";
        server.Reply = request => otherCard && request.Contains("aa%3Abb%3Add", StringComparison.OrdinalIgnoreCase)
            ? """{"data":[{"hostID":6,"mac":"00:15:5d:aa:bb:dd","primary":true}]}"""
            : request.Contains("start=1", StringComparison.Ordinal) ? """{"data":[{"hostID":5,"id":18}]}""" : null;

        var lines = TryCapture(server, authority, otherCard ? "00:15:5d:aa:bb:cc,00:15:5d:aa:bb:dd" : "00:15:5d:aa:bb:cc");

        Assert.Contains(lines, line => line.StartsWith("THROW|", StringComparison.Ordinal) && line.Contains(otherCard ? "plusieurs hôtes" : "tâche active", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(server.Requests, r => !r.StartsWith("GET ", StringComparison.Ordinal));
    }

    /// <summary>FOG retient l'hôte dont la MAC principale est là : une station d'accueil inscrite ailleurs ne gêne pas.</summary>
    [Theory]
    [InlineData("00:15:5d:aa:bb:cc,00:15:5d:aa:bb:dd", false)]
    [InlineData("00:15:5d:aa:bb:dd,00:15:5d:aa:bb:cc", false)]
    [InlineData("00:15:5d:aa:bb:cc,00:15:5d:aa:bb:dd", true)]
    public void Host_of_the_main_address_wins_over_a_dock_of_another_host(string macs, bool none)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var authority = FogCertificatePinningTests.CreateCa("CN=FOG Server CA");
        using var server = CaptureServer(authority);
        var known = server.Reply;
        server.Reply = request => request.Contains("aa%3Abb%3Add", StringComparison.OrdinalIgnoreCase)
            ? """{"data":[{"id":2,"hostID":6,"mac":"00:15:5d:aa:bb:dd","pending":false,"primary":false,"imageIgnore":false}]}"""
            : none && request.Contains("aa%3Abb%3Acc", StringComparison.OrdinalIgnoreCase)
                ? """{"data":[{"id":1,"hostID":5,"mac":"00:15:5d:aa:bb:cc","pending":false,"primary":false,"imageIgnore":false}]}"""
                : known!(request);

        var lines = Capture(server, authority, macs: macs);

        if (none)
        {
            Assert.Contains(lines, l => l.StartsWith("THROW|", StringComparison.Ordinal) && l.Contains("plusieurs hôtes", StringComparison.Ordinal));
            Assert.DoesNotContain(server.Requests, r => !r.StartsWith("GET ", StringComparison.Ordinal));
            return;
        }

        Assert.Contains("[NTLike] Hôte FOG : REFERENCE (n° 5).", lines);
        Assert.Contains(lines, l => l.Contains("Tâche de capture créée (n° 9)", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("ASK|", StringComparison.Ordinal) || l.StartsWith("WARN|", StringComparison.Ordinal));
    }

    /// <summary>Ordinateur connu par une MAC secondaire seulement : sa fiche, ou celle d'un poste qui partage la station d'accueil.</summary>
    [Theory]
    [InlineData("o", "", true)]
    [InlineData("n", "", false)]
    [InlineData(null, "", false)]
    [InlineData(null, " -Force", true)]
    public void Missing_main_address_is_confirmed(string? answer, string force, bool goesOn)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var authority = FogCertificatePinningTests.CreateCa("CN=FOG Server CA");
        using var server = CaptureServer(authority, primary: "00:15:5d:00:00:01");

        var lines = Capture(server, authority, force, answer: answer);

        Assert.Contains("WARN|La MAC principale de l'hôte FOG « REFERENCE » (00:15:5d:00:00:01) n'est pas sur cet ordinateur.", lines);
        Assert.Equal(force.Length == 0, lines.Any(l => l.StartsWith("ASK|", StringComparison.Ordinal)));
        Assert.Equal(goesOn, lines.Any(l => l.Contains("Tâche de capture créée (n° 9)", StringComparison.Ordinal)));
        Assert.Equal(goesOn, server.Requests.Any(r => !r.StartsWith("GET ", StringComparison.Ordinal)));
        Assert.Equal(answer is null && !goesOn, lines.Any(l => l.StartsWith("THROW|", StringComparison.Ordinal) && l.Contains("-Force", StringComparison.Ordinal)));
    }

    /// <summary>FOG met une nouvelle image dans son premier groupe et capture dans le groupe principal : le groupe du preset le devient avant la tâche.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Image_is_captured_in_the_chosen_storage_group(bool known)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var authority = FogCertificatePinningTests.CreateCa("CN=FOG Server CA");
        using var server = CaptureServer(authority);
        if (known)
        {
            server.Routes["GET api/v1/image"] = """{"data":[{"id":7,"name":"Poste NTLike","isEnabled":true,"protected":0}]}""";
        }

        var groups = new SortedDictionary<int, bool> { [1] = true };
        string Rows() => string.Join(',', groups.Select(g => $$"""{"id":{{70 + g.Key}},"imageID":7,"storagegroupID":{{g.Key}},"primary":{{(g.Value ? "true" : "false")}}}"""));
        string? atTask = null;
        var reply = server.Reply!;
        server.Reply = request =>
        {
            var body = server.Requests[^1].Split("\r\n\r\n", 2)[^1];
            switch (request)
            {
                case "POST /fog/api/v1/image" when body.Contains("\"storagegroups\":[3]", StringComparison.Ordinal):
                    groups[3] = false;
                    break;
                case "PUT /fog/api/v1/image/join":
                    Assert.Contains("\"ids\":[7]", body);
                    Assert.Contains("\"storagegroups\":[3]", body);
                    groups[3] = false;
                    return string.Empty;
                case "PUT /fog/api/v1/imageassociation/71" or "PUT /fog/api/v1/imageassociation/73":
                    groups[request[^1] - '0'] = body == """{"primary":1}""";
                    return string.Empty;
                case "GET /fog/api/v1/imageassociation?filter=imageID%3D7":
                    return $$"""{"data":[{{Rows()}}]}""";
                case "POST /fog/api/v1/host/5/task":
                    atTask = Rows();
                    break;
            }

            return reply(request);
        };

        var lines = Capture(server, authority, group: 3);

        Assert.True(lines.Any(l => l.Contains("Tâche de capture créée (n° 9)", StringComparison.Ordinal)), string.Join('\n', lines));
        Assert.Equal("""{"id":71,"imageID":7,"storagegroupID":1,"primary":false},{"id":73,"imageID":7,"storagegroupID":3,"primary":true}""", atTask);
    }

    [Fact]
    public void Capture_stops_if_the_storage_group_is_not_confirmed()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var authority = FogCertificatePinningTests.CreateCa("CN=FOG Server CA");
        using var server = CaptureServer(authority);
        server.Routes["GET api/v1/imageassociation"] = """{"data":[{"id":71,"imageID":7,"storagegroupID":1,"primary":true}]}""";
        server.Routes["PUT api/v1/image/join"] = string.Empty;

        var lines = Capture(server, authority, group: 3);

        Assert.Contains("THROW|FOG ne confirme pas le groupe de stockage n° 3 comme groupe principal de l'image.", lines);
        Assert.DoesNotContain(server.Requests, r => r.Contains("/imageassociation/71 ", StringComparison.Ordinal) || r.Contains("/host/5/task ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Capture_stops_before_sysprep_if_image_or_task_is_not_confirmed(bool ignoredUpdate)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var authority = FogCertificatePinningTests.CreateCa("CN=FOG Server CA");
        using var server = CaptureServer(authority);
        if (ignoredUpdate)
        {
            server.Reply = null;
        }

        server.Routes["POST api/v1/host/5/task"] = """{"tasks":[]}""";
        var lines = TryCapture(server, authority);

        Assert.Contains(lines, line => line.StartsWith("THROW|", StringComparison.Ordinal) && line.Contains(ignoredUpdate ? "association" : "tâche", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(!ignoredUpdate, server.Requests.Any(r => r.StartsWith("POST /fog/api/v1/host/5/task ", StringComparison.Ordinal)));
    }

    /// <summary>Crée la tâche sans sysprep.</summary>
    private IReadOnlyList<string> Capture(FakeFogTlsServer server, X509Certificate2 authority, string arguments = "", string macs = "00:15:5d:aa:bb:cc", string? answer = null, int? group = null) =>
        Run(arguments: "-CreateCaptureTask -SkipSysprep" + arguments, configure: p =>
        {
            p.Deployment.Fog.ServerUrl = server.Url;
            p.Deployment.Fog.CaFingerprint = "sha256:" + FogCertificatePinning.ComputeFingerprint(authority);
            p.Deployment.Fog.StorageGroupId = group;
        }, macs: macs, answer: answer);

    private IReadOnlyList<string> TryCapture(FakeFogTlsServer server, X509Certificate2 authority, string macs = "00:15:5d:aa:bb:cc")
    {
        var lines = Run(arguments: "-CreateCaptureTask", configure: p =>
        {
            p.Deployment.Fog.ServerUrl = server.Url;
            p.Deployment.Fog.CaFingerprint = "sha256:" + FogCertificatePinning.ComputeFingerprint(authority);
        }, macs: macs);

        Assert.DoesNotContain(lines, l => l.StartsWith("RUN|", StringComparison.Ordinal) || l.StartsWith("STOP|", StringComparison.Ordinal)
            || l.Contains("Tâche de capture créée", StringComparison.Ordinal));
        return lines;
    }

    /// <summary>Le kit retient l'hôte que FOG choisit au démarrage PXE, et capture dans le groupe du preset, sur un vrai serveur.</summary>
    [LiveFogFact]
    public async Task Real_server_gets_the_task_on_the_host_that_pxe_finds()
    {
        static string Variable(string name) => Environment.GetEnvironmentVariable("NTLIKE_FOG_" + name)!;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        string Mac(int n) => FogMacAddress.Normalize($"02{suffix}{n:x2}");
        var group = 0;
        void Configure(Preset p)
        {
            var fog = p.Deployment.Fog;
            fog.ServerUrl = Variable("URL");
            fog.ApiToken = SecretValue.FromPlain(Variable("TOKEN"));
            fog.CaFingerprint = Variable("CA_FINGERPRINT");
            fog.ImageName = "nd-kit-" + suffix;
            fog.StorageGroupId = group == 0 ? null : group;
        }

        using var client = await FogApiClient.CreateAsync(FogApiClientOptions.FromPreset(Deploy.Preset(Configure).Deployment.Fog));
        async Task<int> CreateAsync(string fogClass, System.Text.Json.Nodes.JsonObject body) => (await client.SendAsync(HttpMethod.Post, fogClass, body: body))!.Value.GetProperty("id").GetInt32();
        group = await CreateAsync("storagegroup", new() { ["name"] = "nd-kit-" + suffix });
        var node = await CreateAsync("storagenode", new()
        {
            ["name"] = "nd-kit-" + suffix, ["storagegroupID"] = group, ["isMaster"] = "1", ["isEnabled"] = "1", ["ip"] = "127.9." + (group % 250) + ".9", ["path"] = "/images",
            ["ftppath"] = "/images", ["user"] = "nd", ["pass"] = "nd", ["interface"] = "lo", ["maxClients"] = 10,
        });
        var portable = (await client.RegisterHostAsync(new FogHostRegistration { Name = "ndp-" + suffix, Macs = [Mac(1)] })).Id!.Value;
        var other = (await client.RegisterHostAsync(new FogHostRegistration { Name = "nda-" + suffix, Macs = [Mac(2), Mac(3)] })).Id!.Value;
        try
        {
            // Carte intégrée du portable, et station d'accueil inscrite sur l'autre hôte.
            var lines = Run(arguments: "-CreateCaptureTask -SkipSysprep", configure: Configure, macs: Mac(3) + "," + Mac(1), token: Variable("TOKEN"));
            var task = Assert.Single(await client.ListActiveTasksAsync(), t => t.HostId == portable || t.HostId == other);
            Assert.Equal((portable, group, node), (task.HostId, task.StorageGroupId, task.StorageNodeId));
            Assert.DoesNotContain(lines, l => l.StartsWith("ASK|", StringComparison.Ordinal));
            await client.CancelTaskAsync(task.Id!.Value);

            // La station d'accueil seule : FOG trouve l'autre hôte, le kit demande.
            lines = Run(arguments: "-CreateCaptureTask -SkipSysprep", configure: Configure, macs: Mac(3), token: Variable("TOKEN"), answer: "n");
            Assert.Contains(lines, l => l.StartsWith("WARN|La MAC principale de l'hôte FOG « nda-", StringComparison.Ordinal));
            Assert.DoesNotContain(await client.ListActiveTasksAsync(), t => t.HostId == other);
        }
        finally
        {
            await client.DeleteHostAsync(portable);
            await client.DeleteHostAsync(other);
            if (await client.FindImageByNameAsync("nd-kit-" + suffix) is { Id: { } image })
            {
                await client.DeleteImageAsync(image);
            }

            await client.DeleteAsync("storagenode", node);
            await client.DeleteAsync("storagegroup", group);
        }
    }

    private static FakeFogTlsServer CaptureServer(X509Certificate2 authority, X509Certificate2? issuer = null, string name = "localhost", string primary = "00:15:5d:aa:bb:cc")
    {
        // Comme FOG 1.8.1 : la fiche d'un hôte porte sa MAC principale et toutes ses adresses.
        string Host(int image) => $$"""{"id":5,"name":"REFERENCE","description":"","imageID":{{image}},"pending":false,"primac":"{{primary}}","macs":["{{primary}}","00:15:5d:aa:bb:cc"]}""";
        var server = new FakeFogTlsServer(authority, issuer, name);
        server.Routes["GET api/v1/macaddressassociation"] = $$"""{"data":[{"id":1,"hostID":"5","mac":"00:15:5D:AA:BB:CC","pending":"0","primary":{{(primary == "00:15:5d:aa:bb:cc" ? "true" : "false")}},"imageIgnore":false}]}""";
        server.Reply = request => request == "GET /fog/api/v1/host/5" && server.Requests.Any(r => r.StartsWith("PUT /fog/api/v1/host/5 ", StringComparison.Ordinal))
            ? Host(7)
            : null;
        server.Routes["GET api/v1/host/5"] = Host(0);
        server.Routes["GET api/v1/image"] = """{"data":[]}""";
        server.Routes["POST api/v1/image"] = """{"id":7,"name":"Poste NTLike","isEnabled":"1"}""";
        server.Routes["PUT api/v1/host/5"] = string.Empty;
        server.Routes["GET api/v1/task/current"] = """{"data":[]}""";
        server.Routes["POST api/v1/host/5/task"] = """{"tasks":[{"id":9}]}""";
        return server;
    }

    /// <summary>Exécute le script du kit (commandes simulées) ; renvoie les lignes de sortie, avertissements préfixés par « WARN| ».</summary>
    private IReadOnlyList<string> Run(string services = "fog-agent", bool system = false, string arguments = "", string answerFile = "<unattend/>", Action<Preset>? configure = null, string macs = "00:15:5d:aa:bb:cc", string? answer = null, string token = "fog_essai", string resetBase = "")
    {
        var context = Deploy.Global(Deploy.Preset(p =>
        {
            p.Deployment.Fog.Enabled = true;
            p.Deployment.Fog.ServerUrl = "https://fog.example.test/fog";
            p.Deployment.Fog.InstallClient = false;
            configure?.Invoke(p);
        }));
        var steps = DeploymentPlanner.CreateArtifacts(context).ToList();
        var script = steps.OutputFile(@"FOG\CaptureKit\prepare-capture.ps1").Content;
        var body = script.IndexOf(BodyStart, StringComparison.Ordinal);
        Assert.True(body > 0, "Début de l'exécution introuvable dans prepare-capture.ps1.");
        var kit = Directory.CreateDirectory(Path.Combine(_root.FullName, "Kit"));
        File.WriteAllText(Path.Combine(kit.FullName, "prepare-capture.ps1"), script[..body] + Mocks + script[body..], new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        File.WriteAllText(Path.Combine(kit.FullName, "clone-cleanup.ps1"), steps.OutputFile(@"FOG\CaptureKit\clone-cleanup.ps1").Content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        File.WriteAllText(Path.Combine(kit.FullName, "unattend-sysprep.xml"), answerFile);
        File.WriteAllText(Path.Combine(kit.FullName, "fog-image.json"), steps.OutputFile(@"FOG\CaptureKit\fog-image.json").Content);
        if (steps.ActionsOf<CopyAction>().SingleOrDefault(a => a.Destination.EndsWith(@"\CaptureKit\fog-ca.crt", StringComparison.Ordinal)) is not null)
        {
            File.Copy(Path.Combine(_root.FullName, "fog-ca.crt"), Path.Combine(kit.FullName, "fog-ca.crt"));
        }

        var server = context.Preset.Deployment.Fog.ServerUrl!;
        var run = PowerShellRunner.Run(
            (new Uri(server).IsLoopback ? PowerShellRunner.Connect(server) : string.Empty) + $$"""
            try {
                & (Join-Path $env:NTL_TEST_ROOT 'Kit/prepare-capture.ps1') {{arguments}} *>&1 | ForEach-Object {
                    if ($_ -is [System.Management.Automation.WarningRecord]) { 'WARN|' + $_.Message } else { [string]$_ }
                }
            }
            catch { 'THROW|' + $_.Exception.Message }
            """,
            new Dictionary<string, string>
            {
                ["NTL_TEST_ROOT"] = _root.FullName,
                ["NTL_TEST_SERVICES"] = services,
                ["NTL_TEST_MACS"] = macs,
                ["NTL_TEST_ANSWER"] = answer ?? string.Empty,
                ["NTL_TEST_RESETBASE"] = resetBase,
                ["NTL_TEST_SYSTEM"] = system ? "1" : "0",
                ["NTLIKE_FOG_TOKEN"] = token,
                ["NO_PROXY"] = "localhost,127.0.0.1",
                ["no_proxy"] = "localhost,127.0.0.1",
            });
        Assert.True(run.ExitCode == 0, run.StandardError);
        return run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    [GeneratedRegex(@"^\s*\(Join-Path \$env:(SystemRoot|SystemDrive) '([^']+\.xml)'\)\r?$", RegexOptions.Multiline)]
    private static partial Regex LibraryCopy();

    [GeneratedRegex(@"'(%[A-Za-z]+%[^']+)'")]
    private static partial Regex CaptureCopy();
}
