using System.Text.Json;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>
/// Exécute des fonctions de la bibliothèque PowerShell générée avec <c>pwsh</c>. Les fonctions qui touchent au système
/// (profils CIM, verrous, tâche planifiée, winget.exe, module Microsoft.WinGet.Client) sont remplacées par des doublures :
/// aucun programme Windows n'est lancé et seuls des fichiers temporaires sont écrits ou supprimés.
/// </summary>
public class PostSetupLibraryTests
{
    private const string Doubles = """
        $answer = Join-Path $TestRoot 'unattend.xml'
        $script:TestProfiles = @()
        $script:TestMutex = $false
        $script:TestRegistered = $false
        $script:NtlikeFirstLogonMarker = Join-Path $TestRoot 'FirstLogon.done'
        function Get-NtlikeAnswerFiles { return $answer }
        function Get-NtlikeUserProfile { return $script:TestProfiles }
        function Test-NtlikeMutexInUse { param([string]$Name) return $script:TestMutex }
        $script:TestDeferredTask = ${function:Register-NtlikeDeferredTask}
        function Register-NtlikeDeferredTask { $script:TestRegistered = $true }
        function New-TestProfile { param([string]$LocalPath, $LastUseTime) return [pscustomobject]@{ LocalPath = $LocalPath; LastUseTime = $LastUseTime } }
        $now = [DateTime]::UtcNow
        function Get-TestTicks { param([double]$Hours) return $now.AddHours($Hours).Ticks }
        $withCommands = '<unattend><settings pass="oobeSystem"><component><FirstLogonCommands><SynchronousCommand><CommandLine>cmd.exe /c echo ok</CommandLine></SynchronousCommand></FirstLogonCommands></component></settings></unattend>'
        $withFirstLogon = $withCommands.Replace('cmd.exe /c echo ok', 'cmd.exe /d /s /c "powershell.exe -File %SystemRoot%\Setup\NTLike\Scripts\FirstLogon.ps1"')
        $autoLogon = '<unattend><settings pass="oobeSystem"><component><AutoLogon><Enabled>true</Enabled></AutoLogon></component></settings></unattend>'
        $plain = '<unattend><settings pass="specialize"></settings></unattend>'
        $script:Results = [ordered]@{}

        """;

    [Fact]
    public void WingetResult_DoesNotTreatAlreadyInstalledAsSuccessForAPinnedVersion()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            foreach ($code in @(0, -1978335135, -1978334963, -1978335189, -1978334962, 3010, 1641, -1978335224, -1978335230, 5)) {
                $script:Results[[string]$code] = [ordered]@{
                    Free = Get-NtlikeWingetResult -ExitCode $code -SuccessExitCodes @(0, 3010, 1641)
                    Pinned = Get-NtlikeWingetResult -ExitCode $code -SuccessExitCodes @(0, 3010, 1641) -VersionPinned
                }
            }
            """);

        var expected = new Dictionary<string, (string Free, string Pinned)>
        {
            ["0"] = ("Success", "Success"),
            ["-1978335135"] = ("Present", "Unconfirmed"),
            ["-1978334963"] = ("Present", "Unconfirmed"),
            ["-1978335189"] = ("Present", "Unconfirmed"),
            ["-1978334962"] = ("Downgrade", "Unconfirmed"),
            ["3010"] = ("Reboot", "Reboot"),
            ["1641"] = ("Reboot", "Reboot"),
            ["-1978335224"] = ("Transient", "Transient"),
            ["-1978335230"] = ("Deferrable", "Deferrable"),
            ["5"] = ("Failed", "Failed"),
        };
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), result.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        foreach (var (code, (free, pinned)) in expected)
        {
            Assert.Equal(free, result.GetProperty(code).GetProperty("Free").GetString());
            Assert.Equal(pinned, result.GetProperty(code).GetProperty("Pinned").GetString());
        }
    }

    [Fact]
    public void WingetExe_FailsWhenAPinnedVersionIsOnlyReportedAsAlreadyInstalled()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            $script:NtlikeContext = 'System'
            $script:NtlikeWingetUseClientModule = $false
            function Get-NtlikeWingetPath { return (Join-Path $TestRoot 'winget.exe') }
            function Invoke-NtlikeProcess {
                param($FilePath, $ArgumentList, $WorkingDirectory, $SuccessExitCodes, $RetryExitCodes, $TimeoutMinutes, [switch]$NoThrow, [switch]$SensitiveArguments)
                $script:TestArguments = $ArgumentList
                return -1978334963
            }
            $item = @{ Key = '01-x'; Name = 'X'; PackageId = 'Contoso.X'; Version = $null; Arguments = $null; TimeoutMinutes = 5; SuccessExitCodes = @(0) }
            $free = 'ok'
            try { Install-NtlikeWingetPackage -Item $item } catch { $free = $_.Exception.Message }
            $item.Version = '1.2.3'
            $pinned = 'ok'
            try { Install-NtlikeWingetPackage -Item $item } catch { $pinned = $_.Exception.Message }
            $script:Results.Free = $free
            $script:Results.Pinned = $pinned
            $script:Results.Arguments = $script:TestArguments
            """);

        Assert.Equal("ok", result.GetProperty("Free").GetString());
        var pinned = result.GetProperty("Pinned").GetString();
        Assert.Contains("une version de Contoso.X est déjà installée, mais la version 1.2.3 demandée n'est pas confirmée", pinned);
        Assert.Contains("INSTALL_ALREADY_INSTALLED", pinned);
        Assert.EndsWith(" --version \"1.2.3\"", result.GetProperty("Arguments").GetString());
    }

    /// <summary>Commandes du planificateur de tâches : les noms enregistrés vont dans <c>$script:TestRegistered</c>.</summary>
    private const string TaskDoubles = """
        $script:TestRegistered = @()
        function New-ScheduledTaskAction { param($Execute, $Argument) return 'x' }
        function New-ScheduledTaskTrigger { param([switch]$AtStartup, [switch]$AtLogOn, [switch]$Once, $At, $User, $RepetitionInterval, $RepetitionDuration) return [pscustomobject]@{ Delay = '' } }
        function New-ScheduledTaskPrincipal { param($UserId, $LogonType, $RunLevel) return 'x' }
        function New-ScheduledTaskSettingsSet { param([switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries, [switch]$StartWhenAvailable, $MultipleInstances, $ExecutionTimeLimit) return 'x' }
        function Register-ScheduledTask { param($TaskName, $TaskPath, $Action, $Trigger, $Principal, $Settings, [switch]$Force) $script:TestRegistered += $TaskName }

        """;

    /// <summary>La tâche de report s'est supprimée pendant la phase : un élément reporté ensuite l'enregistre de nouveau.</summary>
    [Fact]
    public void DeferredTask_IsRegisteredAgainWhenItIsGone()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary(TaskDoubles + """
            $script:TestTask = $null
            ${function:Register-NtlikeDeferredTask} = $script:TestDeferredTask
            function Get-ScheduledTask { [CmdletBinding()] param($TaskName, $TaskPath) return $script:TestTask }
            $env:SystemRoot = $TestRoot
            function Test-Path { param($LiteralPath, $PathType) return $true }
            Register-NtlikeDeferredTask
            $script:TestTask = 'x'
            Register-NtlikeDeferredTask
            $script:Results.Kept = $script:TestRegistered.Count
            $script:TestTask = $null
            Register-NtlikeDeferredTask
            $script:Results.Again = $script:TestRegistered.Count
            """);

        Assert.Equal(1, result.GetProperty("Kept").GetInt32());
        Assert.Equal(2, result.GetProperty("Again").GetInt32());
    }

    /// <summary>Une tâche terminée avant le premier contrôle du verrou ne doit pas être relancée.</summary>
    [Fact]
    public void FirstLogon_FinishedBetweenPolls_IsNotStartedAgain()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            $script:NtlikeScriptName = 'FirstLogon'
            $script:NtlikeRunMarker = $script:NtlikeFirstLogonMarker
            $script:Starts = 0
            function Start-Sleep { param($Milliseconds) }
            function Write-NtlikeLog { param($Message, $Level) }
            function Start-ScheduledTask {
                [CmdletBinding()] param($TaskName, $TaskPath)
                $script:Starts++
                [System.IO.File]::WriteAllText($script:NtlikeRunMarker, 'done')
            }
            $script:Results.Finished = Start-NtlikeResumeTask
            $script:Results.Starts = $script:Starts
            [System.IO.File]::Delete($script:NtlikeRunMarker)
            function Start-ScheduledTask { [CmdletBinding()] param($TaskName, $TaskPath) throw 'refus' }
            $script:Results.Refused = Start-NtlikeResumeTask
            """);

        Assert.True(result.GetProperty("Finished").GetBoolean());
        Assert.Equal(1, result.GetProperty("Starts").GetInt32());
        Assert.False(result.GetProperty("Refused").GetBoolean());
    }

    /// <summary>Fin de la première session : la tâche de report démarre aussitôt, si elle existe encore.</summary>
    [Fact]
    public void DeferredTask_StartsAtTheEndOfTheFirstSession()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            $script:TestTask = $null
            $script:TestStarted = @()
            $script:TestLog = @()
            function Get-ScheduledTask { [CmdletBinding()] param($TaskName, $TaskPath) return $script:TestTask }
            function Start-ScheduledTask { [CmdletBinding()] param($TaskName, $TaskPath) $script:TestStarted += $TaskPath + $TaskName; if ($script:TestTask -eq 'refus') { throw 'refus' } }
            function Write-NtlikeLog { param([string]$Message, [string]$Level = 'Info') $script:TestLog += $Level + ' ' + $Message }
            Start-NtlikeDeferredTask
            $script:TestTask = 'x'
            Start-NtlikeDeferredTask
            $script:TestTask = 'refus'
            Start-NtlikeDeferredTask
            $script:Results.Started = @($script:TestStarted)
            $script:Results.Log = @($script:TestLog)
            """);

        Assert.Equal([@"\NTLike\PostSetupDeferred", @"\NTLike\PostSetupDeferred"], result.GetProperty("Started").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal([@"Warning Tâche planifiée \NTLike\PostSetupDeferred non démarrée : refus"], result.GetProperty("Log").EnumerateArray().Select(t => t.GetString()));
    }

    /// <summary>
    /// Qui a redémarré l'ordinateur (événement 1074) : Windows, une personne ou le client FOG, et l'étape coupée recommence ;
    /// l'installateur lui-même, un programme inconnu ou personne, et elle ne recommence pas.
    /// </summary>
    [Fact]
    public void OtherRestart_IsRecognizedByTheProgramThatAskedForIt()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            $env:SystemRoot = 'C:\WINDOWS'
            function Write-NtlikeLog { param([string]$Message, [string]$Level = 'Info') }
            function New-TestRequest {
                param([string]$Program, [string]$Comment = '', [string]$Provider = 'User32')
                $values = @($Program, 'PC-01', 'Autre (planifié)', '0x80020010', 'redémarrer', $Comment, 'AUTORITE NT\Système')
                return [pscustomobject]@{ ProviderName = $Provider; Properties = @($values | ForEach-Object { [pscustomobject]@{ Value = $_ } }) }
            }
            function Get-WinEvent {
                [CmdletBinding()] param($FilterHashtable, [switch]$Oldest)
                if (($FilterHashtable.LogName -ne 'System') -or ($FilterHashtable.Id -ne 1074) -or ($FilterHashtable.StartTime -ne $since) -or (-not $Oldest)) { throw 'filtre' }
                if ($script:TestRequests.Count -eq 0) { throw 'Aucun événement' }
                return $script:TestRequests
            }
            $since = [datetime]'2026-12-23T13:23:30'
            $cases = [ordered]@{
                'OOBE' = @(New-TestRequest 'C:\Windows\System32\CloudExperienceHostBroker.exe (ESSAI-FAZSA)')
                'Mise à jour' = @(New-TestRequest 'C:\WINDOWS\servicing\TrustedInstaller.exe (PC-01)')
                'Menu Démarrer' = @(New-TestRequest 'C:\WINDOWS\SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\StartMenuExperienceHost.exe (PC-01)')
                'Écran de connexion' = @(New-TestRequest 'C:\Windows\system32\winlogon.exe PC-01')
                'Fournisseur nommé autrement' = @(New-TestRequest 'C:\Windows\explorer.exe (PC-01)' -Provider 'Microsoft-Windows-User32')
                'Client FOG, nom' = @(New-TestRequest 'C:\Windows\System32\shutdown.exe (PC-01)' 'Contoso needs to rename your computer')
                'Client FOG, domaine' = @(New-TestRequest 'C:\Windows\SysWOW64\shutdown.exe (PC-01)' 'Host joined to Active Directory, restart required')
                'Client FOG, sortie du domaine' = @(New-TestRequest 'C:\Windows\SysWOW64\shutdown.exe (PC-01)' 'Host left active directory, restart needed')
                'Agent FOG' = @(New-TestRequest 'C:\Windows\System32\shutdown.exe (PC-01)' 'FOG: reboot for hostname')
                'Windows, puis NTLike' = @((New-TestRequest 'C:\Windows\explorer.exe (PC-01)'), (New-TestRequest 'C:\Windows\System32\shutdown.exe (PC-01)' 'NTLike: redemarrage pendant la post-installation'))
                'Aucun' = @()
                'Autre fournisseur' = @(New-TestRequest 'C:\Windows\explorer.exe (PC-01)' -Provider 'Contoso')
                'MSI' = @(New-TestRequest 'C:\Windows\system32\msiexec.exe (PC-01)')
                'Commande' = @(New-TestRequest 'C:\Windows\System32\shutdown.exe (PC-01)' 'Installation terminée')
                'Installateur, puis Windows' = @((New-TestRequest 'C:\Windows\system32\msiexec.exe (PC-01)'), (New-TestRequest 'C:\Windows\explorer.exe (PC-01)'))
                'Programme installé' = @(New-TestRequest 'C:\Program Files\Contoso\setup.exe (PC-01)')
                'Dossier temporaire' = @(New-TestRequest 'C:\WINDOWS\Temp\{0A1B}\setup.exe (PC-01)')
                'Dossier temporaire du système' = @(New-TestRequest 'C:\WINDOWS\SystemTemp\is-1.tmp\setup.tmp.exe (PC-01)')
                'Dossier voisin' = @(New-TestRequest 'C:\WINDOWS.old\explorer.exe (PC-01)')
                'Sans programme' = @(New-TestRequest '')
            }
            foreach ($case in $cases.GetEnumerator()) {
                $script:TestRequests = @($case.Value)
                $script:Results[$case.Key] = Test-NtlikeOtherRestart -Since $since
            }
            """);

        var other = result.EnumerateObject().Where(p => p.Value.GetBoolean()).Select(p => p.Name);
        Assert.Equal(
            [
                "OOBE", "Mise à jour", "Menu Démarrer", "Écran de connexion", "Fournisseur nommé autrement", "Client FOG, nom", "Client FOG, domaine",
                "Client FOG, sortie du domaine", "Agent FOG", "Windows, puis NTLike",
            ],
            other);
        Assert.Equal(20, result.EnumerateObject().Count());
    }

    /// <summary>
    /// Coupure de courant (événement 41) : reconnue aussi quand Windows la date avant l'étape, parce que l'horloge n'est remise à
    /// l'heure qu'après (pile vide, machine virtuelle dont l'hôte est dans un autre fuseau). Une coupure plus ancienne ne compte pas.
    /// </summary>
    [Fact]
    public void PowerCut_IsRecognizedWhateverTheClockSaysAtStartup()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            function New-TestEvent { param([int]$Id, [long]$Record, [string]$Time) return [pscustomobject]@{ Id = $Id; RecordId = $Record; TimeCreated = [datetime]$Time } }
            function Get-WinEvent {
                [CmdletBinding()] param($FilterHashtable, $MaxEvents)
                $provider = @{ 41 = 'Microsoft-Windows-Kernel-Power'; 12 = 'Microsoft-Windows-Kernel-General' }[[int]$FilterHashtable.Id]
                if (($FilterHashtable.LogName -ne 'System') -or ($FilterHashtable.ProviderName -ne $provider) -or ($MaxEvents -ne 1)) { throw 'filtre' }
                $found = @($script:TestEvents | Where-Object { $_.Id -eq $FilterHashtable.Id } | Sort-Object -Property RecordId -Descending)
                if ($FilterHashtable.ContainsKey('StartTime')) { $found = @($found | Where-Object { $_.TimeCreated -ge $FilterHashtable.StartTime }) }
                if ($found.Count -eq 0) { throw 'Aucun événement' }
                return $found[0]
            }
            $since = [datetime]'2026-12-23T13:23:30'
            $cases = [ordered]@{
                'Coupure' = @((New-TestEvent 12 100 '2026-12-23T13:25:00'), (New-TestEvent 41 103 '2026-12-23T13:25:02'))
                'Coupure, horloge en retard d''une heure' = @((New-TestEvent 12 100 '2026-12-23T12:25:00'), (New-TestEvent 41 103 '2026-12-23T12:25:02'))
                'Coupure, pile vide' = @((New-TestEvent 12 100 '2020-01-01T00:00:04'), (New-TestEvent 41 103 '2020-01-01T00:00:06'))
                'Coupure notée avant le démarrage' = @((New-TestEvent 41 99 '2026-12-23T12:24:59'), (New-TestEvent 12 100 '2026-12-23T12:25:00'))
                'Coupure, puis redémarrage de Windows' = @((New-TestEvent 12 100 '2026-12-23T13:25:00'), (New-TestEvent 41 103 '2026-12-23T13:25:02'), (New-TestEvent 12 200 '2026-12-23T13:26:30'))
                'Coupure ancienne' = @((New-TestEvent 12 9 '2026-12-23T09:00:00'), (New-TestEvent 41 10 '2026-12-23T09:00:02'), (New-TestEvent 12 100 '2026-12-23T13:25:00'))
                'Coupure ancienne, horloge en retard' = @((New-TestEvent 12 9 '2026-12-23T13:00:00'), (New-TestEvent 41 10 '2026-12-23T13:00:02'), (New-TestEvent 12 100 '2026-12-23T12:25:00'))
                'Coupure ancienne, démarrages effacés' = @(New-TestEvent 41 10 '2026-12-23T12:25:00')
                'Redémarrage normal' = @(New-TestEvent 12 100 '2026-12-23T13:25:00')
                'Aucun événement' = @()
            }
            foreach ($case in $cases.GetEnumerator()) {
                $script:TestEvents = @($case.Value)
                $script:Results[$case.Key] = Test-NtlikePowerLost -Since $since
            }
            """);

        var cut = result.EnumerateObject().Where(p => p.Value.GetBoolean()).Select(p => p.Name);
        Assert.Equal(
            [
                "Coupure", "Coupure, horloge en retard d'une heure", "Coupure, pile vide", "Coupure notée avant le démarrage",
                "Coupure, puis redémarrage de Windows",
            ],
            cut);
        Assert.Equal(10, result.EnumerateObject().Count());
    }

    /// <summary>
    /// L'horloge est souvent remise à l'heure à l'arrivée du réseau (poste réglé sur un autre fuseau) : le réseau et la phase système sont
    /// attendus le temps prévu, ni moins ni plus.
    /// </summary>
    [Fact]
    public void Waits_LastAsLongWhenTheClockIsCorrected()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            $script:NtlikeScriptName = 'FirstLogon'
            $script:TestClock = [DateTime]::Now
            function Get-Date { param([string]$Format) if ($Format) { return $script:TestClock.ToString($Format) } return $script:TestClock }
            function Start-Sleep {
                param([int]$Seconds)
                $script:TestWaited += $Seconds
                $script:TestClock = $script:TestClock.AddSeconds($Seconds)
                if ($script:TestWaited -eq 30) { $script:TestClock = $script:TestClock.AddHours($script:TestJump) }
                if ($script:TestWaited -ge 3600) { throw 'attente sans fin' }
            }
            function Test-NtlikeMutexInUse { param([string]$Name) return ($script:TestWaited -lt $script:TestEnd) }
            function Test-NtlikeNetwork { param([string[]]$HostName) return ($script:TestWaited -ge $script:TestEnd) }
            function Write-NtlikeLog { param($Message, $Level) $script:TestLast = $Message }
            function Measure-TestWait {
                param([int]$End, [int]$Jump, [scriptblock]$Wait = { Wait-NtlikePostSetup -TimeoutMinutes 2 })
                $script:TestWaited = 0
                $script:TestEnd = $End
                $script:TestJump = $Jump
                $script:NtlikeNetworkMissing = $false
                try { $null = & $Wait } catch { return $_.Exception.Message }
                return '{0} s : {1}' -f $script:TestWaited, $script:TestLast
            }
            foreach ($jump in @(0, 7, -7)) {
                $script:Results["Finie, $jump h"] = Measure-TestWait -End 90 -Jump $jump
                $script:Results["Trop longue, $jump h"] = Measure-TestWait -End 9999 -Jump $jump
            }
            foreach ($jump in @(0, 7, -7)) {
                $script:Results["Réseau tardif, $jump h"] = Measure-TestWait -End 60 -Jump $jump -Wait { Wait-NtlikeNetwork -TimeoutSeconds 180 }
                $script:Results["Sans réseau, $jump h"] = Measure-TestWait -End 9999 -Jump $jump -Wait { Wait-NtlikeNetwork -TimeoutSeconds 180 }
            }
            """);

        const string Finished = "90 s : La phase SetupComplete est terminée.";
        const string TooLong = "120 s : La phase SetupComplete n'est toujours pas terminée après 2 min : la suite commence.";
        const string Late = "60 s : Réseau disponible.";
        const string Missing = "180 s : Réseau indisponible après 180 s.";
        Assert.Equal(
            [
                ("Finie, 0 h", Finished), ("Trop longue, 0 h", TooLong), ("Finie, 7 h", Finished), ("Trop longue, 7 h", TooLong), ("Finie, -7 h", Finished), ("Trop longue, -7 h", TooLong),
                ("Réseau tardif, 0 h", Late), ("Sans réseau, 0 h", Missing), ("Réseau tardif, 7 h", Late), ("Sans réseau, 7 h", Missing), ("Réseau tardif, -7 h", Late), ("Sans réseau, -7 h", Missing),
            ],
            result.EnumerateObject().Select(p => (p.Name, p.Value.GetString()!)));
    }

    /// <summary>
    /// Redémarrage demandé : il est encore à venir tant que la clé volatile existe, même si l'horloge est corrigée entre-temps. Elle
    /// disparaît quand il a lieu : la phase reprend, quelles que soient l'heure affichée et la durée de fonctionnement. Un redémarrage
    /// annulé n'est plus attendu après deux minutes.
    /// </summary>
    [Fact]
    public void Restart_IsAwaitedUntilWindowsRestartsWhateverTheClockSays()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            $saved = [DateTime]'2026-01-01T12:00:00'
            function Get-Date { return $script:TestNow }
            function Get-NtlikeUptime { return $script:TestUptime }
            function Test-NtlikeRestartMark { param([switch]$Progress) return ($Progress -and $script:TestMark) }
            $command = Get-Command Test-NtlikeRestarting
            $dated = if ($command.Parameters.ContainsKey('Saved')) { @{ Saved = $saved } } else { @{} }
            foreach ($case in @(
                    @('Avant', 20, 3615, $true), @('Avant, sept heures d''avance', 25220, 3615, $true), @('Avant, sept heures de retard', -25180, 3615, $true),
                    @('Après', 60, 55, $false), @('Après, une heure de retard', -3540, 55, $false), @('Après, ordinateur lent', 20, 3615, $false),
                    @('Annulé', 200, 3795, $true))) {
                $script:TestNow = $saved.AddSeconds($case[1])
                $script:TestUptime = 1000 * $case[2]
                $script:TestMark = $case[3]
                $script:Results[$case[0]] = Test-NtlikeRestarting -Progress ([pscustomobject]@{ Restarting = $true; Uptime = 3595000 }) @dated
            }
            """);

        Assert.Equal(
            [
                ("Avant", true), ("Avant, sept heures d'avance", true), ("Avant, sept heures de retard", true),
                ("Après", false), ("Après, une heure de retard", false), ("Après, ordinateur lent", false),
                ("Annulé", false),
            ],
            result.EnumerateObject().Select(p => (p.Name, p.Value.GetBoolean())));
    }

    /// <summary>Le redémarrage final est attendu de même : la date de son témoin ne dit rien.</summary>
    [Fact]
    public void FinalRestart_IsAwaitedUntilWindowsRestartsWhateverTheClockSays()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            $saved = [DateTime]::Now
            $path = Get-NtlikeFinalRestartPath
            $null = New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force
            [System.IO.File]::WriteAllText($path, 'x')
            function Get-Date { return $script:TestNow }
            function Get-NtlikeUptime { return $script:TestUptime }
            function Get-NtlikeFinalRestartUptime { return $script:TestSince }
            foreach ($case in @(
                    @('Avant', 20, 3615, 3595000), @('Avant, sept heures d''avance', 25220, 3615, 3595000), @('Avant, sept heures de retard', -25180, 3615, 3595000),
                    @('Après, moins de deux minutes', 60, 55, $null), @('Annulé', 200, 3795, 3595000))) {
                $script:TestNow = $saved.AddSeconds($case[1])
                $script:TestUptime = 1000 * $case[2]
                $script:TestSince = $case[3]
                $script:Results[$case[0]] = Test-NtlikeFinalRestartPending
            }
            """);

        Assert.Equal(
            [("Avant", true), ("Avant, sept heures d'avance", true), ("Avant, sept heures de retard", true), ("Après, moins de deux minutes", false), ("Annulé", false)],
            result.EnumerateObject().Select(p => (p.Name, p.Value.GetBoolean())));
    }

    /// <summary>
    /// Reprise de la première session : une tâche élevée pour un administrateur ; pour un utilisateur standard, une valeur
    /// <c>Run</c>, que Windows garde d'un redémarrage à l'autre, et non <c>RunOnce</c> (KB 2021405).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstLogonResume_SurvivesSeveralRestarts(bool elevated)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary(TaskDoubles + $$"""
            $env:SystemRoot = $TestRoot
            $script:NtlikeContext = 'FirstLogon'
            $script:NtlikeScriptName = 'FirstLogon'
            function Test-NtlikeElevated { return ${{(elevated ? "true" : "false")}} }
            function Get-NtlikeCurrentUser { return 'PC\Visiteur' }
            function Test-Path { param($LiteralPath, $PathType) return $true }
            function New-ItemProperty { param($LiteralPath, $Name, $Value, $PropertyType, [switch]$Force) $script:Results.Key = $LiteralPath; $script:Results.Value = $Value }
            function Remove-ItemProperty { [CmdletBinding()] param($LiteralPath, $Name) $script:Results.Removed = $LiteralPath }
            function Unregister-ScheduledTask { [CmdletBinding()] param($TaskName, $TaskPath, [switch]$Confirm) $script:Results.Removed = $TaskPath + $TaskName }
            Register-NtlikeResume
            Unregister-NtlikeResume
            $script:Results.Tasks = @($script:TestRegistered)
            """);

        if (elevated)
        {
            Assert.Equal(["FirstLogonResume"], result.GetProperty("Tasks").EnumerateArray().Select(t => t.GetString()));
            Assert.Equal(@"\NTLike\FirstLogonResume", result.GetProperty("Removed").GetString());
            Assert.False(result.TryGetProperty("Key", out _));
            return;
        }

        Assert.Equal(0, result.GetProperty("Tasks").GetArrayLength());
        Assert.Equal(@"HKCU:\Software\Microsoft\Windows\CurrentVersion\Run", result.GetProperty("Key").GetString());
        Assert.Equal(result.GetProperty("Key").GetString(), result.GetProperty("Removed").GetString());
        Assert.EndsWith("FirstLogon.ps1\" -Resume", result.GetProperty("Value").GetString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Clé Winlogon simulée dans <c>$script:TestLogon</c>. <c>New-Test</c> prépare un poste où l'administrateur Testeur vient
    /// d'ouvrir sa session ; <c>Add-Result</c> note les valeurs obtenues.
    /// </summary>
    private const string LogonDoubles = """
        function Get-NtlikeLogonValue { param([string]$Name) if ($script:TestLogon.ContainsKey($Name)) { return [string]$script:TestLogon[$Name] } return $null }
        function Set-NtlikeLogonValue { param([string]$Name, $Value) if ($null -eq $Value) { $script:TestLogon.Remove($Name) } else { $script:TestLogon[$Name] = $Value } }
        function Test-NtlikeElevated { return $script:TestElevated }
        function Get-NtlikeCurrentUser { return $script:TestUser }
        function Get-NtlikeConsoleUser { return $script:TestConsole }
        function Get-NtlikeRegistryValue { param([string]$Key, $Name, [int]$View = 64) return @{ Exists = $true; Data = 'COMPTA-01' } }
        $env:COMPUTERNAME = 'WIN-7Q2KD81LP0A'
        $firstLogon = Join-Path $NtlikeRoot 'Scripts/FirstLogon.ps1'
        $null = New-Item -ItemType File -Path $firstLogon -Force
        function New-Test {
            param([string]$Context = 'FirstLogon', $Count = 1, $Chosen = 0)
            $script:NtlikeContext = $Context
            $script:NtlikeAutoLogonCount = $Chosen
            $script:NtlikeAutoLogonUser = $null
            if ($Chosen) { $script:NtlikeAutoLogonUser = 'testeur' }
            $script:TestElevated = $true
            $script:TestUser = 'PC\Testeur'
            $script:TestConsole = 'PC\Testeur'
            $script:TestLogon = @{ AutoAdminLogon = '1'; DefaultUserName = 'Testeur'; DefaultPassword = 'secret' }
            if ($null -ne $Count) { $script:TestLogon.AutoLogonCount = [int]$Count }
        }
        function Add-Result {
            param([string]$Name)
            $script:Results[$Name] = '{0} {1} {2} {3}' -f (Get-NtlikeLogonValue 'AutoAdminLogon'), (Get-NtlikeLogonValue 'AutoLogonCount'), (Get-NtlikeLogonValue 'NTLikeAutoLogonCount'), (Get-NtlikeLogonValue 'DefaultPassword')
        }

        """;

    /// <summary>Ouverture automatique gardée, puis rendue : actif, nombre, nombre mis de côté, mot de passe.</summary>
    [Fact]
    public void AutoLogon_IsKeptThenGivenBack()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary(LogonDoubles + """
            New-Test -Count 1; Protect-NtlikeAutoLogon; Add-Result 'gardée'
            Protect-NtlikeAutoLogon -BeforeRestart; Add-Result 'redémarrage'
            Unprotect-NtlikeAutoLogon; Add-Result 'rendue'
            Unprotect-NtlikeAutoLogon; Add-Result 'rendue deux fois'
            New-Test -Count 0; Protect-NtlikeAutoLogon; Add-Result 'dernière'
            Unprotect-NtlikeAutoLogon; Add-Result 'dernière rendue'
            New-Test -Count 7 -Chosen 2; Protect-NtlikeAutoLogon; Add-Result 'nombre du preset'
            New-Test; $script:TestUser = 'PC\Technicien'; Protect-NtlikeAutoLogon; Add-Result 'autre utilisateur'
            New-Test; $script:TestElevated = $false; Protect-NtlikeAutoLogon; Add-Result 'sans élévation'
            New-Test -Count $null; Protect-NtlikeAutoLogon; Add-Result 'sans fin'
            New-Test -Count 0; Protect-NtlikeAutoLogon
            $script:TestLogon.DefaultUserName = 'Kiosque'; Unprotect-NtlikeAutoLogon; Add-Result 'autre compte choisi'
            New-Test -Count 0; Protect-NtlikeAutoLogon
            $script:TestLogon.Remove('AutoLogonCount'); Unprotect-NtlikeAutoLogon; Add-Result 'sans fin choisie'

            New-Test -Context 'System'; Protect-NtlikeAutoLogon; Add-Result 'système'
            Protect-NtlikeAutoLogon -BeforeRestart; Add-Result 'système, redémarrage'
            New-Test -Context 'System'; $script:TestConsole = $null; Protect-NtlikeAutoLogon -BeforeRestart; Add-Result 'système, personne'
            New-Test -Context 'System' -Chosen 1; $script:TestConsole = $null; Protect-NtlikeAutoLogon; Add-Result 'système, preset'
            New-Test -Context 'System' -Chosen 1; $script:TestLogon.DefaultUserName = 'defaultuser0'; Protect-NtlikeAutoLogon -BeforeRestart; Add-Result 'OOBE'
            [System.IO.File]::WriteAllText($script:NtlikeFirstLogonMarker, 'x')
            New-Test -Context 'System' -Chosen 1; Protect-NtlikeAutoLogon; Add-Result 'phase terminée'
            Remove-Item -LiteralPath $script:NtlikeFirstLogonMarker, $firstLogon
            New-Test -Context 'System' -Chosen 1; Protect-NtlikeAutoLogon -BeforeRestart; Add-Result 'sans première session'
            """);

        var expected = new Dictionary<string, string>
        {
            ["gardée"] = "1 4 1 secret",
            ["redémarrage"] = "1 4 1 secret",
            ["rendue"] = "1 1  secret",
            ["rendue deux fois"] = "1 1  secret",
            ["dernière"] = "1 3 0 secret",
            ["dernière rendue"] = "0 0  ",
            ["nombre du preset"] = "1 4 1 secret",
            ["autre utilisateur"] = "1 1  secret",
            ["sans élévation"] = "1 1  secret",
            ["sans fin"] = "1   secret",
            ["autre compte choisi"] = "1 0  secret",
            ["sans fin choisie"] = "1   secret",
            ["système"] = "1 1  secret",
            ["système, redémarrage"] = "1 2  secret",
            ["système, personne"] = "1 1  secret",
            ["système, preset"] = "1 3 0 secret",
            ["OOBE"] = "1 1  secret",
            ["phase terminée"] = "1 1  secret",
            ["sans première session"] = "1 1  secret",
        };
        Assert.Equal(expected, result.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!));
    }

    /// <summary>Avant un redémarrage, le nom que le poste va prendre remplace l'ancien dans l'ouverture automatique d'un compte local.</summary>
    [Theory]
    [InlineData(null, "COMPTA-01")]
    [InlineData("WIN-7Q2KD81LP0A", "COMPTA-01")]
    [InlineData("CORP", "CORP")]
    public void Restart_OpensTheSessionUnderTheNewComputerName(string? domain, string expected)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary(LogonDoubles + $$"""
            function Invoke-NtlikeProcess {
                param($FilePath, $ArgumentList, $WorkingDirectory, $SuccessExitCodes, $RetryExitCodes, $TimeoutMinutes, [switch]$NoThrow, [switch]$SensitiveArguments)
                $script:Results.Domain = $script:TestLogon.DefaultDomainName
                $script:Results.Arguments = $ArgumentList
                return 0
            }
            $env:SystemRoot = $TestRoot
            New-Test
            {{(domain is null ? string.Empty : $"$script:TestLogon.DefaultDomainName = '{domain}'")}}
            Invoke-NtlikeShutdown -Comment 'NTLike'
            """);

        Assert.Equal(expected, result.GetProperty("Domain").GetString());
        Assert.StartsWith("/r /t 30 ", result.GetProperty("Arguments").GetString(), StringComparison.Ordinal);
    }

    /// <summary>Lecture et écriture réelles des valeurs d'ouverture de session, dans une clé de l'utilisateur.</summary>
    [Fact]
    public void LogonValues_AreReadAndWrittenInTheRegistry()
    {
        if (!OperatingSystem.IsWindows() || !ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var key = @"Software\NTLikeTests\" + Guid.NewGuid().ToString("N");
        var result = RunLibrary($$"""
            $script:NtlikeWinlogonKey = 'HKCU\{{key}}'
            $null = New-Item -Path 'HKCU:\{{key}}' -Force
            try {
                Set-NtlikeLogonValue -Name 'AutoLogonCount' -Value 3
                Set-NtlikeLogonValue -Name 'AutoAdminLogon' -Value '1'
                $script:Results.Count = Get-NtlikeLogonValue -Name 'AutoLogonCount'
                $script:Results.Auto = Get-NtlikeLogonValue -Name 'AutoAdminLogon'
                $item = Get-Item -LiteralPath 'HKCU:\{{key}}'
                $script:Results.Kinds = @([string]$item.GetValueKind('AutoLogonCount'), [string]$item.GetValueKind('AutoAdminLogon'))
                Set-NtlikeLogonValue -Name 'AutoLogonCount' -Value $null
                Set-NtlikeLogonValue -Name 'AutoLogonCount' -Value $null
                $script:Results.Gone = $null -eq (Get-NtlikeLogonValue -Name 'AutoLogonCount')
            }
            finally {
                Remove-Item -LiteralPath 'HKCU:\{{key}}' -Recurse -Force
            }
            """);

        Assert.Equal(("3", "1", true), (result.GetProperty("Count").GetString(), result.GetProperty("Auto").GetString(), result.GetProperty("Gone").GetBoolean()));
        Assert.Equal(["DWord", "String"], result.GetProperty("Kinds").EnumerateArray().Select(k => k.GetString()));
    }

    /// <summary>Un programme écrit dans la page de codes de la console, en UTF-8 ou en UTF-16 : le journal reste lisible.</summary>
    [Fact]
    public void ProcessOutput_IsReadableWhateverItsEncoding()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            function Get-NtlikeConsoleEncoding { return [System.Text.Encoding]::GetEncoding(850) }
            $text = "Accès refusé à l'élément.`r`n`r`n10 %`rTerminé."
            $encodings = [ordered]@{
                Oem = [System.Text.Encoding]::GetEncoding(850)
                Utf8 = New-Object System.Text.UTF8Encoding($false)
                Utf8Mark = New-Object System.Text.UTF8Encoding($true)
                Utf16 = New-Object System.Text.UnicodeEncoding($false, $false)
                Utf16Mark = New-Object System.Text.UnicodeEncoding($false, $true)
            }
            $path = Join-Path $TestRoot 'sortie.txt'
            foreach ($name in $encodings.Keys) {
                [System.IO.File]::WriteAllText($path, $text, $encodings[$name])
                $script:Results[$name] = (Read-NtlikeOutputTail -Path $path)
                # Au-delà de 64 Kio, la lecture commence n'importe où.
                [System.IO.File]::WriteAllText($path, ('é' * 70001) + "`r`n" + $text, $encodings[$name])
                $script:Results[$name + 'Long'] = (Read-NtlikeOutputTail -Path $path).TrimStart('é')
            }
            $script:Lines = @()
            function Write-NtlikeLog { param($Message, $Level) $script:Lines += $Message }
            [System.IO.File]::WriteAllText($path, $text, $encodings.Oem)
            Write-NtlikeProcessOutput -Path $path -Label 'Sortie'
            [System.IO.File]::WriteAllText($path, " `r`n")
            Write-NtlikeProcessOutput -Path $path -Label 'Vide'
            $script:Results.Log = $script:Lines
            """);

        const string Text = "Accès refusé à l'élément.\r\n\r\n10 %\rTerminé.";
        foreach (var name in new[] { "Oem", "Utf8", "Utf8Mark", "Utf16", "Utf16Mark" })
        {
            Assert.Equal(Text, result.GetProperty(name).GetString());
            Assert.Equal("\r\n" + Text, result.GetProperty(name + "Long").GetString());
        }

        Assert.Equal(
            ["Sortie (fin) :", "    | Accès refusé à l'élément.", "    | Terminé."],
            result.GetProperty("Log").EnumerateArray().Select(l => l.GetString()!));
    }

    /// <summary>Sans réseau, seule la première attente dure le délai demandé, y compris après un redémarrage.</summary>
    [Fact]
    public void NetworkWait_IsShortAfterAWaitThatRanOut()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            $script:TestClock = [DateTime]'2026-01-01'
            $script:TestNetwork = $false
            function Get-Date { param([string]$Format) if ($Format) { return $script:TestClock.ToString($Format) } return $script:TestClock }
            function Start-Sleep { param([int]$Seconds) $script:TestClock = $script:TestClock.AddSeconds($Seconds) }
            function Test-NtlikeNetwork { param([string[]]$HostName) return $script:TestNetwork }
            function Measure-TestWait {
                param([int]$TimeoutSeconds)
                $from = $script:TestClock
                $null = Wait-NtlikeNetwork -TimeoutSeconds $TimeoutSeconds
                return [int]($script:TestClock - $from).TotalSeconds
            }
            $script:NtlikeScriptName = 'PostSetup'
            $script:Results.None = Measure-TestWait 0
            $script:Results.First = Measure-TestWait 180
            $script:Results.Second = Measure-TestWait 300
            $script:Results.Shorter = Measure-TestWait 30
            Save-NtlikeProgress
            $script:NtlikeNetworkMissing = $false
            $null = Restore-NtlikeProgress -Resume
            $script:Results.Resumed = Measure-TestWait 180
            $script:TestNetwork = $true
            $script:Results.Available = Wait-NtlikeNetwork -TimeoutSeconds 180
            """);

        Assert.Equal(
            [0, 180, 90, 30, 90],
            new[] { "None", "First", "Second", "Shorter", "Resumed" }.Select(n => result.GetProperty(n).GetInt32()));
        Assert.True(result.GetProperty("Available").GetBoolean());
    }

    /// <summary>Une stratégie qui impose un réglage d'alimentation n'empêche pas les autres ; une vraie panne est signalée à la fin.</summary>
    [Theory]
    [InlineData("powercfg refuse", "", "", "", "powercfg refuse ; powercfg refuse")]
    [InlineData("powercfg refuse", "", "ACSettingIndex", "Délai imposé par une stratégie : 600 s (monitor-timeout-ac 10).|Délai imposé par une stratégie : 600 s (standby-timeout-ac 0).", "")]
    [InlineData("powercfg refuse", "autre", "", "Mode d'alimentation imposé par une stratégie : autre|Délai inchangé, le mode est imposé par une stratégie : monitor-timeout-ac 10|Délai inchangé, le mode est imposé par une stratégie : standby-timeout-ac 0", "")]
    [InlineData("", "choisi", "", "", "")]
    public void PowerHook_GoesOnWhenAPolicyImposesASetting(string refusal, string imposedScheme, string imposedValue, string warnings, string failure)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var hook = Core.Catalog.EmbeddedTemplates.ReadText("Additions/Hooks/Power.ps1");
        var result = RunLibrary($$"""
            $env:SystemRoot = $TestRoot
            $script:TestCalls = @()
            $script:TestWarnings = @()
            function Write-NtlikeLog { param($Message, $Level) if ($Level -eq 'Warning') { $script:TestWarnings += $Message } }
            function Invoke-NtlikeProcess {
                param($FilePath, $ArgumentList, $SuccessExitCodes, $TimeoutMinutes)
                $script:TestCalls += $ArgumentList
                if (('{{refusal}}') -and ($ArgumentList -like '/change *-ac *')) { throw '{{refusal}}' }
                return 0
            }
            function Get-ItemProperty {
                param($LiteralPath, $ErrorAction)
                if ($LiteralPath -like '*PowerSettings') { if ('{{imposedScheme}}') { return [pscustomobject]@{ ActivePowerScheme = '{{imposedScheme}}' } } }
                elseif ('{{imposedValue}}') { return [pscustomobject]@{ {{(imposedValue.Length > 0 ? imposedValue : "Rien")}} = 600 } }
            }
            $ntlPower = [pscustomobject]@{ File = $null; Scheme = 'choisi'; Copy = 'copie'; Changes = @('monitor-timeout-ac 10', 'standby-timeout-ac 0', 'standby-timeout-dc 15'); Hibernate = 'off' }
            $script:Results.Failure = ''
            try { & { {{hook}} } } catch { $script:Results.Failure = $_.Exception.Message }
            $script:Results.Calls = $script:TestCalls -join '|'
            $script:Results.Warnings = $script:TestWarnings -join '|'
            """);

        var active = imposedScheme == "autre" ? string.Empty : "/setactive choisi|";
        Assert.Equal(active + "/change monitor-timeout-ac 10|/change standby-timeout-ac 0|/change standby-timeout-dc 15|/hibernate off", result.GetProperty("Calls").GetString());
        Assert.Equal(warnings, result.GetProperty("Warnings").GetString());
        Assert.Equal(failure, result.GetProperty("Failure").GetString());
    }

    /// <summary>Beaucoup de manifestes ne précisent pas la portée : nouvelle tentative sans elle, sauf portée choisie dans les arguments.</summary>
    [Theory]
    [InlineData("System", null, -1978335216, "machine|", true)]
    [InlineData("User", null, -1978335216, "user|", true)]
    [InlineData("System", "--scope user", 0, "user", true)]
    [InlineData("System", "--scope=user", -1978335216, "user", false)]
    [InlineData("System", "--custom /scopeless", 0, "machine", true)]
    public void WingetExe_RetriesWithoutTheScopeThatTheManifestDoesNotDeclare(string context, string? arguments, int scopedCode, string scopes, bool installed)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary($$"""
            $script:NtlikeContext = '{{context}}'
            $script:NtlikeWingetUseClientModule = $false
            $script:TestScopes = @()
            function Get-NtlikeWingetPath { return (Join-Path $TestRoot 'winget.exe') }
            function Invoke-NtlikeProcess {
                param($FilePath, $ArgumentList, $WorkingDirectory, $SuccessExitCodes, $RetryExitCodes, $TimeoutMinutes, [switch]$NoThrow, [switch]$SensitiveArguments)
                $found = @([regex]::Matches($ArgumentList, '--scope[ =](\w+)') | ForEach-Object { $_.Groups[1].Value })
                $script:TestScopes += ($found -join '+')
                if ($found.Count -gt 0) { return {{scopedCode}} }
                return 0
            }
            $item = @{ Key = '01-x'; Name = 'X'; PackageId = 'Contoso.X'; Version = $null; Arguments = {{(arguments is null ? "$null" : "'" + arguments + "'")}}; TimeoutMinutes = 5; SuccessExitCodes = @(0) }
            $script:Results.Installed = $true
            try { Install-NtlikeWingetPackage -Item $item } catch { $script:Results.Installed = $false }
            $script:Results.Scopes = $script:TestScopes -join '|'
            """);

        Assert.Equal(scopes, result.GetProperty("Scopes").GetString());
        Assert.Equal(installed, result.GetProperty("Installed").GetBoolean());
    }

    [Fact]
    public void WingetModule_PassesAgreementSwitchesOnlyWhenTheModuleHasThem()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            $script:NtlikeContext = 'System'
            function Get-Module { return 'Microsoft.WinGet.Client' }
            function Import-Module { }
            function New-TestResult {
                $value = New-Object psobject
                Add-Member -InputObject $value -MemberType ScriptMethod -Name Succeeded -Value { $true }
                Add-Member -InputObject $value -MemberType NoteProperty -Name RebootRequired -Value $false
                return $value
            }

            function Install-WinGetPackage {
                [CmdletBinding()]
                param([string]$Id, [string]$MatchOption, [string]$Source, [string]$Scope, [string]$Mode, [switch]$Force, [string]$Version, [switch]$AcceptPackageAgreements, [switch]$AcceptSourceAgreements)
                $script:TestBound = @($PSBoundParameters.Keys)
                return (New-TestResult)
            }

            $item = @{ Key = '01-x'; Name = 'X'; PackageId = 'Contoso.X'; Version = $null; Arguments = $null; TimeoutMinutes = 5; SuccessExitCodes = @(0) }
            $script:Results.Recent = [ordered]@{ Installed = (Install-NtlikeWingetModulePackage -Item $item); Bound = $script:TestBound }

            function Install-WinGetPackage {
                [CmdletBinding()]
                param([string]$Id, [string]$MatchOption, [string]$Source, [string]$Scope, [string]$Mode, [switch]$Force, [string]$Version)
                $script:TestBound = @($PSBoundParameters.Keys)
                return (New-TestResult)
            }

            $item.Version = '1.2.3'
            $script:Results.Older = [ordered]@{ Installed = (Install-NtlikeWingetModulePackage -Item $item); Bound = $script:TestBound }
            """);

        static string[] Bound(JsonElement call) => call.GetProperty("Bound").EnumerateArray().Select(e => e.GetString()!).Order(StringComparer.Ordinal).ToArray();
        var recent = result.GetProperty("Recent");
        Assert.True(recent.GetProperty("Installed").GetBoolean());
        Assert.Equal(["AcceptPackageAgreements", "AcceptSourceAgreements", "Force", "Id", "MatchOption", "Mode", "Scope", "Source"], Bound(recent));
        var older = result.GetProperty("Older");
        Assert.True(older.GetProperty("Installed").GetBoolean());
        Assert.Equal(["Force", "Id", "MatchOption", "Mode", "Scope", "Source", "Version"], Bound(older));
    }

    [Fact]
    public void Process_SensitiveArgumentsAreNeverLoggedOutsideASensitiveStep()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            class TestProcess {
                [int]$Handle = 1
                [int]$ExitCode = 5
                [bool]$HasExited = $true
                [bool] WaitForExit([int]$Milliseconds) { return $true }
                [void] WaitForExit() { }
            }

            function Start-Process {
                param([string]$FilePath, [string]$ArgumentList, [string]$RedirectStandardOutput, [string]$RedirectStandardError, [switch]$PassThru, [switch]$NoNewWindow)
                [System.IO.File]::WriteAllText($RedirectStandardOutput, "sortie : $ArgumentList")
                [System.IO.File]::WriteAllText($RedirectStandardError, "erreur : $ArgumentList")
                $script:TestOutput = $RedirectStandardOutput
                return [TestProcess]::new()
            }

            function Test-Call {
                param([hashtable]$Parameters, [string]$FilePath = 'C:\Outils\outil.exe', [string]$ArgumentList = '/jeton secret-7419')
                $script:TestOutput = $null
                $before = [System.IO.File]::ReadAllText($script:NtlikeLogFile).Length
                $failure = $null
                try { $null = Invoke-NtlikeProcess -FilePath $FilePath -ArgumentList $ArgumentList -SuccessExitCodes @(0) @Parameters } catch { $failure = $_.Exception.Message }
                return [ordered]@{
                    Failure = $failure
                    Log = [System.IO.File]::ReadAllText($script:NtlikeLogFile).Substring($before)
                    Output = $script:TestOutput
                    Files = @(Get-ChildItem -LiteralPath $TestRoot -Recurse -File | Where-Object { [System.IO.File]::ReadAllText($_.FullName).Contains('secret-7419') }).Count
                }
            }

            $script:NtlikeLogFile = Join-Path $TestRoot 'journal.log'
            [System.IO.File]::WriteAllText($script:NtlikeLogFile, '')
            $child = '-NoLogo -NoProfile -Command "[Console]::Out.WriteLine(''secret-7419''); [Console]::Error.WriteLine(''secret-7419''); exit 5"'
            $script:Results.Masked = Test-Call -Parameters @{ SensitiveArguments = $true } -FilePath (Get-Process -Id $PID).Path -ArgumentList $child
            $script:Results.Clear = Test-Call -Parameters @{}
            """);

        var clear = result.GetProperty("Clear");
        Assert.Contains("/jeton secret-7419", clear.GetProperty("Log").GetString());
        Assert.Contains("| sortie : /jeton secret-7419", clear.GetProperty("Log").GetString());
        Assert.NotNull(clear.GetProperty("Output").GetString());

        var masked = result.GetProperty("Masked");
        var log = masked.GetProperty("Log").GetString();
        Assert.DoesNotContain("secret-7419", log);
        Assert.Contains("(arguments masqués)", log);
        Assert.Contains("Code de sortie de", log);
        Assert.Null(masked.GetProperty("Output").GetString());
        Assert.Equal(0, masked.GetProperty("Files").GetInt32());
        Assert.StartsWith("Code de sortie inattendu 5", masked.GetProperty("Failure").GetString());
        Assert.DoesNotContain("secret-7419", masked.GetProperty("Failure").GetString());
    }

    [Fact]
    public void AnswerFileCleanup_WaitsUntilTheFirstLogonNoLongerNeedsTheAnswerFile()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            function Test-Case {
                param([string]$Name, [string]$Context, $Xml, [long]$CleanupSince = 0, [long]$LogonSeen = 0, $Profiles = @(), [bool]$Mutex = $false, [bool]$Marker = $false)
                $script:NtlikeContext = $Context
                if ($null -eq $Xml) { Remove-Item -LiteralPath $answer -Force -ErrorAction SilentlyContinue } else { [System.IO.File]::WriteAllText($answer, $Xml) }
                $script:TestProfiles = @($Profiles)
                $script:TestMutex = $Mutex
                if ($Marker) { [System.IO.File]::WriteAllText($script:NtlikeFirstLogonMarker, 'ok') } else { Remove-Item -LiteralPath $script:NtlikeFirstLogonMarker -Force -ErrorAction SilentlyContinue }
                $state = @{ Attempts = 0; Cleanup = 'Pending'; CleanupSince = $CleanupSince; LogonSeen = $LogonSeen; Items = @() }
                $pending = Test-NtlikeFirstLogonPending -State $state
                $script:Results[$Name] = [ordered]@{ Pending = $pending; LogonSeen = ([long]$state.LogonSeen -gt 0) }
            }

            $old = New-TestProfile -LocalPath (Join-Path $TestRoot 'absent') -LastUseTime $now.AddDays(-2)
            $used = New-TestProfile -LocalPath (Join-Path $TestRoot 'absent') -LastUseTime $now.AddMinutes(-10)
            $folder = New-Item -ItemType Directory -Path (Join-Path $TestRoot 'profil') -Force
            $created = New-TestProfile -LocalPath $folder.FullName -LastUseTime $null

            Test-Case -Name 'aucun-fichier' -Context 'Deferred' -Xml $null
            Test-Case -Name 'sans-commandes' -Context 'Deferred' -Xml $plain
            Test-Case -Name 'setupcomplete' -Context 'System' -Xml $withCommands -Profiles @($used)
            Test-Case -Name 'setupcomplete-autologon' -Context 'System' -Xml $autoLogon
            Test-Case -Name 'sans-profil' -Context 'Deferred' -Xml $withCommands -CleanupSince (Get-TestTicks -Hours -1)
            Test-Case -Name 'profil-preexistant' -Context 'Deferred' -Xml $withCommands -CleanupSince (Get-TestTicks -Hours -1) -Profiles @($old)
            Test-Case -Name 'profil-utilise' -Context 'Deferred' -Xml $withCommands -CleanupSince (Get-TestTicks -Hours -1) -Profiles @($old, $used)
            Test-Case -Name 'profil-cree' -Context 'Deferred' -Xml $autoLogon -CleanupSince (Get-TestTicks -Hours -24) -Profiles @($created)
            Test-Case -Name 'sans-date' -Context 'Deferred' -Xml $withCommands -Profiles @($old)
            Test-Case -Name 'verrou' -Context 'Deferred' -Xml $withCommands -CleanupSince (Get-TestTicks -Hours -1) -Profiles @($used) -Mutex $true
            Test-Case -Name 'firstlogon-en-cours' -Context 'Deferred' -Xml $withFirstLogon -CleanupSince (Get-TestTicks -Hours -1) -Profiles @($used)
            Test-Case -Name 'firstlogon-delai-depasse' -Context 'Deferred' -Xml $withFirstLogon -CleanupSince (Get-TestTicks -Hours -5) -LogonSeen (Get-TestTicks -Hours -3) -Profiles @($used)
            Test-Case -Name 'firstlogon-termine' -Context 'Deferred' -Xml $withFirstLogon -CleanupSince (Get-TestTicks -Hours -1) -LogonSeen (Get-TestTicks -Hours -0.5) -Profiles @($used) -Marker $true
            """);

        var expected = new Dictionary<string, (bool Pending, bool LogonSeen)>
        {
            ["aucun-fichier"] = (false, false),
            ["sans-commandes"] = (false, false),
            ["setupcomplete"] = (true, false),
            ["setupcomplete-autologon"] = (true, false),
            ["sans-profil"] = (true, false),
            ["profil-preexistant"] = (true, false),
            ["profil-utilise"] = (false, true),
            ["profil-cree"] = (false, true),
            ["sans-date"] = (false, true),
            ["verrou"] = (true, false),
            ["firstlogon-en-cours"] = (true, true),
            ["firstlogon-delai-depasse"] = (false, true),
            ["firstlogon-termine"] = (false, true),
        };
        Assert.Equal(expected.Count, result.EnumerateObject().Count());
        foreach (var (name, (pending, logonSeen)) in expected)
        {
            var actual = result.GetProperty(name);
            Assert.True(pending == actual.GetProperty("Pending").GetBoolean(), name);
            Assert.True(logonSeen == actual.GetProperty("LogonSeen").GetBoolean(), name);
        }
    }

    [Fact]
    public void AnswerFileCleanup_IsDeferredBySetupCompleteThenDoneByTheScheduledTaskAfterALogon()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            [System.IO.File]::WriteAllText($answer, $withCommands)
            $script:NtlikeContext = 'System'
            $first = Remove-NtlikeAnswerFiles
            $saved = Get-NtlikeDeferredState
            $script:Results.System = [ordered]@{ Returned = $first; Exists = (Test-Path -LiteralPath $answer); Registered = $script:TestRegistered; Cleanup = $saved.Cleanup; Since = ([long]$saved.CleanupSince -gt 0) }

            $script:NtlikeContext = 'Deferred'
            $script:NtlikeDeferredState = Get-NtlikeDeferredState
            $second = Remove-NtlikeAnswerFiles
            $script:Results.BeforeLogon = [ordered]@{ Returned = $second; Exists = (Test-Path -LiteralPath $answer) }

            $script:TestProfiles = @(New-TestProfile -LocalPath (Join-Path $TestRoot 'absent') -LastUseTime ([DateTime]::UtcNow.AddMinutes(1)))
            $third = Remove-NtlikeAnswerFiles
            $script:Results.AfterLogon = [ordered]@{ Returned = $third; Exists = (Test-Path -LiteralPath $answer) }
            Save-NtlikeDeferredState -State $script:NtlikeDeferredState
            $reloaded = Get-NtlikeDeferredState
            $script:Results.Reloaded = [ordered]@{
                SameSince = ([long]$reloaded.CleanupSince -eq [long]$saved.CleanupSince)
                LogonSeen = ([long]$reloaded.LogonSeen -gt [long]$saved.CleanupSince)
            }
            """);

        var system = result.GetProperty("System");
        Assert.False(system.GetProperty("Returned").GetBoolean());
        Assert.True(system.GetProperty("Exists").GetBoolean());
        Assert.True(system.GetProperty("Registered").GetBoolean());
        Assert.Equal("Pending", system.GetProperty("Cleanup").GetString());
        Assert.True(system.GetProperty("Since").GetBoolean());
        var beforeLogon = result.GetProperty("BeforeLogon");
        Assert.False(beforeLogon.GetProperty("Returned").GetBoolean());
        Assert.True(beforeLogon.GetProperty("Exists").GetBoolean());
        var afterLogon = result.GetProperty("AfterLogon");
        Assert.True(afterLogon.GetProperty("Returned").GetBoolean());
        Assert.False(afterLogon.GetProperty("Exists").GetBoolean());
        Assert.True(result.GetProperty("Reloaded").GetProperty("SameSince").GetBoolean());
        Assert.True(result.GetProperty("Reloaded").GetProperty("LogonSeen").GetBoolean());
    }

    /// <summary>Lignes du journal de l'étape et son état, sans l'horodatage.</summary>
    private const string MeasureStep = """
        $script:TestLog = New-Object System.Collections.Generic.List[string]
        function Write-NtlikeLog { param([string]$Message, [string]$Level = 'Info') if ($Message.StartsWith('    ')) { $script:TestLog.Add($Level + ' ' + $Message.Trim()) } }
        function Measure-TestStep {
            param([string]$Name, [scriptblock]$ScriptBlock, [switch]$Sensitive)
            $script:TestLog.Clear()
            Invoke-NtlikeStep -Name $Name -ScriptBlock $ScriptBlock -Sensitive:$Sensitive
            $script:Results[$Name] = @($script:NtlikeSteps[$script:NtlikeSteps.Count - 1].Status) + $script:TestLog.ToArray()
        }

        """;

    private static string[] Lines(JsonElement result, string step) => [.. result.GetProperty(step).EnumerateArray().Select(l => l.GetString()!)];

    /// <summary>
    /// Une étape s'arrête à l'échec d'une applet ou à sa propre exception. La sortie d'erreur d'un programme reste celle du processus : c'est
    /// sa redirection qui, sous Windows PowerShell 5.1, arrêterait l'étape à la première ligne.
    /// </summary>
    [UnixPowerShellFact]
    public void Step_LeavesTheErrorStreamOfAProgramAlone()
    {
        var result = RunLibrary(MeasureStep + """
            $program = '[ "$(readlink /proc/$$/fd/2)" = "$(readlink /proc/$PPID/fd/2)" ] && echo intact || echo redirigé; echo avertissement 1>&2; exit 3'
            Measure-TestStep -Name 'Programme' -ScriptBlock { & /bin/sh -c $program; "code $LASTEXITCODE" }
            Measure-TestStep -Name 'Erreur choisie' -ScriptBlock { Write-Error 'montrée' -ErrorAction Continue; Write-Error 'tue' -ErrorAction SilentlyContinue; Write-Warning 'attention'; Write-Host 'hôte'; 'fin' }
            Measure-TestStep -Name 'Applet' -ScriptBlock { 'avant'; Get-Item -LiteralPath (Join-Path $TestRoot 'absent'); 'jamais' }
            Measure-TestStep -Name 'Exception' -ScriptBlock { throw 'non' }
            Measure-TestStep -Name 'Sensible' -Sensitive -ScriptBlock { & /bin/sh -c 'echo secret; echo secret 1>&2'; Write-Error 'secret' -ErrorAction Continue; Write-Warning 'secret'; 'secret'; [pscustomobject]@{ Mot = 'secret' } | Format-Table }
            """, out var console);

        Assert.Equal(["Succeeded", "Info intact", "Info code 3"], Lines(result, "Programme"));
        Assert.Equal(["Succeeded", "Warning montrée", "Warning attention", "Info hôte", "Info fin"], Lines(result, "Erreur choisie"));
        Assert.Equal(["Failed", "Info avant"], Lines(result, "Applet"));
        Assert.Equal(["Failed"], Lines(result, "Exception"));
        Assert.Equal(["Succeeded"], Lines(result, "Sensible"));
        Assert.DoesNotContain("secret", console, StringComparison.Ordinal);
    }

    private const string FormattedSteps = """
        $script:Rows = 1..2 | ForEach-Object { [pscustomobject]@{ Nom = "n$_"; Valeur = $_ } }
        Measure-TestStep -Name 'Tableau' -ScriptBlock { $script:Rows | Format-Table -AutoSize; 'suite' }
        Measure-TestStep -Name 'Liste' -ScriptBlock { $script:Rows[0] | Format-List; 'suite' }
        Measure-TestStep -Name 'Affiché' -ScriptBlock { $script:Rows | Format-Table -AutoSize | Out-Default; 'suite' }
        Measure-TestStep -Name 'Texte' -ScriptBlock { 'texte' | Format-Table; 'suite' }
        Measure-TestStep -Name 'Objet' -ScriptBlock { $script:Rows[1]; 'suite' }
        Measure-TestStep -Name 'Coupé' -ScriptBlock { & { $script:Rows[0]; throw 'non' } | Format-Table -Property Nom }
        Measure-TestStep -Name 'Après' -ScriptBlock { 'suite' }
        Measure-TestStep -Name 'Morceau' -ScriptBlock { $script:Rows | Format-Table | Select-Object -Skip 2; 'suite' }

        """;

    private static void AssertFormatted(JsonElement result)
    {
        static string[] Words(JsonElement all, string step) => [.. Lines(all, step).Select(l => string.Join(' ', l.Split(' ', StringSplitOptions.RemoveEmptyEntries)))];
        Assert.Equal(["Succeeded", "Info Nom Valeur", "Info --- ------", "Info n1 1", "Info n2 2", "Info suite"], Words(result, "Tableau"));
        Assert.Equal(["Succeeded", "Info Nom : n1", "Info Valeur : 1", "Info suite"], Words(result, "Liste"));
        Assert.Equal(["Succeeded", "Info Nom Valeur", "Info --- ------", "Info n1 1", "Info n2 2", "Info suite"], Words(result, "Affiché"));
        Assert.Equal(["Succeeded", "Info texte", "Info suite"], Words(result, "Texte"));
        Assert.Equal(["Succeeded", "Info Nom Valeur", "Info --- ------", "Info n2 2", "Info suite"], Words(result, "Objet"));
        Assert.Equal(["Failed", "Info Nom", "Info ---", "Info n1"], Words(result, "Coupé"));
        Assert.Equal(["Succeeded", "Info suite"], Words(result, "Après"));
        Assert.Equal(("Succeeded", "Info suite"), (Words(result, "Morceau")[0], Words(result, "Morceau")[^1]));
    }

    /// <summary>
    /// Un tableau mis en forme arrive en morceaux que PowerShell refuse un par un : il est écrit en entier, et l'étape va au bout, même quand un
    /// script n'en garde qu'un morceau.
    /// </summary>
    [UnixPowerShellFact]
    public void Step_WritesAFormattedTableInItsLog() => AssertFormatted(RunLibrary(MeasureStep + FormattedSteps));

    [WindowsTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Step_WritesAFormattedTableInItsLogOnWindows(bool windowsPowerShell) => AssertFormatted(RunLibrary(MeasureStep + FormattedSteps, out _, seven: !windowsPowerShell));

    /// <summary>Avec les vrais PowerShell de Windows : les lignes d'erreur sont au journal, le code de sortie décide.</summary>
    [WindowsTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Step_GoesOnAfterAProgramThatWarnsOnItsErrorStream(bool windowsPowerShell)
    {
        var result = RunLibrary(MeasureStep + """
            $env:TEMP = $TestRoot
            $env:TMP = $TestRoot
            Measure-TestStep -Name 'Programme' -ScriptBlock { & cmd.exe /c 'echo sortie& echo avertissement 1>&2& exit 0'; & cmd.exe /c 'echo refus 1>&2& exit 5'; "code $LASTEXITCODE" }
            Measure-TestStep -Name 'Imbriquée' -ScriptBlock { Invoke-NtlikeStep -Name 'Dedans' -ScriptBlock { & cmd.exe /c 'echo dedans 1>&2' }; & cmd.exe /c 'echo dehors 1>&2' }
            Measure-TestStep -Name 'Applet' -ScriptBlock { & cmd.exe /c 'echo avertissement 1>&2'; Get-Item -LiteralPath (Join-Path $TestRoot 'absent'); 'jamais' }
            [System.IO.File]::WriteAllText((Join-Path $TestRoot 'progression.txt'), ((1..99 | ForEach-Object { "$_ %`r" }) -join '') + "100 %`r`n")
            Set-Location -LiteralPath $TestRoot
            Measure-TestStep -Name 'Progression' -ScriptBlock { & cmd.exe /c 'type progression.txt 1>&2' }
            Set-Location -LiteralPath $env:SystemRoot
            Measure-TestStep -Name 'Sensible' -Sensitive -ScriptBlock { & cmd.exe /c 'echo secret& echo secret 1>&2'; Write-Error 'secret' -ErrorAction Continue; 'secret'; $script:TestReached = $true }
            $script:Results.Reached = [bool]$script:TestReached
            $script:Results.Left = @(Get-ChildItem -LiteralPath $TestRoot -Filter 'ntlike-*.err').Count
            """, out var console, seven: !windowsPowerShell);

        Assert.Equal(["Succeeded", "Info sortie", "Info code 5", "Info | avertissement", "Info | refus"], Lines(result, "Programme"));
        Assert.Contains("Info | dedans", Lines(result, "Imbriquée"));
        Assert.Contains("Info | dehors", Lines(result, "Imbriquée"));
        Assert.Equal(["Failed", "Info | avertissement"], Lines(result, "Applet"));
        Assert.Equal(["Succeeded", "Info | 100 %"], Lines(result, "Progression"));
        Assert.Equal(["Succeeded"], Lines(result, "Sensible"));
        Assert.True(result.GetProperty("Reached").GetBoolean());
        Assert.Equal(0, result.GetProperty("Left").GetInt32());
        Assert.DoesNotContain("secret", console, StringComparison.Ordinal);
    }

    /// <summary>
    /// Un paquet qui ne fixe pas <c>ALLUSERS</c> ne s'installe que pour le compte qui appelle <c>msiexec</c> : SYSTEM le demande donc pour tous,
    /// sauf si les arguments en décident. Dans une session, un paquet fait pour un seul utilisateur reste à elle.
    /// </summary>
    [Fact]
    public void Msi_IsInstalledForEveryUserUnlessItsArgumentsDecide()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            if (-not $env:SystemRoot) { $env:SystemRoot = $TestRoot }
            function Test-NtlikeElevated { return $script:TestElevated }
            function Get-NtlikeWorkingDirectory { return $null }
            function Get-NtlikeItemArguments { param($Item) return $Item.Arguments }
            function Invoke-NtlikeProcess { param($FilePath, $ArgumentList, $SuccessExitCodes, $TimeoutMinutes, $WorkingDirectory, [switch]$SensitiveArguments) $script:TestLine = $ArgumentList; return 0 }
            function Test-NtlikeOneUserPackage { param([string]$Path) return ($Path -eq 'C:\utilisateur.msi') }
            function Get-TestProperties {
                param([string]$Context, [bool]$Elevated, [string]$Arguments, [string]$File = 'C:\app.msi')
                $script:NtlikeContext = $Context
                $script:TestElevated = $Elevated
                Install-NtlikeMsi -Path $File -Item @{ Key = 'app'; SecretFile = 'secret'; Arguments = $Arguments; SuccessExitCodes = @(0); TimeoutMinutes = 1 }
                return ($script:TestLine -replace '^/. "[^"]+" /qn /norestart ?', '')
            }
            $script:Results.System = Get-TestProperties 'System' $true ''
            $script:Results.Deferred = Get-TestProperties 'Deferred' $true 'SERVER=srv'
            $script:Results.Administrator = Get-TestProperties 'FirstLogon' $true 'INSTALLALLUSERS=1'
            $script:Results.Standard = Get-TestProperties 'FirstLogon' $false 'SERVER=srv'
            $script:Results.EachUser = Get-TestProperties 'User' $true ''
            $script:Results.PerUser = Get-TestProperties 'System' $true 'SERVER=srv ALLUSERS=""'
            $script:Results.Choice = Get-TestProperties 'System' $true 'ALLUSERS=2 MSIINSTALLPERUSER=1'
            $script:Results.Context = Get-TestProperties 'System' $true 'MSIINSTALLPERUSER=1'
            $script:Results.Patch = Get-TestProperties 'System' $true 'REINSTALL=ALL' 'C:\app.msp'
            $script:Results.OneUserSystem = Get-TestProperties 'System' $true '' 'C:\utilisateur.msi'
            $script:Results.OneUserDeferred = Get-TestProperties 'Deferred' $true '' 'C:\utilisateur.msi'
            $script:Results.OneUserSession = Get-TestProperties 'FirstLogon' $true 'SERVER=srv' 'C:\utilisateur.msi'
            """);

        Assert.Equal(
            new Dictionary<string, string>
            {
                ["System"] = "ALLUSERS=1",
                ["Deferred"] = "ALLUSERS=1 SERVER=srv",
                ["Administrator"] = "ALLUSERS=1 INSTALLALLUSERS=1",
                ["Standard"] = "SERVER=srv",
                ["EachUser"] = string.Empty,
                ["PerUser"] = "SERVER=srv ALLUSERS=\"\"",
                ["Choice"] = "ALLUSERS=2 MSIINSTALLPERUSER=1",
                ["Context"] = "MSIINSTALLPERUSER=1",
                ["Patch"] = "REINSTALL=ALL",
                ["OneUserSystem"] = "ALLUSERS=1",
                ["OneUserDeferred"] = "ALLUSERS=1",
                ["OneUserSession"] = "SERVER=srv",
            },
            result.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? string.Empty));
    }

    /// <summary>Windows Installer lit lui-même le résumé et la table du paquet ; un fichier qu'il n'ouvre pas est pour tous.</summary>
    [WindowsFact]
    public void Msi_ForOneUserIsRecognisedByWindowsInstaller()
    {
        var user = Path.Combine(AppContext.BaseDirectory, "TestData", "Software", "utilisateur.msi");
        var result = RunLibrary($$"""
            $one = {{PowerShellLiteral.Quote(user)}}
            $text = Join-Path $TestRoot 'texte.msi'
            [System.IO.File]::WriteAllText($text, 'x')
            $all = Join-Path $TestRoot 'tous.msi'
            $bytes = [System.IO.File]::ReadAllBytes($one)
            for ($i = 0; $i -lt $bytes.Length - 8; $i++) { if ($bytes[$i] -eq 3 -and $bytes[$i + 4] -eq 10 -and $bytes[$i + 1] -eq 0 -and $bytes[$i + 5] -eq 0) { $bytes[$i + 4] = 2; break } }
            [System.IO.File]::WriteAllBytes($all, $bytes)
            $script:Results.Files = @($one, $all, $text, (Join-Path $TestRoot 'absent.msi') | ForEach-Object { [string](Test-NtlikeOneUserPackage -Path $_) })
            # Le paquet n'est pas gardé ouvert.
            [System.IO.File]::Open($all, 'Open', 'ReadWrite', 'None').Dispose()
            """);

        Assert.Equal(["True", "False", "False", "False"], result.GetProperty("Files").EnumerateArray().Select(f => f.GetString()));
    }

    /// <summary>.NET rend un REG_DWORD à partir de 0x80000000 en négatif ; le preset l'écrit comme l'éditeur du Registre, ou en hexadécimal.</summary>
    [Fact]
    public void RegistryDetection_ReadsLargeNumbers()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = RunLibrary("""
            function Open-NtlikeRegistryKey {
                param([string]$Key, [int]$View = 64, [switch]$Writable)
                $opened = New-Object psobject
                $opened | Add-Member ScriptMethod GetValue {
                    param($name, $default)
                    switch ($name) {
                        'Petit' { return [int]5 }
                        'Grand' { return [int]-1979708137 }
                        'Long' { return [long]-1 }
                        'Texte' { return '0x0005' }
                        'Octets' { return , [byte[]](0, 255) }
                        'Liste' { return , [string[]]('a', 'b') }
                    }
                }
                $opened | Add-Member ScriptMethod Close { }
                return $opened
            }
            foreach ($case in @(
                    @('Petit', '5'), @('Petit', '0x5'), @('Petit', '0x00000005'), @('Petit', '6'),
                    @('Grand', '2315259159'), @('Grand', '-1979708137'), @('Grand', '0x8A000D17'), @('Grand', '0x8a000d18'),
                    @('Long', '18446744073709551615'), @('Long', '-1'), @('Long', '0xffffffffffffffff'),
                    @('Texte', '0x0005'), @('Texte', '5'), @('Octets', '00FF'), @('Liste', 'a;b'), @('Absent', $null), @('Petit', $null))) {
                $detection = @{ Kind = 'Registry'; Key = 'HKLM\SOFTWARE\Essai'; Name = $case[0]; View = 64 }
                if ($null -ne $case[1]) { $detection.Data = $case[1] }
                $script:Results[($case -join ' ')] = (Test-NtlikeDetection -Detection $detection)
            }
            foreach ($minimum in '2315259159', '2315259160', '5') {
                $script:Results['version ' + $minimum] = (Test-NtlikeDetection -Detection @{ Kind = 'Registry'; Key = 'HKLM\SOFTWARE\Essai'; Name = 'Grand'; View = 64; MinimumVersion = $minimum })
            }
            """);

        Assert.Equal(
            new Dictionary<string, bool>
            {
                ["Petit 5"] = true, ["Petit 0x5"] = true, ["Petit 0x00000005"] = true, ["Petit 6"] = false,
                ["Grand 2315259159"] = true, ["Grand -1979708137"] = true, ["Grand 0x8A000D17"] = true, ["Grand 0x8a000d18"] = false,
                ["Long 18446744073709551615"] = true, ["Long -1"] = true, ["Long 0xffffffffffffffff"] = true,
                ["Texte 0x0005"] = true, ["Texte 5"] = false, ["Octets 00FF"] = true, ["Liste a;b"] = true, ["Absent "] = false, ["Petit "] = true,
                ["version 2315259159"] = true, ["version 2315259160"] = false, ["version 5"] = true,
            },
            result.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetBoolean()));
    }

    private static JsonElement RunLibrary(string testCode) => RunLibrary(testCode, out _);

    /// <summary>
    /// Exécute <paramref name="testCode"/> après la configuration et la bibliothèque de PostSetup.ps1 (racine et journaux
    /// redirigés vers un dossier temporaire, doublures de <see cref="Doubles"/>) et renvoie <c>$script:Results</c>.
    /// <paramref name="console"/> reçoit ce que le script a écrit.
    /// </summary>
    private static JsonElement RunLibrary(string testCode, out string console, bool seven = false)
    {
        var root = Directory.CreateTempSubdirectory("ntlike-lib-");
        try
        {
            var preset = NewPreset(p => p.PostSetup.Software.Add(Winget("Paquet", "Contoso.Paquet")));
            var lines = Preview(preset).FileContent(PostSetupPaths.PostSetupScriptName).Split("\r\n").ToList();
            var execution = lines.IndexOf("# ----- Exécution -----");
            Assert.True(execution > 0);
            lines = lines.Take(execution).ToList();
            Replace(lines, "$NtlikeRoot = ", "$NtlikeRoot = " + PowerShellLiteral.Quote(Path.Combine(root.FullName, "payload")));
            Replace(lines, "$NtlikeLogDir = ", "$NtlikeLogDir = " + PowerShellLiteral.Quote(Path.Combine(root.FullName, "logs")));
            lines.Add("$TestRoot = " + PowerShellLiteral.Quote(root.FullName));
            var script = string.Join("\r\n", lines) + "\r\n" + Normalize(Doubles) + Normalize(testCode)
                + "\r\nWrite-Output ('NTLTEST ' + (ConvertTo-Json -InputObject $script:Results -Depth 6 -Compress))\r\n";

            var run = seven ? PowerShellRunner.RunSeven(script) : PowerShellRunner.Run(script);

            console = run.StandardOutput + run.StandardError;
            Assert.True(run.ExitCode == 0, console);
            var line = Assert.Single(run.StandardOutput.Split('\n'), l => l.StartsWith("NTLTEST ", StringComparison.Ordinal));
            using var document = JsonDocument.Parse(line["NTLTEST ".Length..].TrimEnd('\r'));
            return document.RootElement.Clone();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static string Normalize(string code) => code.ReplaceLineEndings("\r\n") + "\r\n";

    private static void Replace(List<string> lines, string prefix, string replacement)
    {
        var index = Assert.Single(Enumerable.Range(0, lines.Count), i => lines[i].StartsWith(prefix, StringComparison.Ordinal));
        lines[index] = replacement;
    }
}
