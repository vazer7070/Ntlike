using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Domain;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Media.Usb;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Unattend;
using HookSecrets = Ntlike.Core.PostSetup.HookSecrets;

namespace Ntlike.Core.Tests.Domain;

/// <summary>
/// Jonction qui attend le démarrage suivant (nom impossible, nom pris par un autre poste) et comptes ordinateurs repris : scripts
/// exécutés par <c>pwsh</c>, commandes de Windows et annuaire simulés. L'étape enregistrée est vraiment relancée depuis son fichier.
/// </summary>
public sealed class DomainJoinWaitTests
{
    private const string Password = "J0in'Secret!";
    private const string Task = @"TASK|\NTLike\DomainJoin|SYSTEM|startup+Microsoft-Windows-NetworkProfile/Operational";
    private const string ThisComputer = "4c4c4544-0042-3510-8054-b7c04f4e3132";
    private const string OtherComputer = "4c4c4544-0042-3510-8054-b7c04f4e9999";

    /// <summary>Commandes communes au premier démarrage et aux suivants ; l'état du poste et de l'annuaire est dans des variables d'environnement.</summary>
    private const string Mocks = """
        $ErrorActionPreference = 'Stop'
        function Say { param([string]$Text) [Console]::Out.WriteLine($Text) }
        function Wait-NtlikeNetwork { param([int]$TimeoutSeconds) return $true }
        function Get-NtlikeAutoLogon { return $null }
        function Restore-NtlikeAutoLogon { param($Previous) }
        function Get-NtlikeSystemAccountName { return 'SYSTEM' }
        $script:turns = 0
        function Start-Sleep { param([int]$Seconds) if (-not $env:NTL_RESUME) { return }; Say "SLEEP|$Seconds"; $script:turns++; if ($script:turns -eq 3) { Remove-Item -Path $env:NTL_RESUME } }
        function Resolve-DnsName { throw 'introuvable' }
        $script:busy = 2
        if ($env:NTL_TURNS) { $script:busy = [int]$env:NTL_TURNS }
        function Test-NtlikeMutexInUse { param([string]$Name) if (@('1', $Name) -notcontains $env:NTL_BUSY) { return $false }; $script:busy--; Say "BUSY|$Name"; return ($script:busy -ge 0) }
        function Get-CimInstance { param($Namespace, $ClassName, $Filter, $ErrorAction)
            if ($ClassName -eq 'Win32_ComputerSystem') { $domain = 'WORKGROUP'; if ($env:NTL_DOMAIN) { $domain = $env:NTL_DOMAIN }; return [pscustomobject]@{ PartOfDomain = [bool]$env:NTL_DOMAIN; Domain = $domain; UserName = $env:NTL_USER } }
            if ($ClassName -eq 'Win32_ComputerSystemProduct') { return [pscustomobject]@{ UUID = $env:NTL_UUID } }
            if (($ClassName -eq 'Win32_NetworkAdapter') -and $env:NTL_MAC) { return [pscustomobject]@{ Index = 1; MACAddress = $env:NTL_MAC; PNPDeviceID = 'PCI\1'; NetConnectionStatus = 2 } }
        }
        function Get-ItemProperty { param([string]$Path, [string]$Name)
            $pending = 'DESKTOP-A1B2C3D'
            if ($env:NTL_NAME) { $pending = $env:NTL_NAME }
            if ($Path -like '*\ActiveComputerName') { return [pscustomobject]@{ ComputerName = $pending } }
            if ($script:pending) { $pending = $script:pending }
            return [pscustomobject]@{ ComputerName = $pending }
        }
        function Rename-Computer { param([string]$NewName, [switch]$Force, $ErrorAction) Say "RENAME|$NewName"; $script:pending = $NewName }
        function Add-NtlikeAdministrator { param([string]$Member) return $true }
        function Add-Computer { param([string]$DomainName, [pscredential]$Credential, [string[]]$Options, [string]$OUPath, [switch]$Force, $ErrorAction)
            if ($Credential.GetNetworkCredential().Password -cne $env:NTL_PASSWORD) { throw 'mot de passe incorrect' }
            if ($env:NTL_JOIN) {
                Say "TRY|$env:NTL_JOIN"
                $null = New-Item -ItemType Directory -Path (Join-Path $env:SystemRoot 'debug') -Force
                [System.IO.File]::AppendAllText((Join-Path $env:SystemRoot 'debug/netsetup.log'), "NetpDoDomainJoin: status: 0x$(([int]$env:NTL_JOIN).ToString('x'))`n")
                throw 'refus de Windows'
            }
            Say "JOIN|$script:pending|$($Credential.UserName)" }
        function Get-CimClass { param($Namespace, $ClassName) if ($env:NTL_NO_EVENT) { throw 'classe absente' }; return $ClassName }
        function New-CimInstance { param($CimClass, [switch]$ClientOnly) return [pscustomobject]@{ Enabled = $false; Subscription = '' } | Add-Member -MemberType ScriptMethod -Name ToString -Value { if ($this.Enabled -and ($this.Subscription -match '^<QueryList><Query Id="0" Path="([^"]+)"><Select Path="\1">\*\[System\[EventID=10000\]\]</Select></Query></QueryList>$')) { $Matches[1] } } -Force -PassThru }
        function New-ScheduledTaskAction { param($Execute, $Argument) return $Argument }
        function New-ScheduledTaskTrigger { param([switch]$AtStartup) return 'startup' }
        function New-ScheduledTaskPrincipal { param($UserId, $LogonType, $RunLevel) return $UserId }
        function New-ScheduledTaskSettingsSet { param([switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries, $MultipleInstances, $ExecutionTimeLimit) }
        function Register-ScheduledTask { param($TaskName, $TaskPath, $Action, $Trigger, $Principal, $Settings, [switch]$Force) if ($env:NTL_NO_TASK) { throw 'planificateur arrêté' }; Say ("TASK|$TaskPath$TaskName|$Principal|" + (@($Trigger | ForEach-Object { $_.ToString() }) -join '+')) }
        function Unregister-ScheduledTask { param($TaskName, $TaskPath, [switch]$Confirm) Say "END|$TaskPath$TaskName" }

        """;

    /// <summary>Annuaire : un compte par ligne « nom|netbootGUID|description » ; NTL_AD_READONLY refuse netbootGUID.</summary>
    private const string FakeAccounts = """
        function Get-NtlikeDomainAccount { param([string]$Domain, [string]$User, [string]$Password, [string]$Name)
            if ($env:NTL_AD -eq 'down') { throw 'annuaire injoignable' }
            if ($Password -cne $env:NTL_PASSWORD) { throw 'mot de passe incorrect' }
            if (-not $script:accounts) {
                $script:accounts = @{}
                foreach ($line in ($env:NTL_AD -split ';')) { if ($line) { $f = $line.Split('|'); $guid = $null; if ($f[1]) { $guid = ([guid]$f[1]).ToByteArray() }
                    $account = [pscustomobject]@{ Properties = @{ netbootGUID = [pscustomobject]@{ Value = $guid }; description = [pscustomobject]@{ Value = $f[2] } } }
                    $account | Add-Member -MemberType ScriptMethod -Name RefreshCache -Value { $this.Properties['netbootGUID'].Value = $null }
                    $account | Add-Member -MemberType ScriptMethod -Name CommitChanges -Value { if ($env:NTL_AD_READONLY -and $this.Properties['netbootGUID'].Value) { throw 'accès refusé' }; Say ("SAVED|{0}|{1}" -f $this.Properties['netbootGUID'].Value.Count, $this.Properties['description'].Value) }
                    $script:accounts[$f[0]] = $account } }
            }
            return $script:accounts[$Name]
        }

        """;

    private static PostSetupJoinSettings Settings(bool check = false, ComputerNameFallback fallback = ComputerNameFallback.None, string pattern = "UC{MAC:12}") => new(
        "corp.contoso.local", @"CORP\svc-join", Password, null, ComputerNameMode.Pattern, pattern, 2, 1, 60, [], Reboot: true,
        new ComputerNameRule(pattern, ComputerNameAddress.BuiltInWiredFirst, [], fallback), check);

    /// <summary>Fiche que FOS laisse dans Windows.</summary>
    private static string FogHost(TempDirectory root, string name)
    {
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(root.FullName, "Setup")).FullName, "ntlike-fog-host.txt");
        File.WriteAllText(file, $"name={name}\r\nmac=a4:bb:cc:01:02:03\r\n");
        return file;
    }

    /// <summary>Partie de la bibliothèque qui dit si une post-installation interrompue doit reprendre.</summary>
    private static string Resume => ScriptChecks.Function("PostSetup/Restart.ps1", "Get-NtlikeProgressPath") + ScriptChecks.Function("PostSetup/Restart.ps1", "Test-NtlikeResumePending");

    /// <summary>Premier démarrage : le script de jonction tel que la post-installation le lance.</summary>
    private static string[] First(TempDirectory root, PostSetupJoinSettings settings, params (string Name, string Value)[] state)
    {
        var step = DomainJoinScripts.PostSetupJoin(settings);
        if (settings.CheckAccount)
        {
            // L'annuaire simulé remplace la vraie lecture, dans le script comme dans l'étape enregistrée.
            step = step.Replace("$ntlDomainName = ", FakeAccounts + "$ntlDomainName = ", StringComparison.Ordinal);
        }

        // Comme la post-installation : l'étape ne contient qu'une référence, le mot de passe est dans un fichier à côté d'elle.
        var (code, secrets) = HookSecrets.Extract(step, [Password]);
        Assert.Equal([Password], secrets);
        var file = Path.Combine(root.FullName, "step.ps1");
        File.WriteAllText(file, code);
        File.WriteAllText(file + HookSecrets.FileSuffix, HookSecrets.File(secrets));
        return Execute(root, """
            function Write-NtlikeLog { param([string]$Message, [string]$Level = 'Info') Say "LOG|$Level|$Message" }
            function Request-NtlikeReboot { Say 'REBOOT' }
            function Set-NtlikeStepStatus { param([string]$Status, [string]$Message) Say "STEP|$Status" }

            """ + ScriptChecks.Function("PostSetup/Common.ps1", "Read-NtlikeHookSecrets") + ScriptChecks.Function("PostSetup/Common.ps1", "Copy-NtlikeHookSecrets")
            + Resume + $"{HookSecrets.Variable} = @(Read-NtlikeHookSecrets -ScriptFile {PowerShellLiteral.Quote(file)})\n$NtlikeRoot = {PowerShellLiteral.Quote(Path.Combine(root.FullName, "NTLike"))}\n$NtlikeLogDir = {PowerShellLiteral.Quote(root.FullName)}\n"
            + $"$block = [scriptblock]::Create([System.IO.File]::ReadAllText({PowerShellLiteral.Quote(file)}))\n"
            + "if ($env:NTL_THROWS) { try { & $block } catch { Say \"THROW|$($_.Exception.Message)\" } } else { & $block }\n", state);
    }

    /// <summary>Démarrage suivant : le fichier enregistré, lancé comme par la tâche planifiée.</summary>
    private static string[] Next(TempDirectory root, params (string Name, string Value)[] state) =>
        Execute(root, $". {PowerShellLiteral.Quote(WaitingFile(root))}\n", state);

    private static string WaitingFile(TempDirectory root) => Path.Combine(root.FullName, "NTLike", "State", "Waiting", "DomainJoin.ps1");

    private static string[] WaitingFolder(TempDirectory root) =>
        [.. Directory.GetFiles(Path.GetDirectoryName(WaitingFile(root))!).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)];

    private static string[] Execute(TempDirectory root, string body, (string Name, string Value)[] state)
    {
        var tools = Directory.CreateDirectory(Path.Combine(root.FullName, "System32")).FullName;
        foreach (var tool in new[] { "icacls.exe", "shutdown.exe" })
        {
            var path = Path.Combine(tools, tool);
            if (!OperatingSystem.IsWindows() && !File.Exists(path))
            {
                File.WriteAllText(path, $"#!/bin/sh\necho \"{tool}|$*\" >&2\n");
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        var environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["NTL_UUID"] = ThisComputer, ["NTL_MAC"] = string.Empty, ["NTL_USER"] = string.Empty, ["NTL_JOIN"] = string.Empty, ["NTL_NAME"] = string.Empty, ["NTL_DOMAIN"] = string.Empty, ["NTL_BUSY"] = string.Empty, ["NTL_TURNS"] = string.Empty, ["NTL_RESUME"] = string.Empty, ["NTL_THROWS"] = string.Empty, ["NTL_NO_TASK"] = string.Empty, ["NTL_NO_EVENT"] = string.Empty, ["NTL_AD"] = string.Empty, ["NTL_AD_READONLY"] = string.Empty, ["NTL_PASSWORD"] = Password };
        foreach (var (name, value) in state)
        {
            environment[name] = value;
        }

        var run = PowerShellRunner.Run($"$env:SystemRoot = {PowerShellLiteral.Quote(root.FullName)}\n" + Mocks + body, environment);
        Assert.True(run.ExitCode == 0, run.StandardError + run.StandardOutput);
        Assert.DoesNotContain(Password, run.StandardOutput, StringComparison.Ordinal);
        return (run.StandardOutput + run.StandardError).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    [UnixPowerShellFact]
    public void Without_a_name_the_join_waits_and_happens_at_a_later_start()
    {
        using var root = new TempDirectory();

        var first = First(root, Settings());

        Assert.DoesNotContain(first, l => l.StartsWith("JOIN|", StringComparison.Ordinal) || l.StartsWith("RENAME|", StringComparison.Ordinal));
        Assert.DoesNotContain("REBOOT", first);
        Assert.Contains("LOG|Error|Jonction au domaine corp.contoso.local en attente : aucun identifiant ne donne le nom de l'ordinateur.", first);
        Assert.Contains(Task, first);
        Assert.Contains("STEP|Deferred", first);
        Assert.Contains(first, l => l.StartsWith("icacls.exe|", StringComparison.Ordinal) && l.EndsWith("/inheritance:r /grant:r *S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)F", StringComparison.Ordinal));
        ScriptChecks.AssertPowerShell40(File.ReadAllText(WaitingFile(root)));
        Assert.DoesNotContain("Secret!", File.ReadAllText(WaitingFile(root)), StringComparison.Ordinal);
        Assert.Equal(["DomainJoin.ps1", "DomainJoin.ps1.secrets"], WaitingFolder(root));

        // Toujours sans carte : rien n'est joint, rien n'est supprimé.
        var second = Next(root);
        Assert.Empty(second);
        Assert.True(File.Exists(WaitingFile(root)));

        var third = Next(root, ("NTL_MAC", "a4:bb:cc:01:02:03"));
        Assert.Equal(["RENAME|UCA4BBCC010203", @"JOIN|UCA4BBCC010203|CORP\svc-join", @"END|\NTLike\DomainJoin", "shutdown.exe|/r /t 5"], third);
        Assert.Empty(WaitingFolder(root));
        var log = File.ReadAllText(Path.Combine(root.FullName, "DomainJoin.log"));
        Assert.Contains("Poste joint au domaine corp.contoso.local.", log, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, log, StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void An_open_session_is_not_restarted_and_the_step_gives_up_after_thirty_days()
    {
        using var root = new TempDirectory();
        First(root, Settings());

        var text = File.ReadAllText(WaitingFile(root));
        var open = Next(root, ("NTL_MAC", "a4:bb:cc:01:02:03"), ("NTL_USER", @"CORP\jean"));
        Assert.DoesNotContain(open, l => l.StartsWith("shutdown", StringComparison.Ordinal));

        var expired = System.Text.RegularExpressions.Regex.Replace(text, "ParseExact\\('\\d{14}'", "ParseExact('20200101000000'");
        Assert.NotEqual(text, expired);
        File.WriteAllText(WaitingFile(root), expired);
        Assert.Equal([@"END|\NTLike\DomainJoin"], Next(root));
        Assert.Empty(WaitingFolder(root));
        Assert.EndsWith("[Error] Abandon après trente jours.", File.ReadAllText(Path.Combine(root.FullName, "DomainJoin.log")).TrimEnd(), StringComparison.Ordinal);
    }

    /// <summary>Sans réseau, l'horloge est souvent fausse : remise à l'heure, elle ferait abandonner l'ordinateur au moment où il peut joindre.</summary>
    [UnixPowerShellFact]
    public void A_clock_set_right_by_the_network_does_not_cancel_the_join()
    {
        using var root = new TempDirectory();
        First(root, Settings(fallback: ComputerNameFallback.OtherIdentifier), ("NTL_MAC", "a4:bb:cc:01:02:03"), ("NTL_JOIN", "1355"));
        var text = File.ReadAllText(WaitingFile(root));
        File.WriteAllText(WaitingFile(root), Regex.Replace(text, "ParseExact\\('\\d{14}'", "ParseExact('20200101000000'"));

        Assert.Contains(@"JOIN||CORP\svc-join", Next(root, ("NTL_NAME", "UCA4BBCC010203")));
        Assert.Empty(WaitingFolder(root));
    }

    /// <summary>Ni réseau ni contrôleur pendant les dix essais : le mot de passe reste protégé, et chaque démarrage réessaie.</summary>
    [UnixPowerShellTheory]
    [InlineData("1355")]
    [InlineData("53")]
    [InlineData("1231")]
    [InlineData("121")]
    [InlineData("1722")]
    public void Without_a_controller_the_join_waits_for_the_next_start(string code)
    {
        using var root = new TempDirectory();
        var settings = Settings(fallback: ComputerNameFallback.OtherIdentifier) with { RetryCount = 10, LocalAdministrators = [@"CORP\Support"] };

        var first = First(root, settings, ("NTL_MAC", "a4:bb:cc:01:02:03"), ("NTL_JOIN", code));

        Assert.Equal(10, first.Count(l => l == "TRY|" + code));
        Assert.Contains("RENAME|UCA4BBCC010203", first);
        Assert.Contains($"LOG|Error|Jonction au domaine corp.contoso.local en attente : aucun contrôleur de domaine joignable (code {code}).", first);
        Assert.Contains(Task, first);
        Assert.Contains("STEP|Deferred", first);
        Assert.DoesNotContain("REBOOT", first);
        Assert.Equal(["DomainJoin.ps1", "DomainJoin.ps1.secrets"], WaitingFolder(root));
        Assert.Contains(first, l => l.StartsWith("icacls.exe|", StringComparison.Ordinal) && l.EndsWith("/inheritance:r /grant:r *S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)F", StringComparison.Ordinal));
        ScriptChecks.AssertPowerShell40(File.ReadAllText(WaitingFile(root)));
        Assert.DoesNotContain("Secret!", File.ReadAllText(WaitingFile(root)), StringComparison.Ordinal);

        // Toujours sans réseau : rien n'est perdu.
        var second = Next(root, ("NTL_NAME", "UCA4BBCC010203"), ("NTL_JOIN", code));
        Assert.Equal(Enumerable.Repeat("TRY|" + code, 10), second);
        Assert.Equal(["DomainJoin.ps1", "DomainJoin.ps1.secrets"], WaitingFolder(root));

        // La carte du premier démarrage a changé : le nom déjà donné reste.
        var third = Next(root, ("NTL_NAME", "UCA4BBCC010203"), ("NTL_MAC", "a4:bb:cc:99:99:99"));
        Assert.Equal([@"JOIN||CORP\svc-join", @"END|\NTLike\DomainJoin", "shutdown.exe|/r /t 5"], third);
        Assert.Empty(WaitingFolder(root));
        var log = File.ReadAllText(Path.Combine(root.FullName, "DomainJoin.log"));
        Assert.Contains(@"CORP\Support ajouté aux administrateurs locaux.", log, StringComparison.Ordinal);
        Assert.Contains("en attente : aucun contrôleur de domaine joignable", log, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, log, StringComparison.Ordinal);
    }

    /// <summary>Un nom tiré au hasard n'est pas tiré de nouveau à chaque démarrage.</summary>
    [UnixPowerShellFact]
    public void A_random_name_is_kept_while_the_join_waits()
    {
        using var root = new TempDirectory();
        var first = First(root, Settings(fallback: ComputerNameFallback.OtherIdentifier, pattern: "PC-{RANDOM:6}"), ("NTL_JOIN", "1355"));
        var name = Assert.Single(first, l => l.StartsWith("RENAME|", StringComparison.Ordinal)).Split('|')[1];

        Assert.Equal(["TRY|1355", "TRY|1355"], Next(root, ("NTL_NAME", name), ("NTL_JOIN", "1355")));
    }

    /// <summary>Mot de passe ou droit refusé : échec, dès le premier démarrage ou plus tard ; insister verrouillerait le compte de jonction.</summary>
    [UnixPowerShellTheory]
    [InlineData("1326", 1)]
    [InlineData("1909", 1)]
    [InlineData("8557", 1)]
    [InlineData("2732", 1)]
    [InlineData("5", 2)]
    public void A_refusal_does_not_wait(string code, int tries)
    {
        using var root = new TempDirectory();
        var settings = Settings(fallback: ComputerNameFallback.OtherIdentifier);

        var refused = First(root, settings, ("NTL_MAC", "a4:bb:cc:01:02:03"), ("NTL_JOIN", code), ("NTL_THROWS", "1"));

        Assert.Equal(tries, refused.Count(l => l == "TRY|" + code));
        Assert.Contains("THROW|Jonction au domaine corp.contoso.local impossible : refus de Windows", refused);
        Assert.DoesNotContain(refused, l => l.StartsWith("TASK|", StringComparison.Ordinal) || l.StartsWith("STEP|", StringComparison.Ordinal));
        Assert.False(File.Exists(WaitingFile(root)));

        First(root, settings, ("NTL_MAC", "a4:bb:cc:01:02:03"), ("NTL_JOIN", "1355"));
        Assert.Equal([.. Enumerable.Repeat("TRY|" + code, tries), @"END|\NTLike\DomainJoin"], Next(root, ("NTL_NAME", "UCA4BBCC010203"), ("NTL_JOIN", code)));
        Assert.Empty(WaitingFolder(root));
        Assert.Contains("[Error] Échec : Jonction au domaine corp.contoso.local impossible", File.ReadAllText(Path.Combine(root.FullName, "DomainJoin.log")), StringComparison.Ordinal);
    }

    /// <summary>Sans tâche enregistrée, rien ne réessaiera : l'étape échoue, elle n'est pas dite reportée.</summary>
    [UnixPowerShellFact]
    public void A_wait_that_cannot_be_registered_is_a_failure()
    {
        using var root = new TempDirectory();

        var output = First(root, Settings(fallback: ComputerNameFallback.OtherIdentifier), ("NTL_MAC", "a4:bb:cc:01:02:03"), ("NTL_JOIN", "1355"), ("NTL_THROWS", "1"), ("NTL_NO_TASK", "1"));

        Assert.Contains(output, l => l.StartsWith("THROW|", StringComparison.Ordinal));
        Assert.DoesNotContain("STEP|Deferred", output);
        Assert.False(File.Exists(WaitingFile(root)));
    }

    /// <summary>L'ordinateur joint à la main entre-temps, même à un autre domaine, n'est pas repris.</summary>
    [UnixPowerShellFact]
    public void A_computer_joined_by_hand_meanwhile_is_left_alone()
    {
        using var root = new TempDirectory();
        First(root, Settings(fallback: ComputerNameFallback.OtherIdentifier), ("NTL_MAC", "a4:bb:cc:01:02:03"), ("NTL_JOIN", "1355"));

        Assert.Equal([@"END|\NTLike\DomainJoin"], Next(root, ("NTL_NAME", "UCA4BBCC010203"), ("NTL_DOMAIN", "autre.local")));
        Assert.Empty(WaitingFolder(root));
    }

    /// <summary>Le réseau peut revenir pendant la post-installation : la jonction redémarrerait l'ordinateur au milieu.</summary>
    [UnixPowerShellFact]
    public void The_waiting_step_lets_the_post_installation_finish()
    {
        using var root = new TempDirectory();
        First(root, Settings(fallback: ComputerNameFallback.OtherIdentifier), ("NTL_MAC", "a4:bb:cc:01:02:03"), ("NTL_JOIN", "1355"), ("NTL_NO_EVENT", "1"));

        var output = Next(root, ("NTL_NAME", "UCA4BBCC010203"), ("NTL_BUSY", "1"));

        Assert.Equal(["BUSY|NTLike-PostSetup", "BUSY|NTLike-PostSetup", "BUSY|NTLike-PostSetup", @"JOIN||CORP\svc-join"], output.Take(4));
    }

    /// <summary>Coupée par une panne de courant, la post-installation reprend peu après le démarrage : elle finit d'abord. Une reprise qui ne vient pas n'empêche rien.</summary>
    [UnixPowerShellTheory]
    [InlineData("PostSetup.resume.json", 3)]
    [InlineData("autre.json", 90)]
    public void The_waiting_step_lets_an_interrupted_post_installation_resume(string removed, int turns)
    {
        using var root = new TempDirectory();
        First(root, Settings(fallback: ComputerNameFallback.OtherIdentifier), ("NTL_MAC", "a4:bb:cc:01:02:03"), ("NTL_JOIN", "1355"));
        var state = Path.Combine(root.FullName, "NTLike", "State");
        File.WriteAllText(Path.Combine(state, "PostSetup.resume.json"), "{}");
        File.WriteAllText(Path.Combine(state, "autre.json"), "{}");

        var output = Next(root, ("NTL_NAME", "UCA4BBCC010203"), ("NTL_RESUME", Path.Combine(state, removed)));

        Assert.Equal([.. Enumerable.Repeat("SLEEP|10", turns), "SLEEP|120"], output.Take(turns + 1));
        Assert.Equal(@"JOIN||CORP\svc-join", output.First(l => !l.StartsWith("SLEEP|", StringComparison.Ordinal)));
    }

    /// <summary>Les logiciels reportés attendent le même réseau : le redémarrage de la jonction couperait leur installation.</summary>
    [UnixPowerShellTheory]
    [InlineData(2, true)]
    [InlineData(1000, false)]
    public void The_restart_lets_the_deferred_software_finish(int turns, bool restarts)
    {
        using var root = new TempDirectory();
        First(root, Settings(fallback: ComputerNameFallback.OtherIdentifier), ("NTL_MAC", "a4:bb:cc:01:02:03"), ("NTL_JOIN", "1355"));

        var output = Next(root, ("NTL_NAME", "UCA4BBCC010203"), ("NTL_BUSY", "NTLike-Deferred"), ("NTL_TURNS", turns.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal([@"JOIN||CORP\svc-join", @"END|\NTLike\DomainJoin"], output.Take(2));
        Assert.Equal(restarts ? turns + 1 : 360, output.Count(l => l == "BUSY|NTLike-Deferred"));
        Assert.Equal(restarts, output[^1] == "shutdown.exe|/r /t 5");
        Assert.Equal(!restarts, File.ReadAllText(Path.Combine(root.FullName, "DomainJoin.log")).Contains("Effectif au prochain redémarrage : un logiciel s'installe.", StringComparison.Ordinal));
    }

    [UnixPowerShellTheory]
    [InlineData(ComputerNameFallback.None, false)]
    [InlineData(ComputerNameFallback.OtherIdentifier, true)]
    public void Another_name_in_FOG_stops_a_strict_name_only(ComputerNameFallback fallback, bool joins)
    {
        using var root = new TempDirectory();
        FogHost(root, "PC-COMPTA");

        var output = First(root, Settings(check: true, fallback), ("NTL_MAC", "a4:bb:cc:01:02:03"));

        Assert.Equal(joins, output.Any(l => l.StartsWith("JOIN|", StringComparison.Ordinal)));
        Assert.Contains(output, l => l.Contains("FOG nomme cet ordinateur PC-COMPTA", StringComparison.Ordinal));
    }

    /// <summary>Le journal dit comment sortir de l'attente ; sans la fiche, le démarrage suivant joint l'ordinateur.</summary>
    [UnixPowerShellFact]
    public void Without_the_name_of_FOG_the_next_start_joins()
    {
        using var root = new TempDirectory();
        var file = FogHost(root, "PC-COMPTA");

        var first = First(root, Settings(), ("NTL_MAC", "a4:bb:cc:01:02:03"));
        File.Delete(file);

        Assert.Contains(first, l => l.StartsWith("LOG|", StringComparison.Ordinal) && l.Contains(@"\Setup\ntlike-fog-host.txt", StringComparison.Ordinal));
        Assert.Contains(@"JOIN|UCA4BBCC010203|CORP\svc-join", Next(root, ("NTL_MAC", "a4:bb:cc:01:02:03")));
    }

    /// <summary>L'inscription de FOG donne souvent la seule adresse : ce n'est pas un nom choisi, il n'arrête rien.</summary>
    [UnixPowerShellFact]
    public void A_host_named_after_its_address_does_not_stop_a_strict_name()
    {
        using var root = new TempDirectory();
        FogHost(root, "a4bbcc010203");

        var output = First(root, Settings(), ("NTL_MAC", "a4:bb:cc:01:02:03"));

        Assert.Contains(@"JOIN|UCA4BBCC010203|CORP\svc-join", output);
        Assert.Contains("LOG|Warning|FOG nomme cet ordinateur a4bbcc010203, NTLike UCA4BBCC010203.", output);
    }

    /// <summary>Un nom tiré au hasard ne peut pas être celui de FOG : c'est FOG qui le donne, ou rien ne le compare.</summary>
    [UnixPowerShellTheory]
    [InlineData("PC-COMPTA", "PC-COMPTA")]
    [InlineData("a4bbcc010203", null)]
    public void A_random_strict_name_takes_the_one_of_FOG(string host, string? expected)
    {
        using var root = new TempDirectory();
        FogHost(root, host);

        var output = First(root, Settings(pattern: "PC-{RANDOM:6}"), ("NTL_MAC", "a4:bb:cc:01:02:03"));

        var name = Assert.Single(output, l => l.StartsWith("JOIN|", StringComparison.Ordinal)).Split('|')[1];
        Assert.Matches(expected ?? "^PC-[A-Z2-9]{6}$", name);
    }

    [UnixPowerShellTheory]
    [InlineData("", true, "LOG|Info|Aucun compte UCA4BBCC010203 dans le domaine : la jonction le crée.")]
    [InlineData("UCA4BBCC010203|" + ThisComputer + "|", true, "LOG|Info|Le compte UCA4BBCC010203 est celui de cet ordinateur : il est repris.")]
    [InlineData("UCA4BBCC010203||NTLike " + ThisComputer, true, "LOG|Info|Le compte UCA4BBCC010203 est celui de cet ordinateur : il est repris.")]
    [InlineData("UCA4BBCC010203||", true, "SAVED|16|")]
    [InlineData("UCA4BBCC010203||Accueil", true, "LOG|Warning|Le compte UCA4BBCC010203 existe, sans identifiant d'ordinateur : rien ne prouve à qui il appartient.")]
    [InlineData("UCA4BBCC010203|" + OtherComputer + "|", false, "LOG|Error|Jonction au domaine corp.contoso.local en attente : le compte UCA4BBCC010203 appartient à un autre ordinateur (" + OtherComputer + ").")]
    [InlineData("UCA4BBCC010203|00000000-0000-0000-0000-a4bbcc010203|", true, "LOG|Info|Le compte UCA4BBCC010203 est celui de cet ordinateur : il est repris.")]
    [InlineData("UCA4BBCC010203|00000000-0000-0000-0000-a4bbcc999999|", false, "LOG|Error|Jonction au domaine corp.contoso.local en attente : le compte UCA4BBCC010203 appartient à un autre ordinateur (A4BBCC999999).")]
    [InlineData("UCA4BBCC010203|00000000-0000-0000-0000-000000000000|", true, "LOG|Warning|Le compte UCA4BBCC010203 existe, sans identifiant d'ordinateur : rien ne prouve à qui il appartient.")]
    [InlineData("down", true, "LOG|Warning|Compte UCA4BBCC010203 non vérifié dans l'annuaire : annuaire injoignable")]
    public void An_account_of_another_computer_stops_the_join(string directory, bool joins, string line)
    {
        using var root = new TempDirectory();

        var output = First(root, Settings(check: true, ComputerNameFallback.OtherIdentifier), ("NTL_MAC", "a4:bb:cc:01:02:03"), ("NTL_AD", directory));

        Assert.Contains(line, output);
        Assert.Equal(joins, output.Any(l => l.StartsWith("JOIN|", StringComparison.Ordinal)));
        Assert.Equal(!joins, output.Any(l => l.StartsWith("TASK|", StringComparison.Ordinal)));
        Assert.Equal(joins, output.Contains("RENAME|UCA4BBCC010203"));
    }

    /// <summary>Un compte préparé dans WDS d'après l'adresse la garde : WDS retrouve l'ordinateur par elle.</summary>
    [UnixPowerShellTheory]
    [InlineData(ThisComputer)]
    [InlineData("")]
    public void The_address_written_by_WDS_stays_on_the_account(string smbios)
    {
        using var root = new TempDirectory();

        var output = First(root, Settings(check: true), ("NTL_MAC", "a4:bb:cc:01:02:03"), ("NTL_UUID", smbios), ("NTL_AD", "UCA4BBCC010203|00000000-0000-0000-0000-a4bbcc010203|"));

        Assert.Contains(@"JOIN|UCA4BBCC010203|CORP\svc-join", output);
        Assert.DoesNotContain(output, l => l.StartsWith("SAVED|", StringComparison.Ordinal));
        Assert.Contains("LOG|Info|Le compte UCA4BBCC010203 est celui de cet ordinateur : il est repris.", output);
    }

    [UnixPowerShellFact]
    public void The_identifier_goes_to_an_empty_description_when_the_account_may_not_write_the_other_attribute()
    {
        using var root = new TempDirectory();

        var written = First(root, Settings(check: true), ("NTL_MAC", "a4:bb:cc:01:02:03"), ("NTL_AD", "UCA4BBCC010203||"), ("NTL_AD_READONLY", "1"));
        var kept = First(root, Settings(check: true), ("NTL_MAC", "a4:bb:cc:01:02:03"), ("NTL_AD", "UCA4BBCC010203||Accueil"), ("NTL_AD_READONLY", "1"));

        Assert.Contains("SAVED|0|NTLike " + ThisComputer, written);
        Assert.Contains("LOG|Warning|L'identifiant de l'ordinateur n'a pas pu être noté sur le compte UCA4BBCC010203.", kept);
    }

    /// <summary>La redirection du flux d'erreur d'un programme arrêterait l'étape rejouée par Windows PowerShell 5.1 à la première ligne.</summary>
    [UnixPowerShellFact]
    public void The_waiting_step_leaves_the_error_stream_of_a_program_alone()
    {
        using var root = new TempDirectory();
        var probe = Path.Combine(root.FullName, "sonde.txt");
        var body = "& /bin/sh -c '[ \"$(readlink /proc/$$/fd/2)\" = \"$(readlink /proc/$PPID/fd/2)\" ] && echo intact > \"$0\"; echo secret; echo avertissement 1>&2' " + PowerShellLiteral.Quote(probe)
            + "\nWrite-Error 'secret' -ErrorAction Continue\n'secret'\nWrite-NtlikeLog -Message 'fin'";

        Execute(root, "function Write-NtlikeLog { param([string]$Message, [string]$Level = 'Info') Say \"LOG|$Level|$Message\" }\n"
            + $"$NtlikeRoot = {PowerShellLiteral.Quote(Path.Combine(root.FullName, "NTLike"))}\n$NtlikeLogDir = {PowerShellLiteral.Quote(root.FullName)}\n"
            + Resume + DomainJoinWait.Functions + $"\nRegister-NtlikeWait -Name 'DomainJoin' -Body {PowerShellLiteral.Quote(body)}\n", []);
        var output = Next(root);

        Assert.True(File.Exists(probe), string.Join('\n', output));
        Assert.DoesNotContain(output, l => l.Contains("secret", StringComparison.Ordinal));
        Assert.EndsWith("fin", File.ReadAllText(Path.Combine(root.FullName, "DomainJoin.log")).TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_scripts_are_windows_powershell_51()
    {
        ScriptChecks.AssertPowerShell40(DomainJoinScripts.PostSetupJoin(Settings(check: true)));
        ScriptChecks.AssertPowerShell40(DomainJoinScripts.RenameFromPattern(Settings().Pattern!, reboot: true));
        ScriptChecks.AssertPowerShell40(DomainJoinScripts.RenameFromPattern(Settings().Pattern!, reboot: false));
    }

    /// <summary>L'étape enregistrée se passe de la bibliothèque : ce que ses fonctions appellent est copié avec elles.</summary>
    [Fact]
    public void Functions_of_the_waiting_step_need_no_other()
    {
        var copied = CopiedFunctions();
        var known = Regex.Matches(DomainJoinWait.Functions, @"'function ([\w-]+) \{").Select(m => m.Groups[1].Value).Concat(copied.Keys).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("Get-NtlikeRegistryValue", copied.Keys);
        foreach (var function in copied.Values)
        {
            var calls = Regex.Matches(function, @"\b[A-Z][a-z]+-Ntlike\w+").Select(m => m.Value).Distinct();
            Assert.All(calls, call => Assert.Contains(call, known));
        }
    }

    /// <summary>Nom et texte des fonctions de la bibliothèque que l'étape en attente copie.</summary>
    internal static IReadOnlyDictionary<string, string> CopiedFunctions()
    {
        var text = DomainJoinWait.Functions;
        var start = text.IndexOf("foreach ($function in @(", StringComparison.Ordinal);
        var library = EmbeddedTemplates.ListFiles().Select(EmbeddedTemplates.NormalizeResourceName).Where(f => f.StartsWith("PostSetup.", StringComparison.Ordinal)).ToList();
        return Regex.Matches(text[start..text.IndexOf(")) {", start, StringComparison.Ordinal)], "'([\\w-]+)'").Select(m => m.Groups[1].Value)
            .ToDictionary(name => name, name => ScriptChecks.Function(library.Single(f => EmbeddedTemplates.ReadText(f).Contains("function " + name + " {", StringComparison.Ordinal)), name));
    }

    /// <summary>Toute jonction peut attendre le réseau ; l'annuaire et le nom de FOG ne sont lus que si le preset le demande.</summary>
    [Fact]
    public void Usual_settings_wait_for_the_network_only()
    {
        var script = DomainJoinScripts.PostSetupJoin(Settings(fallback: ComputerNameFallback.OtherIdentifier));

        Assert.Contains("Register-NtlikeWait -Name 'DomainJoin'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("FOG nomme cet ordinateur", script, StringComparison.Ordinal);
        Assert.DoesNotContain("DirectoryServices", script, StringComparison.Ordinal);
    }
}
