using Ntlike.Core.Domain;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>Nom calculé par un modèle, exécuté avec <c>pwsh</c> : les conditions de la post-installation portent sur le nom définitif du poste.</summary>
public sealed class ComputerNameRuntimeTests
{
    /// <summary>Poste simulé : nom provisoire, renommage en attente dans pending.txt, nom actif changé par un redémarrage.</summary>
    internal const string Computer = """
        $env:COMPUTERNAME = 'WIN-7Q2KD81LP0A'
        $TestPending = Join-Path $TestRoot 'pending.txt'
        if (($script:NtlikeScriptName -eq 'PostSetup') -and $Resume -and [System.IO.File]::Exists($TestPending)) { $env:COMPUTERNAME = [System.IO.File]::ReadAllText($TestPending) }
        function Get-TestPending { if ([System.IO.File]::Exists($TestPending)) { return [System.IO.File]::ReadAllText($TestPending) } return $env:COMPUTERNAME }
        function Get-NtlikeRegistryValue {
            param([string]$Key, $Name, [int]$View = 64)
            if ($Key -like '*\Control\ComputerName\ComputerName') { return @{ Exists = $true; Data = (Get-TestPending) } }
            return $null
        }
        function Get-ItemProperty {
            param([string]$Path, [string]$Name)
            if ($Path -like '*\ActiveComputerName') { return [pscustomobject]@{ ComputerName = $env:COMPUTERNAME } }
            return [pscustomobject]@{ ComputerName = (Get-TestPending) }
        }
        function Get-CimInstance {
            param([string]$ClassName, [string]$Filter, $ErrorAction)
            switch ($ClassName) {
                'Win32_ComputerSystem' { [pscustomobject]@{ PartOfDomain = $false; Domain = 'WORKGROUP' } }
                'Win32_BIOS' { [pscustomobject]@{ SerialNumber = '5CG1ABCDEF' } }
            }
        }
        function Rename-Computer {
            param([string]$NewName, [switch]$Force, $ErrorAction)
            $flag = Join-Path $TestRoot 'rename-fails.txt'
            if ([System.IO.File]::Exists($flag)) { [System.IO.File]::Delete($flag); throw 'renommage refusé' }
            Write-NtlikeLog -Message "RENAME $NewName"
            [System.IO.File]::WriteAllText($TestPending, $NewName)
        }
        function Wait-NtlikeNetwork { param([int]$TimeoutSeconds) return $true }
        function Resolve-DnsName { throw 'introuvable' }
        function Start-Sleep { }
        function Add-Computer { param($DomainName, $Credential, $Options, $OUPath, [switch]$Force, $ErrorAction)
            Write-NtlikeLog -Message "JOIN $(Get-TestPending)"
            if (Get-NtlikeLogonValue -Name 'AutoAdminLogon') {
                # Windows peut arrêter l'ouverture automatique et proposer le domaine joint.
                Set-NtlikeLogonValue -Name 'AutoAdminLogon' -Value '0'
                Set-NtlikeLogonValue -Name 'DefaultPassword' -Value $null
                Set-NtlikeLogonValue -Name 'DefaultDomainName' -Value 'CORP'
            }
        }
        """;

    [Theory]
    [InlineData(DomainJoinMode.None)]
    [InlineData(DomainJoinMode.PostSetup)]
    public void Conditions_use_the_name_that_the_computer_is_about_to_take(DomainJoinMode mode)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(mode, "COMPTA-{SERIAL:6}");

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        var steps = sandbox.Steps();
        Assert.Contains(("Script 01 : Sage", "Succeeded"), steps);
        Assert.Contains(("Script 02 : Provisoire", "Skipped"), steps);
        var log = sandbox.Log();
        Assert.Contains("Ignoré, condition non remplie : nom COMPTA-ABCDEF.", log);
        Assert.True(IndexOf(log, "RENAME COMPTA-ABCDEF") < IndexOf(log, ">>> Script 01 : Sage"));
        if (mode == DomainJoinMode.PostSetup)
        {
            Assert.Contains("JOIN COMPTA-ABCDEF", log);
        }
    }

    [Fact]
    public void The_join_keeps_the_random_name_chosen_before_a_restart()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(DomainJoinMode.PostSetup, "COMPTA-{RANDOM:6}", RestartBehavior.Always);

        var runs = sandbox.RunWithRestarts();

        Assert.Equal(2, runs.Count);
        var log = sandbox.Log();
        var renamed = Assert.Single(log.Split('\n'), l => l.Contains("RENAME ", StringComparison.Ordinal)).Split("RENAME ")[1].Trim();
        Assert.Contains("JOIN " + renamed, log);
    }

    [Fact]
    public void The_join_keeps_the_automatic_logon()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(DomainJoinMode.PostSetup, "COMPTA-{SERIAL:6}");
        const string Password = "Ouverture!2026";
        foreach (var (name, value) in new[] { ("AutoAdminLogon", "1"), ("AutoLogonCount", "2"), ("DefaultUserName", "Testeur"), ("DefaultDomainName", "WIN-7Q2KD81LP0A"), ("DefaultPassword", Password) })
        {
            sandbox.SetWinlogon(name, value);
        }

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        Assert.Contains("JOIN COMPTA-ABCDEF", sandbox.Log());
        Assert.Contains("Ouverture de session automatique remise en place.", sandbox.Log());
        Assert.Equal(("1", "2", "."), (sandbox.Winlogon("AutoAdminLogon"), sandbox.Winlogon("AutoLogonCount"), sandbox.Winlogon("DefaultDomainName")));
        Assert.Equal(Password, sandbox.Winlogon("DefaultPassword"));
        Assert.All(sandbox.AllLogs(), log => Assert.DoesNotContain(Password, log));
    }

    [Fact]
    public void The_join_renames_the_computer_when_the_first_attempt_failed()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(DomainJoinMode.PostSetup, "COMPTA-{SERIAL:6}");
        File.WriteAllText(Path.Combine(sandbox.Root, "rename-fails.txt"), string.Empty);

        sandbox.Run();

        var log = sandbox.Log();
        Assert.True(IndexOf(log, "renommage refusé") < IndexOf(log, "RENAME COMPTA-ABCDEF"));
        Assert.Contains("JOIN COMPTA-ABCDEF", log);
    }

    /// <summary>Nom saisi que Windows n'a pas pris : renommé avant les logiciels, puis un redémarrage ; déjà en service, rien à faire.</summary>
    [Theory]
    [InlineData("name=COMPTA-7", "RENAME COMPTA-7", true)]
    [InlineData("name=win-7q2kd81lp0a", null, false)]
    public void The_name_typed_during_the_installation_is_given_at_the_first_start(string answer, string? renamed, bool restarts)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = CreateAsked(answer);

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        var log = sandbox.Log();
        Assert.Equal(renamed is not null, log.Contains("RENAME ", StringComparison.Ordinal));
        Assert.Contains((renamed is null ? "Script 02 : Provisoire" : "Script 01 : Sage", "Succeeded"), sandbox.Steps());
        Assert.Equal(restarts, log.Contains("demandé : True", StringComparison.Ordinal));
        if (renamed is not null)
        {
            Assert.True(IndexOf(log, renamed) < IndexOf(log, ">>> Script 01 : Sage"));
        }
    }

    [Fact]
    public void A_question_that_could_not_be_asked_is_a_failed_step()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = CreateAsked("error=console sans clavier");

        sandbox.Run();

        Assert.Contains(("Nom de l'ordinateur", "Failed"), sandbox.Steps().Select(s => (s.Item1.Split(" : ")[^1], s.Item2)));
        Assert.Contains("nom non demandé, WIN-7Q2KD81LP0A gardé : console sans clavier", sandbox.Log(), StringComparison.Ordinal);
        Assert.DoesNotContain("RENAME ", sandbox.Log(), StringComparison.Ordinal);
    }

    private static PostSetupSandbox CreateAsked(string answer)
    {
        var context = Context(NewPreset(p =>
        {
            p.PostSetup.WaitForNetwork = false;
            p.PostSetup.CleanupAnswerFiles = false;
            p.PostSetup.RebootWhenDone = false;
            p.Unattend.Enabled = true;
            p.Unattend.ComputerNameMode = ComputerNameMode.Prompt;
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Sage", Content = "Write-Output ok", Conditions = new DeploymentConditions { ComputerNames = ["COMPTA-*"] } });
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Provisoire", Content = "Write-Output ok", Conditions = new DeploymentConditions { ComputerNames = ["WIN-*"] } });
        }));
        _ = DomainPlanner.ApplyOffline(context).ToList();
        var sandbox = new PostSetupSandbox(context, Computer);
        sandbox.Write(@"State\ComputerName.txt", answer + "\r\nclone=\r\n");
        return sandbox;
    }

    private static PostSetupSandbox Create(DomainJoinMode mode, string pattern, RestartBehavior restart = RestartBehavior.AtEnd)
    {
        var context = Context(NewPreset(p =>
        {
            p.PostSetup.WaitForNetwork = false;
            p.PostSetup.CleanupAnswerFiles = false;
            p.PostSetup.RebootWhenDone = false;
            p.Unattend.Enabled = true;
            p.Unattend.ComputerNameMode = ComputerNameMode.Pattern;
            p.Unattend.ComputerName = pattern;
            p.Domain = new DomainJoinOptions { Mode = mode, Domain = "corp.contoso.local", Username = "svc-join", CredentialDomain = "CORP", Password = SecretValue.FromPlain(Secret) };
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Sage", Content = "Write-Output ok", RestartAfter = restart, Conditions = new DeploymentConditions { ComputerNames = ["COMPTA-*"] } });
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Provisoire", Content = "Write-Output ok", Conditions = new DeploymentConditions { ComputerNames = ["WIN-*"] } });
        }));
        _ = DomainPlanner.ApplyOffline(context).ToList();
        return new PostSetupSandbox(context, Computer);
    }
}
