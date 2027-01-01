using Ntlike.Core.Catalog;
using Ntlike.Core.Domain;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Domain;

/// <summary>
/// Comportement de l'extrait de jonction après l'installation, exécuté par <c>pwsh</c> avec des commandes simulées : noms,
/// comptes existants (2224, 2732), erreurs définitives et nouvelles tentatives, sans dépendance à la langue de Windows.
/// </summary>
public sealed class DomainJoinScriptTests
{
    private const string Password = "J0in'Secret!";

    /// <summary>
    /// Commandes de Windows et fonctions de PostSetup.ps1 simulées. <c>$failures</c> : code d'erreur de chaque jonction
    /// successive (0 = succès) ; <c>$machine</c> : état du poste ; <c>NTL_TEST_LOG_CODE</c> : code écrit par Windows dans
    /// netsetup.log, le message ne donnant alors qu'un texte inconnu.
    /// </summary>
    private const string Mocks = """
        $ErrorActionPreference = 'Stop'
        $testFolder = Join-Path ([System.IO.Path]::GetTempPath()) ('ntl-join-' + [guid]::NewGuid().ToString('N'))
        $env:SystemRoot = $testFolder
        $null = New-Item -ItemType Directory -Path (Join-Path $env:SystemRoot 'debug') -Force
        $NtlikeRoot = Join-Path $env:SystemRoot 'NTLike'
        $NtlikeLogDir = $env:SystemRoot
        $machine = @{ PartOfDomain = $false; Domain = 'WORKGROUP'; Active = 'DESKTOP-A1B2C3D'; Pending = 'DESKTOP-A1B2C3D' }
        $script:joins = 0
        function Write-NtlikeLog { param([string]$Message, [string]$Level = 'Info') Write-Output "LOG|$Level|$Message" }
        function Wait-NtlikeNetwork { param([int]$TimeoutSeconds) return $true }
        function Request-NtlikeReboot { Write-Output 'REBOOT' }
        function Get-NtlikeAutoLogon { return $null }
        function Restore-NtlikeAutoLogon { param($Previous) }
        function Set-NtlikeStepStatus { param([string]$Status, [string]$Message) Write-Output "STEP|$Status|$Message" }
        function Start-Sleep { param([int]$Seconds) Write-Output "SLEEP|$Seconds" }
        function Get-CimInstance { param([string]$ClassName) [pscustomobject]@{ PartOfDomain = $machine.PartOfDomain; Domain = $machine.Domain } }
        function Get-ItemProperty {
            param([string]$Path, [string]$Name)
            if ($Path -like '*\ActiveComputerName') { return [pscustomobject]@{ ComputerName = $machine.Active } }
            return [pscustomobject]@{ ComputerName = $machine.Pending }
        }
        function Resolve-DnsName {
            param([string]$Name, [string]$Type, [switch]$DnsOnly, $ErrorAction)
            throw "Nom introuvable : $Name"
        }
        function Rename-Computer {
            param([string]$NewName, [switch]$Force, $ErrorAction)
            if ($env:NTL_TEST_RENAME_FAILS) { throw 'renommage refusé' }
            Write-Output "RENAME|$NewName"
            $machine.Pending = $NewName
        }
        function Add-NtlikeAdministrator { param([string]$Member) [Console]::Out.WriteLine("ADMIN|$Member"); return $true }
        function Add-Computer {
            param([string]$DomainName, [pscredential]$Credential, [string[]]$Options, [string]$OUPath, [switch]$Force, $ErrorAction)
            $code = 0
            if ($script:joins -lt $failures.Count) { $code = $failures[$script:joins] }
            $script:joins++
            Write-Output "JOIN|$($Options -join '+')|$OUPath|$($machine.Pending)"
            if ($code -eq 0) { return }
            $text = [System.ComponentModel.Win32Exception]::new([int]$code).Message
            if ($env:NTL_TEST_LOG_CODE) {
                $text = 'texte inconnu'
                Add-Content -LiteralPath (Join-Path $env:SystemRoot 'debug/netsetup.log') -Value "12/22/2026 10:00:00:000 NetpDoDomainJoin: status: 0x$($code.ToString('x'))"
            }
            throw [System.InvalidOperationException]::new("L'ordinateur n'a pas pu joindre le domaine, message d'erreur : $text")
        }

        """;

    private static PostSetupJoinSettings Settings(ComputerNameMode mode = ComputerNameMode.Fixed, string? name = "PC-0042") => new(
        "corp.contoso.local",
        @"CORP\svc-join",
        Password,
        "OU=Postes,DC=corp,DC=contoso,DC=local",
        mode,
        name,
        RetryCount: 3,
        RetryDelaySeconds: 20,
        NetworkTimeoutSeconds: 300,
        [@"CORP\Support"],
        Reboot: true);

    private static IReadOnlyList<string> Run(PostSetupJoinSettings settings, string failures, string setup = "", IReadOnlyDictionary<string, string>? environment = null, string afterJoin = "")
    {
        var script = Mocks
            + "$failures = @(" + failures + ")\r\n" + setup + "\r\n"
            + "try {\r\n" + DomainJoinScripts.PostSetupJoin(settings) + afterJoin + "Write-Output 'FIN'\r\n}\r\n"
            + "catch { Write-Output \"THROW|$($_.Exception.Message)\" }\r\n"
            + "finally { Remove-Item -LiteralPath $testFolder -Recurse -Force }\r\n";
        var run = PowerShellRunner.Run(script, environment);
        Assert.True(run.ExitCode == 0, run.StandardError + run.StandardOutput);
        Assert.DoesNotContain(Password, run.StandardOutput, StringComparison.Ordinal);
        return run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>Juste après la jonction, Windows ne résout pas toujours les noms du domaine : une tâche réessaie après le redémarrage.</summary>
    [Fact]
    public void Administrators_that_the_domain_does_not_resolve_yet_are_added_after_the_restart()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        const string Setup = """
            $NtlikeRoot = Join-Path $env:SystemRoot 'NTLike'
            $NtlikeLogDir = Join-Path $env:SystemRoot 'logs'
            $null = New-Item -ItemType Directory -Path (Join-Path $NtlikeRoot 'Scripts'), $NtlikeLogDir -Force
            function Get-NtlikeSystemAccountName { return 'SYSTEM' }
            function New-ScheduledTaskAction { param($Execute, $Argument) return $Argument }
            function New-ScheduledTaskTrigger { param([switch]$AtStartup) return [pscustomobject]@{ EndBoundary = '' } }
            function New-ScheduledTaskPrincipal { param($UserId, $LogonType, $RunLevel) return $UserId }
            function New-ScheduledTaskSettingsSet { param([switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries, $MultipleInstances, $DeleteExpiredTaskAfter) }
            function Register-ScheduledTask { param($TaskName, $TaskPath, $Action, $Trigger, $Principal, $Settings, [switch]$Force) [Console]::Out.WriteLine("TASK|$TaskPath$TaskName|$Principal|$($Trigger.EndBoundary -ne '')") }
            function Unregister-ScheduledTask { param($TaskName, $TaskPath, [switch]$Confirm) Write-Output "END|$TaskPath$TaskName" }
            $script:NtlikeUtf8Bom = New-Object System.Text.UTF8Encoding($true)
            $script:resolved = $false
            function Add-NtlikeAdministrator { param([string]$Member)
                if (-not $script:resolved) { throw "$Member introuvable" }
                [Console]::Out.WriteLine("ADMIN|$Member"); return $true }
            """;
        const string AfterRestart = """
            $retry = Join-Path $NtlikeRoot 'Scripts/LocalAdministrators.ps1'
            if (-not (Test-Path -LiteralPath $retry)) { $retry = Join-Path $NtlikeRoot 'Scripts\LocalAdministrators.ps1' }
            $errors = $null
            $null = [System.Management.Automation.Language.Parser]::ParseFile($retry, [ref]$null, [ref]$errors)
            Write-Output "SYNTAX|$($errors.Count)"
            function Start-Sleep { param([int]$Seconds) $script:resolved = $true }
            $log = Join-Path $NtlikeLogDir 'admins.log'
            . $retry -LogPath $log
            Write-Output "LEFT|$(Test-Path -LiteralPath $retry)"
            Get-Content -LiteralPath $log | ForEach-Object { Write-Output "LOGFILE|$($_.Substring(20))" }

            """;

        var library = EmbeddedTemplates.ReadText("PostSetup/Maintenance.ps1").TrimStart('\uFEFF');
        library = library[library.IndexOf("function Register-NtlikeAdministratorRetry", StringComparison.Ordinal)..library.IndexOf("function Unregister-NtlikeDeferredTask", StringComparison.Ordinal)];
        var output = Run(Settings(), "0", ScriptChecks.Function("PostSetup/Common.ps1", "ConvertTo-NtlikeQuoted") + library + Setup, afterJoin: AfterRestart);

        Assert.Contains(@"LOG|Warning|Impossible d'ajouter CORP\Support aux administrateurs locaux : CORP\Support introuvable", output);
        Assert.Equal(
            [@"TASK|\NTLike\LocalAdministrators|SYSTEM|True", "SYNTAX|0", @"ADMIN|CORP\Support", @"END|\NTLike\LocalAdministrators", "LEFT|False", @"LOGFILE|CORP\Support ajouté aux administrateurs locaux."],
            output.Where(l => l.Split('|')[0] is "TASK" or "SYNTAX" or "ADMIN" or "END" or "LEFT" or "LOGFILE"));
    }

    /// <summary>
    /// Le module LocalAccounts n'existe pas avant PowerShell 5.1 : le compte est ajouté par ADSI, sous son SID, au groupe trouvé par le sien.
    /// </summary>
    [Theory]
    [InlineData(0, @"WinNT://./Administrateurs,group|WinNT://S-1-5-21-1-2-3-1104", "True")]
    [InlineData(unchecked((int)0x80070562), @"WinNT://./Administrateurs,group|WinNT://S-1-5-21-1-2-3-1104", "False")]
    [InlineData(unchecked((int)0x80070005), @"WinNT://./Administrateurs,group|WinNT://S-1-5-21-1-2-3-1104", "refus")]
    public void Administrators_are_added_without_the_LocalAccounts_module(int code, string call, string result)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var script = $$"""
            $ErrorActionPreference = 'Stop'
            Add-Type -TypeDefinition 'public class Groupe { public int Code; public string Path; public Groupe psbase { get { return this; } } public object Invoke(string m, string p) { System.Console.WriteLine(Path + "|" + p); if (Code != 0) { throw new System.Reflection.TargetInvocationException(new System.Runtime.InteropServices.COMException("refus", Code)); } return null; } }'
            function New-Object { param([string]$TypeName, [object[]]$ArgumentList)
                $value = [string]$ArgumentList[0]
                if ($TypeName -eq 'System.DirectoryServices.DirectoryEntry') { $entry = [Groupe]@{ Code = {{code}}; Path = $value }; return $entry }
                $answer = @{ 'S-1-5-32-544' = 'VORDEFINIERT\Administrateurs'; 'CORP\Support' = 'S-1-5-21-1-2-3-1104' }[$value]
                $found = [pscustomobject]@{ Value = $answer }
                $found | Add-Member -MemberType ScriptMethod -Name Translate -Value { param($type) return $this }
                return $found
            }

            """
            + ScriptChecks.Function("PostSetup/Maintenance.ps1", "Add-NtlikeAdministrator")
            + "try { Write-Output (Add-NtlikeAdministrator -Member 'CORP\\Support') } catch { Write-Output $_.Exception.GetBaseException().Message }\n";
        var run = PowerShellRunner.Run(script);

        Assert.True(run.ExitCode == 0, run.StandardError + run.StandardOutput);
        Assert.Equal([call, result], run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>PowerShell ferme aussi une chaîne sur les apostrophes typographiques.</summary>
    [Fact]
    public void Quoted_values_come_back_unchanged()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        const string Value = "l'été ‘a’ ‚b‛ $x";
        var run = PowerShellRunner.Run(ScriptChecks.Function("PostSetup/Common.ps1", "ConvertTo-NtlikeQuoted") + "$v = " + PowerShellLiteral.Quote(Value) + "\nWrite-Output ((& ([scriptblock]::Create((ConvertTo-NtlikeQuoted -Text $v)))) -ceq $v)\n");

        Assert.Equal("True", run.StandardOutput.Trim());
    }

    private static IEnumerable<string> Joins(IEnumerable<string> output) => output.Where(l => l.StartsWith("JOIN|", StringComparison.Ordinal));

    [Fact]
    public void The_computer_is_renamed_first_and_joins_once_under_its_final_name()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var output = Run(Settings(), "0");

        Assert.Equal(
            ["RENAME|PC-0042", "JOIN|JoinWithNewName+AccountCreate|OU=Postes,DC=corp,DC=contoso,DC=local|PC-0042", @"ADMIN|CORP\Support", "REBOOT", "FIN"],
            output.Where(l => !l.StartsWith("LOG|", StringComparison.Ordinal) && !l.StartsWith("SLEEP|", StringComparison.Ordinal)));
        Assert.Contains("LOG|Info|Poste joint au domaine corp.contoso.local.", output);
    }

    [Theory]
    [InlineData("$machine.Pending = 'PC-0042'", "PC-0042")]
    [InlineData("$machine.PartOfDomain = $true; $machine.Domain = 'ancien.local'", "DESKTOP-A1B2C3D")]
    public void The_computer_is_not_renamed_twice_nor_while_it_belongs_to_another_domain(string setup, string joinedAs)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var output = Run(Settings(), "0", setup);

        Assert.DoesNotContain(output, l => l.StartsWith("RENAME|", StringComparison.Ordinal));
        Assert.EndsWith("|" + joinedAs, Assert.Single(Joins(output)), StringComparison.Ordinal);
    }

    /// <summary>Le nom saisi pendant l'installation, ou celui du poste si la question n'a pas eu de réponse.</summary>
    [Theory]
    [InlineData("name=PC-SAISI", "RENAME|PC-SAISI", "PC-SAISI")]
    [InlineData("error=console sans clavier", null, "DESKTOP-A1B2C3D")]
    [InlineData(null, null, "DESKTOP-A1B2C3D")]
    public void The_computer_joins_under_the_name_typed_during_the_installation(string? answer, string? renamed, string joinedAs)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var setup = "$NtlikeRoot = Join-Path $env:SystemRoot 'NTLike'"
            + (answer is null ? string.Empty : $"\n$null = New-Item -ItemType Directory -Path (Join-Path $NtlikeRoot 'State') -Force\n[System.IO.File]::WriteAllLines((Join-Path $NtlikeRoot 'State/ComputerName.txt'), [string[]]@('{answer}', 'clone='))");
        var output = Run(Settings(ComputerNameMode.Prompt, null), string.Empty, setup);

        Assert.Equal(renamed, output.SingleOrDefault(l => l.StartsWith("RENAME|", StringComparison.Ordinal)));
        Assert.EndsWith("|" + joinedAs, Assert.Single(Joins(output)), StringComparison.Ordinal);
    }

    /// <summary>
    /// Compte créé d'avance : Windows a joint le domaine avant le premier démarrage. Un autre nom que celui saisi est un échec de l'étape,
    /// et l'ordinateur n'est pas renommé. Ailleurs, un membre d'un domaine qui porte un autre nom n'est que signalé.
    /// </summary>
    [Theory]
    [InlineData(true, true, "PC-SAISI", "LOG|Info|L'ordinateur porte le nom saisi : PC-SAISI.")]
    [InlineData(true, true, "WIN-ABCDEF", "THROW|l'ordinateur est membre du domaine corp.contoso.local sous le nom WIN-ABCDEF : il n'est pas renommé PC-SAISI")]
    [InlineData(true, false, "WIN-ABCDEF", "RENAME|PC-SAISI|LOG|Info|Ordinateur renommé PC-SAISI (effectif après le redémarrage).|REBOOT")]
    [InlineData(false, true, "WIN-ABCDEF", "LOG|Warning|L'ordinateur est membre du domaine corp.contoso.local : il n'est pas renommé PC-SAISI.")]
    public void The_typed_name_is_compared_with_the_one_in_use(bool joinsDuringSetup, bool isMember, string name, string expected)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var run = PowerShellRunner.Run(Mocks + $$"""
            $NtlikeRoot = Join-Path $env:SystemRoot 'NTLike'
            $null = New-Item -ItemType Directory -Path (Join-Path $NtlikeRoot 'State') -Force
            [System.IO.File]::WriteAllLines((Join-Path $NtlikeRoot 'State/ComputerName.txt'), [string[]]@('name=PC-SAISI', 'clone='))
            $machine.PartOfDomain = ${{isMember}}; $machine.Domain = 'corp.contoso.local'; $machine.Active = '{{name}}'; $machine.Pending = '{{name}}'
            try {
            {{DomainJoinScripts.RenameFromAnswer(reboot: true, joinsDuringSetup)}}
            }
            catch { Write-Output "THROW|$($_.Exception.Message)" }
            finally { Remove-Item -LiteralPath $env:SystemRoot -Recurse -Force }
            """);

        Assert.True(run.ExitCode == 0, run.StandardError + run.StandardOutput);
        Assert.Equal(expected, string.Join('|', run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
    }

    [Fact]
    public void A_member_of_the_domain_is_left_alone()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var output = Run(Settings(), "0", "$machine.PartOfDomain = $true; $machine.Domain = 'CORP.contoso.local'");

        Assert.Equal(["LOG|Info|Le poste est déjà membre du domaine CORP.contoso.local : jonction ignorée.", "FIN"], output);
    }

    [Fact]
    public void A_failed_rename_stops_the_join_and_is_explained()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var output = Run(Settings(), "0", environment: new Dictionary<string, string> { ["NTL_TEST_RENAME_FAILS"] = "1" });

        Assert.Empty(Joins(output));
        Assert.Contains(output, l => l.StartsWith("LOG|Error|Le poste ne peut pas être renommé PC-0042", StringComparison.Ordinal) && l.Contains("renommage refusé", StringComparison.Ordinal));
        Assert.Contains("THROW|renommage refusé", output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_blocked_account_reuse_is_never_retried_and_is_explained(bool codeOnlyInWindowsLog)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var output = Run(Settings(), "2732, 0", environment: codeOnlyInWindowsLog ? new Dictionary<string, string> { ["NTL_TEST_LOG_CODE"] = "1" } : null);

        Assert.Single(Joins(output));
        Assert.Contains("LOG|Error|" + DomainJoinScripts.AccountReuseExplanation, output);
        Assert.Contains(output, l => l.StartsWith("THROW|Jonction au domaine corp.contoso.local impossible", StringComparison.Ordinal));
        Assert.Contains(output, l => l.StartsWith("LOG|Error|", StringComparison.Ordinal) && l.Contains("netsetup.log", StringComparison.Ordinal));
        Assert.DoesNotContain("REBOOT", output);
        Assert.DoesNotContain(output, l => l.StartsWith("ADMIN|", StringComparison.Ordinal));
    }

    [Fact]
    public void An_existing_account_is_retried_once_without_creation_nor_unit()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var reused = Run(Settings(), "2224, 0");
        var blocked = Run(Settings(), "2224, 2732, 0");
        var stubborn = Run(Settings(), "2224, 2224, 2224, 2224, 2224, 2224");

        Assert.Equal(["JOIN|JoinWithNewName+AccountCreate|OU=Postes,DC=corp,DC=contoso,DC=local|PC-0042", "JOIN|JoinWithNewName||PC-0042"], Joins(reused));
        Assert.Contains("REBOOT", reused);
        Assert.Equal(2, Joins(blocked).Count());
        Assert.Contains("LOG|Error|" + DomainJoinScripts.AccountReuseExplanation, blocked);

        // La tentative sans création n'est pas décomptée ; ensuite, les tentatives restantes sont faites comme pour toute autre erreur.
        Assert.Equal(4, Joins(stubborn).Count());
        Assert.Contains(stubborn, l => l.StartsWith("THROW|", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1326)]
    [InlineData(1330)]
    [InlineData(1331)]
    [InlineData(1907)]
    [InlineData(1909)]
    [InlineData(8557)]
    public void Errors_that_a_retry_cannot_fix_stop_the_join(int code)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var output = Run(Settings(), code + ", 0");

        Assert.Single(Joins(output));
        Assert.Contains("LOG|Error|" + DomainJoinScripts.FinalJoinErrors.Single(e => e.Code == code).Explanation, output);
    }

    [Fact]
    public void Transient_errors_are_retried_after_a_delay()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var recovered = Run(Settings(), "1355, 1722, 0");
        var failed = Run(Settings(), "1355, 1355, 1355, 0");

        Assert.Equal(3, Joins(recovered).Count());
        Assert.All(Joins(recovered), l => Assert.Contains("+AccountCreate|OU=Postes", l, StringComparison.Ordinal));
        Assert.Contains("REBOOT", recovered);
        Assert.Equal(3, Joins(failed).Count());
        Assert.Contains("LOG|Error|Jonction au domaine corp.contoso.local en attente : aucun contrôleur de domaine joignable (code 1355).", failed);

        // Ce Windows simulé n'a pas de planificateur de tâches : DomainJoinWaitTests essaie la suite.
        Assert.Contains(failed, l => l.StartsWith("THROW|", StringComparison.Ordinal));

        // Deux attentes entre les recherches de contrôleur, puis deux entre les trois jonctions.
        Assert.Equal(4, failed.Count(l => l == "SLEEP|20"));
    }

    [Fact]
    public void An_unreachable_controller_does_not_prevent_the_join()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        // Nom de plus de 255 caractères : refusé avant toute requête DNS (test sans réseau).
        const string Dns = """
            function Resolve-DnsName {
                param([string]$Name, [string]$Type, [switch]$DnsOnly, $ErrorAction)
                [pscustomobject]@{ Type = 'A'; Priority = 0; NameTarget = $null }
                [pscustomobject]@{ Type = 'SRV'; Priority = 10; NameTarget = 'x' * 300 }
            }
            """;

        var output = Run(Settings(ComputerNameMode.Random, null), "0", Dns);

        Assert.Contains(output, l => l.StartsWith("LOG|Warning|Aucun contrôleur de domaine testé ne répond", StringComparison.Ordinal));
        Assert.DoesNotContain(output, l => l.StartsWith("SLEEP|", StringComparison.Ordinal));
        Assert.Single(Joins(output));
        Assert.Contains("FIN", output);
    }

    [Fact]
    public void Controllers_are_listed_by_priority_and_ports_are_tested_without_any_tool()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        const string Script = """
            function Resolve-DnsName {
                param([string]$Name, [string]$Type, [switch]$DnsOnly, $ErrorAction)
                [pscustomobject]@{ Type = 'SRV'; Priority = 10; NameTarget = 'dc2.corp.contoso.local.' }
                [pscustomobject]@{ Type = 'SOA'; Priority = 0; NameTarget = 'autre' }
                [pscustomobject]@{ Type = 'SRV'; Priority = 0; NameTarget = "dc1.$Name.$Type" }
            }
            Write-Output ((Get-NtlikeDomainController -DomainName 'corp.contoso.local') -join ' ')
            $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
            $listener.Start()
            $port = $listener.LocalEndpoint.Port
            Write-Output "ouvert=$(Test-NtlikeTcpPort -HostName '127.0.0.1' -Port $port)"
            $listener.Stop()
            Write-Output "ferme=$(Test-NtlikeTcpPort -HostName '127.0.0.1' -Port $port)"
            Write-Output "inconnu=$(Test-NtlikeTcpPort -HostName ('x' * 300) -Port 389)"
            """;

        var run = PowerShellRunner.Run(DomainJoinScripts.JoinFunctions + "\r\n" + Script);

        Assert.True(run.ExitCode == 0, run.StandardError);
        Assert.Equal(
            ["dc1._ldap._tcp.dc._msdcs.corp.contoso.local.SRV dc2.corp.contoso.local", "ouvert=True", "ferme=False", "inconnu=False"],
            run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Fact]
    public void The_error_code_comes_from_the_message_or_from_the_new_lines_of_the_windows_log()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        const string Script = """
            $log = Join-Path ([System.IO.Path]::GetTempPath()) ('ntl-netsetup-' + [guid]::NewGuid().ToString('N') + '.log')
            try {
                Write-Output "absent=$(Get-NtlikeJoinErrorCode -Message 'x' -KnownCodes 2224, 2732 -LogPath $log -LogOffset 0)"
                Set-Content -LiteralPath $log -Value 'NetpDoDomainJoin: status: 0x8b0'
                $offset = (Get-Item -LiteralPath $log).Length
                Write-Output "ancien=$(Get-NtlikeJoinErrorCode -Message 'x' -KnownCodes 2224, 2732 -LogPath $log -LogOffset $offset)"
                Add-Content -LiteralPath $log -Value 'NetpDoDomainJoin: status: 0x54b', 'NetpProvisionComputerAccount: LDAP creation failed: 0x5', 'NetpDoDomainJoin: status: 0xaac'
                Write-Output "nouveau=$(Get-NtlikeJoinErrorCode -Message 'x' -KnownCodes 2224, 2732 -LogPath $log -LogOffset $offset)"
                Write-Output "remplace=$(Get-NtlikeJoinErrorCode -Message 'x' -KnownCodes 2224, 2732 -LogPath $log -LogOffset 100000)"
                $text = [System.ComponentModel.Win32Exception]::new(2224).Message
                Write-Output "message=$(Get-NtlikeJoinErrorCode -Message "avant $text après" -KnownCodes 2732, 2224 -LogPath $log -LogOffset 0)"
            }
            finally { Remove-Item -LiteralPath $log -Force }
            """;

        var run = PowerShellRunner.Run(DomainJoinScripts.JoinFunctions + "\r\n" + Script);

        Assert.True(run.ExitCode == 0, run.StandardError);
        Assert.Equal(
            ["absent=0", "ancien=0", "nouveau=2732", "remplace=2732", "message=2224"],
            run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Fact]
    public void The_reuse_explanation_lists_the_documented_conditions_and_never_calls_ownership_sufficient()
    {
        var text = DomainJoinScripts.AccountReuseExplanation;

        Assert.Contains("0xaac", text, StringComparison.Ordinal);
        Assert.Contains("a lui-même créé ce compte", text, StringComparison.Ordinal);
        Assert.Contains("Admins du domaine, Administrateurs de l'entreprise ou Administrateurs", text, StringComparison.Ordinal);
        Assert.Contains("Domain controller: Allow computer account re-use during domain join", text, StringComparison.Ordinal);
        Assert.Contains("Être propriétaire du compte ne suffit pas", text, StringComparison.Ordinal);
        Assert.Equal(2732, DomainJoinScripts.FinalJoinErrors[0].Code);
        Assert.DoesNotContain(DomainJoinScripts.FinalJoinErrors, e => e.Code == DomainJoinScripts.AccountExistsError);
    }

    [Theory]
    [InlineData(ComputerNameMode.Fixed, "PC-0042")]
    [InlineData(ComputerNameMode.Pattern, "PC-{SERIAL:6}")]
    [InlineData(ComputerNameMode.Random, null)]
    [InlineData(ComputerNameMode.Prompt, null)]
    public void The_script_reads_no_localized_tool_output_and_does_not_trigger_automatic_logging(ComputerNameMode mode, string? name)
    {
        var script = DomainJoinScripts.PostSetupJoin(Settings(mode, name));

        ScriptChecks.AssertPowerShell40(script);
        ScriptChecks.AssertNoAutomaticScriptLogging(script);
        Assert.DoesNotMatch(@"(?i)\b(nltest|netdom|net|ping|nslookup|ipconfig)(\.exe)?\s", script);
        Assert.Equal(script.Split('\n').Length, script.Split("\r\n").Length);
    }
}
