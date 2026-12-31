using System.Globalization;
using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Media.Usb;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.SecureBoot;

/// <summary>
/// Étapes de Microsoft sur un ordinateur simulé : le micrologiciel est un dossier, la tâche de Windows une doublure qui suit KB5025885 (gestionnaire de
/// démarrage et révocation après un redémarrage).
/// </summary>
public sealed class SecureBootPreparationTests
{
    private const string Doubles = """
        $TestFirmware = Join-Path $TestRoot 'firmware'
        function Read-TestText { param([string]$Name) $path = Join-Path $TestFirmware $Name; if ([System.IO.File]::Exists($path)) { return [System.IO.File]::ReadAllText($path) } }
        function Write-TestText { param([string]$Name, $Value) [System.IO.File]::WriteAllText((Join-Path $TestFirmware $Name), [string]$Value) }
        function Copy-TestDatabase { param([string]$From, [string]$To) [System.IO.File]::Copy((Join-Path $TestFirmware $From), (Join-Path $TestFirmware $To), $true) }
        function Get-TestBoots { $path = Join-Path $TestRoot 'restarts.txt'; if ([System.IO.File]::Exists($path)) { return [System.IO.File]::ReadAllLines($path).Count } return 0 }
        function Start-Sleep { param($Seconds) }
        function Get-SecureBootUEFI {
            [CmdletBinding()] param([string]$Name)
            $path = Join-Path $TestFirmware ($Name + '.bin')
            if (-not [System.IO.File]::Exists($path)) { throw 'Variable absente' }
            return [pscustomobject]@{ Bytes = [System.IO.File]::ReadAllBytes($path) }
        }
        function Assert-TestKey {
            param([string]$Path, [string]$Name)
            $key = 'Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\SecureBoot' + $(switch ($Name) { 'AvailableUpdates' { '' } 'UEFISecureBootEnabled' { '\State' } default { '\Servicing' } })
            if ($Path -ne $key) { throw ('Clé inattendue : ' + $Path) }
        }
        function Get-ItemProperty {
            [CmdletBinding()] param([string]$LiteralPath, [string]$Name)
            Assert-TestKey $LiteralPath $Name
            $text = Read-TestText $Name
            if ($null -eq $text) { throw 'Valeur absente' }
            return [pscustomobject]@{ $Name = $(if ($Name -in 'AvailableUpdates', 'UEFISecureBootEnabled') { [int]$text } else { $text }) }
        }
        function Set-ItemProperty {
            [CmdletBinding()] param([string]$LiteralPath, [string]$Name, $Value, [string]$Type)
            Assert-TestKey $LiteralPath $Name
            Write-TestText $Name $Value
            [System.IO.File]::AppendAllText((Join-Path $TestFirmware 'asked'), ('0x{0:X} ' -f $Value))
        }
        function Get-Partition { [CmdletBinding()] param() return [pscustomobject]@{ GptType = '{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}'; IsSystem = $true; AccessPaths = @('\\?\Volume{0}\') } }
        function Copy-Item { [CmdletBinding()] param([string]$LiteralPath, [string]$Destination) [System.IO.File]::WriteAllText($Destination, $LiteralPath) }
        function Get-NtlikeSbEmbeddedSigner {
            param([string]$Path)
            $signer = [pscustomobject]@{ Issuer = [string](Read-TestText 'embedded') }
            if (-not $signer.Issuer) { throw 'Lecture impossible hors de Windows' }
            $signer | Add-Member -MemberType ScriptMethod -Name 'GetNameInfo' -Value { param($Type, $ForIssuer) if ($ForIssuer) { $this.Issuer } }
            return $signer
        }
        function Get-AuthenticodeSignature {
            [CmdletBinding()] param([string]$LiteralPath)
            if ([System.IO.File]::ReadAllText($LiteralPath) -ne '\\?\Volume{0}\EFI\Microsoft\Boot\bootmgfw.efi') { throw 'Fichier inattendu' }
            $signer = [pscustomobject]@{ Issuer = [string](Read-TestText 'manager') }
            $signer | Add-Member -MemberType ScriptMethod -Name 'GetNameInfo' -Value { param($Type, $ForIssuer) if ($ForIssuer) { $this.Issuer } }
            return [pscustomobject]@{ SignerCertificate = $signer }
        }
        function Get-WinEvent {
            [CmdletBinding()] param($FilterHashtable, $MaxEvents)
            # Une ligne par événement : numéro, puis date.
            foreach ($line in @(([string](Read-TestText 'event')) -split '\n' | Where-Object { $_ })) {
                $id, $date = $line -split ' ', 2
                if ($FilterHashtable.Id -contains [int]$id) { [pscustomobject]@{ Id = [int]$id; TimeCreated = [datetime]$(if ($date) { $date } else { '2026-12-01' }) } }
            }
        }
        function Get-CimInstance {
            [CmdletBinding()] param($ClassName, $OperationTimeoutSec)
            if ($ClassName -ne 'Win32_OperatingSystem') { throw 'Classe absente' }
            return [pscustomobject]@{ LastBootUpTime = [datetime]$(if (Read-TestText 'boot') { Read-TestText 'boot' } else { '2026-11-30' }) }
        }
        function Get-ScheduledTask { [CmdletBinding()] param($TaskPath, $TaskName) if (-not (Read-TestText 'notask')) { return [pscustomobject]@{ State = 'Ready' } } }
        function Get-BitLockerVolume { [CmdletBinding()] param($MountPoint) return [pscustomobject]@{ ProtectionStatus = $(if (Read-TestText 'suspended') { 'Off' } else { 'On' }) } }
        function Suspend-BitLocker { [CmdletBinding()] param($MountPoint, $RebootCount) Write-TestText 'suspended' $RebootCount }
        function Start-ScheduledTask {
            [CmdletBinding()] param($TaskPath, $TaskName)
            $asked = [int](Read-TestText 'AvailableUpdates')
            $boots = Get-TestBoots
            if (Read-TestText 'refuses') { return }
            if ((Read-TestText 'nokek') -and ($asked -band 0x1944)) {
                if ($asked -band 0x40) { Copy-TestDatabase 'db-2023' 'db.bin'; $asked = $asked -band (-bnot 0x1840); Write-TestText 'UEFICA2023Status' 'InProgress' }
                elseif ($boots -gt 0) { Write-TestText 'manager' 'Windows UEFI CA 2023'; $asked = $asked -band (-bnot 0x100) }
                Write-TestText 'AvailableUpdates' $asked
                return
            }
            if ((Read-TestText 'blocks') -and (-not (Read-TestText 'suspended'))) { Write-TestText 'event' 1032; return }
            if ($asked -band 0x40) { Copy-TestDatabase 'db-2023' 'db.bin'; $asked = $asked -band (-bnot 0x1844); Write-TestText 'UEFICA2023Status' 'InProgress' }
            elseif (($asked -band 0x100) -and ($boots -gt 0)) { Write-TestText 'manager' 'Windows UEFI CA 2023'; Write-TestText 'UEFICA2023Status' 'Updated'; $asked = $asked -band (-bnot 0x100) }
            if ($asked -band 0x80) {
                $armed = Read-TestText 'armed'
                if (-not $armed) { Write-TestText 'armed' $boots }
                elseif ([int]$armed -lt $boots) { Copy-TestDatabase 'dbx-2011' 'dbx.bin'; $asked = $asked -band (-bnot 0x80) }
            }
            if ($asked -band 0x200) { Copy-TestDatabase 'dbx-svn' 'dbx.bin'; $asked = $asked -band (-bnot 0x200) }
            Write-TestText 'AvailableUpdates' $asked
        }
        """;

    [UnixPowerShellFact]
    public void First_start_does_each_step_and_verifies_it_after_its_restart()
    {
        using var computer = Computer(new SecureBootOptions { Deploy2023 = true, Revoke2011 = true, ApplySvn = true });

        computer.RunWithRestarts();

        Assert.All(computer.Steps(), s => Assert.Equal("Succeeded", s.Status));
        Assert.Equal(7, computer.Steps().Count(s => s.Name.Contains("Secure Boot", StringComparison.Ordinal)));
        Assert.Equal((2, "0x5944 0x4080 0x4200 "), (computer.Restarts, Text(computer, "asked")));
        Assert.Equal("2", Text(computer, "suspended"));
        var dbx = SignatureDatabase.Read(File.ReadAllBytes(Path.Combine(computer.Root, "firmware", "dbx.bin")));
        Assert.Contains(BootAuthority.WindowsPca2011, dbx.Authorities);
        Assert.Single(dbx.SecurityVersions);
        Assert.Contains("BitLocker suspendu pour deux redémarrages.", computer.Log(), StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void Nothing_irreversible_is_done_on_a_computer_that_is_not_ready()
    {
        using var computer = Computer(new SecureBootOptions { Revoke2011 = true, ApplySvn = true });
        computer.RunWithRestarts();

        // Chaque étape est refusée à ses deux passages : un seul échec, le dernier, avec sa raison.
        const string Reason = "Windows UEFI CA 2023 n'est pas dans le micrologiciel.";
        Assert.Equal([("Deferred", Reason), ("Failed", Reason), ("Deferred", Reason), ("Failed", Reason)], Passes(computer));
        Assert.Equal((0, null, null), (computer.Restarts, Text(computer, "asked"), Text(computer, "suspended")));
        Assert.Contains("Windows UEFI CA 2023 n'est pas dans le micrologiciel.", computer.Log(), StringComparison.Ordinal);

        // Certificats en place, micrologiciel que Microsoft bloque.
        File.Copy(Path.Combine(computer.Root, "firmware", "db-2023"), Path.Combine(computer.Root, "firmware", "db.bin"), overwrite: true);
        Set(computer, "manager", "Windows UEFI CA 2023");
        Set(computer, "UEFICA2023Status", "Updated");
        Set(computer, "event", "1802");
        Assert.Contains("(événement 1802)", Prepare(computer, "Revoke", expected: 1).StandardError, StringComparison.Ordinal);
        Assert.Null(Text(computer, "asked"));
        Set(computer, "event", string.Empty);
        Assert.Contains("PCA 2011 n'est pas révoqué", Prepare(computer, "Svn", expected: 1).StandardError, StringComparison.Ordinal);
        Assert.Null(Text(computer, "asked"));
    }

    [UnixPowerShellFact]
    public void A_step_can_be_stopped_and_an_inactive_firmware_is_left_alone()
    {
        using var computer = Computer(new SecureBootOptions { Deploy2023 = true });

        Assert.Contains("redémarrage nécessaire", Prepare(computer, "Deploy", expected: 3010 & 0xFF).StandardOutput, StringComparison.Ordinal);
        Assert.Contains("Étapes en attente annulées.", Prepare(computer, "Stop").StandardOutput, StringComparison.Ordinal);
        Assert.Equal("0", Text(computer, "AvailableUpdates"));
        Assert.Contains("Aucune étape en attente.", Prepare(computer, "Stop").StandardOutput, StringComparison.Ordinal);

        // Windows garde « InProgress » : l'étape se redemande quand même.
        Assert.Equal("InProgress", Text(computer, "UEFICA2023Status"));
        Assert.Contains("redémarrage nécessaire", Prepare(computer, "Deploy", expected: 3010 & 0xFF).StandardOutput, StringComparison.Ordinal);
        Assert.Equal("0x5944 0x0 0x5944 ", Text(computer, "asked"));
        Set(computer, "notask", "x");
        Assert.Contains("Windows est trop ancien", Prepare(computer, "Deploy", expected: 1).StandardError, StringComparison.Ordinal);

        Set(computer, "UEFISecureBootEnabled", "0");
        Assert.Contains("rien à faire", Prepare(computer, "Revoke").StandardOutput, StringComparison.Ordinal);

        // Une demande gardée serait faite dès que Secure Boot revient ; celles que NTLike n'a pas posées restent.
        Set(computer, "AvailableUpdates", (0x4082).ToString(CultureInfo.InvariantCulture));
        File.Delete(Path.Combine(computer.Root, "firmware", "db.bin"));
        Assert.Contains("Étapes en attente annulées.", Prepare(computer, "Stop").StandardOutput, StringComparison.Ordinal);
        Assert.Equal("2", Text(computer, "AvailableUpdates"));
    }

    [UnixPowerShellFact]
    public void Nothing_is_asked_when_windows_has_no_task_to_do_it()
    {
        using var computer = Computer(new SecureBootOptions { Deploy2023 = true, Revoke2011 = true });
        Set(computer, "notask", "x");

        Assert.Contains("Windows est trop ancien", Prepare(computer, "Deploy", expected: 1).StandardError, StringComparison.Ordinal);
        Assert.Equal((null, null), (Text(computer, "asked"), Text(computer, "suspended")));

        // Prêt pour la révocation : une demande laissée là serait faite, sans retour possible, le jour où une mise à jour apporte la tâche.
        File.Copy(Path.Combine(computer.Root, "firmware", "db-2023"), Path.Combine(computer.Root, "firmware", "db.bin"), overwrite: true);
        Set(computer, "manager", "Windows UEFI CA 2023");
        Set(computer, "UEFICA2023Status", "Updated");
        Assert.Contains("Windows est trop ancien", Prepare(computer, "Revoke", expected: 1).StandardError, StringComparison.Ordinal);
        Assert.Equal((null, null), (Text(computer, "asked"), Text(computer, "suspended")));
    }

    [UnixPowerShellFact]
    public void A_computer_with_a_part_of_the_2023_files_is_not_done_and_revokes_nothing()
    {
        using var computer = Computer(new SecureBootOptions { Deploy2023 = true });
        File.Copy(Path.Combine(computer.Root, "firmware", "db-2023"), Path.Combine(computer.Root, "firmware", "db.bin"), overwrite: true);
        Set(computer, "manager", "Windows UEFI CA 2023");
        Set(computer, "UEFICA2023Status", "NotStarted");

        Assert.Contains("Les certificats de 2023 ne sont pas tous en place.", Prepare(computer, "Revoke", expected: 1).StandardError, StringComparison.Ordinal);
        Assert.Equal((null, null), (Text(computer, "asked"), Text(computer, "suspended")));
        Assert.Contains("redémarrage nécessaire", Prepare(computer, "Deploy", expected: 3010 & 0xFF).StandardOutput, StringComparison.Ordinal);
        Assert.Equal("0x5944 ", Text(computer, "asked"));
        Assert.Contains("Les certificats de 2023 ne sont pas tous en place.", Prepare(computer, "Revoke", expected: 1).StandardError, StringComparison.Ordinal);

        // Un Windows plus ancien n'écrit pas l'état : la KEK de 2023 fait foi.
        File.Delete(Path.Combine(computer.Root, "firmware", "UEFICA2023Status"));
        Set(computer, "AvailableUpdates", "0");
        Assert.Contains("Les certificats de 2023 ne sont pas tous en place.", Prepare(computer, "Revoke", expected: 1).StandardError, StringComparison.Ordinal);
        File.WriteAllBytes(Path.Combine(computer.Root, "firmware", "KEK.bin"), TestSignatureList.Certificates(BootAuthorities.Certificates[BootAuthority.MicrosoftKek2023]));
        Assert.Contains("Certificats de 2023 : en place.", Prepare(computer, "Deploy").StandardOutput, StringComparison.Ordinal);
        Prepare(computer, "Revoke", expected: 3010 & 0xFF);
        Assert.Equal("0x5944 0x80 ", Text(computer, "asked"));
    }

    [UnixPowerShellFact]
    public void A_step_asked_on_this_computer_says_by_its_code_that_a_restart_is_needed()
    {
        using var computer = Computer(new SecureBootOptions { Deploy2023 = true });
        var step = SecureBootPreparation.OnlineStep(TestContexts.Create(new Preset { Name = "Poste" }), SecureBootStep.Deploy);
        var action = Assert.IsType<PowerShellAction>(Assert.Single(step.Actions));
        var script = "$TestRoot = '" + computer.Root + "'\r\n" + Doubles.ReplaceLineEndings("\r\n") + "\r\n" + ScriptWarnings.Wrap(action.Script);

        // 3010 : l'exécution note le redémarrage, et « secureboot prepare » finit par le code 11 au lieu de 0.
        var asked = PowerShellRunner.Run(script);
        Assert.True((3010 & 0xFF) == (asked.ExitCode & 0xFF), $"{asked.ExitCode} {asked.StandardOutput} {asked.StandardError}");
        Assert.Contains("redémarrage nécessaire", asked.StandardOutput, StringComparison.Ordinal);
        Assert.Equal("0x5944 ", Text(computer, "asked"));

        File.Copy(Path.Combine(computer.Root, "firmware", "db-2023"), Path.Combine(computer.Root, "firmware", "db.bin"), overwrite: true);
        File.WriteAllBytes(Path.Combine(computer.Root, "firmware", "KEK.bin"), TestSignatureList.Certificates(BootAuthorities.Certificates[BootAuthority.MicrosoftKek2023]));
        Set(computer, "manager", "Windows UEFI CA 2023");
        Set(computer, "UEFICA2023Status", "Updated");
        Set(computer, "AvailableUpdates", "0");
        var done = PowerShellRunner.Run(script);
        Assert.True(done.ExitCode == 0, $"{done.ExitCode} {done.StandardOutput} {done.StandardError}");
        Assert.Contains("Certificats de 2023 : en place.", done.StandardOutput, StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void A_key_that_the_manufacturer_did_not_sign_ends_the_restarts_once_the_rest_is_done()
    {
        using var computer = Computer(new SecureBootOptions { Deploy2023 = true });
        Set(computer, "nokek", "x");
        Set(computer, "event", "1803 2026-12-01T10:00:00");
        Set(computer, "boot", "2026-12-01T08:00:00");
        Assert.Contains("redémarrage nécessaire", Prepare(computer, "Deploy", expected: 3010 & 0xFF).StandardOutput, StringComparison.Ordinal);

        // Le gestionnaire de démarrage a eu son redémarrage : il ne manque plus que la KEK, que Windows ne peut pas écrire.
        File.WriteAllText(Path.Combine(computer.Root, "restarts.txt"), "1\n");
        Set(computer, "boot", "2026-12-02T08:00:00");
        Set(computer, "event", "1799 2026-12-02T08:06:00\n1803 2026-12-02T08:05:00\n1803 2026-12-01T10:00:00");
        var refused = Prepare(computer, "Deploy", expected: 1);
        Assert.Equal("4004", int.Parse(Text(computer, "AvailableUpdates")!, CultureInfo.InvariantCulture).ToString("X", CultureInfo.InvariantCulture));
        Assert.Contains("(événement 1803)", refused.StandardError, StringComparison.Ordinal);
        Assert.DoesNotContain("redémarrage", refused.StandardOutput + refused.StandardError, StringComparison.Ordinal);
        Assert.InRange(refused.StandardError.Trim().Length, 1, 120);
        Assert.Contains("(événement 1803)", Prepare(computer, "Deploy -Last", expected: 1).StandardError, StringComparison.Ordinal);

        // Une mise à jour du micrologiciel, ou de Windows, apporte la clé signée.
        File.WriteAllBytes(Path.Combine(computer.Root, "firmware", "KEK.bin"), TestSignatureList.Certificates(BootAuthorities.Certificates[BootAuthority.MicrosoftKek2023]));
        Set(computer, "UEFICA2023Status", "Updated");
        Assert.Contains("en place", Prepare(computer, "Deploy").StandardOutput, StringComparison.Ordinal);
    }

    [UnixPowerShellTheory]
    [InlineData(1795)]
    [InlineData(1796)]
    [InlineData(1802)]
    [InlineData(1803)]
    public void A_refusal_that_a_restart_did_not_change_is_not_answered_by_another_restart(int id)
    {
        using var computer = Computer(new SecureBootOptions { Deploy2023 = true });
        Set(computer, "refuses", "x");
        Set(computer, "event", $"{id} 2026-12-01T10:00:00");
        Set(computer, "boot", "2026-12-01T08:00:00");
        Prepare(computer, "Deploy", expected: 3010 & 0xFF);
        Prepare(computer, "Deploy", expected: 3010 & 0xFF);

        Set(computer, "boot", "2026-12-02T08:00:00");
        Set(computer, "event", $"{id} 2026-12-02T08:05:00\n{id} 2026-12-01T10:00:00");
        var refused = Prepare(computer, "Deploy", expected: 1).StandardError.Trim();
        Assert.Contains($"(événement {id})", refused, StringComparison.Ordinal);
        Assert.InRange(refused.Length, 1, 120);

        // Le micrologiciel a accepté quelque chose depuis : Windows avance, un redémarrage a de nouveau un sens.
        Set(computer, "event", $"1043 2026-12-02T09:00:00\n{id} 2026-12-02T08:05:00\n{id} 2026-12-01T10:00:00");
        Prepare(computer, "Deploy", expected: 3010 & 0xFF);
    }

    [UnixPowerShellFact]
    public void One_refusal_of_Windows_is_one_failed_step_of_the_first_start()
    {
        using var computer = Computer(new SecureBootOptions { Deploy2023 = true });
        Set(computer, "nokek", "x");
        Set(computer, "event", "1803 2026-12-02T08:05:00\n1803 2026-12-01T10:00:00");
        Set(computer, "boot", "2026-12-02T08:00:00");

        computer.RunWithRestarts();

        // Premier passage : la demande, puis un redémarrage. Deuxième : tout est fait sauf la KEK. Le dernier le dit, une fois.
        const string Reason = "Certificats de 2023 : Windows ne finira pas, KEK non signé par le constructeur (événement 1803).";
        Assert.Equal([("Succeeded", null), ("Deferred", Reason), ("Failed", Reason)], Passes(computer));
        Assert.Contains("1 en échec, 1 reportée(s)", computer.Log(), StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void A_restart_that_Windows_asks_for_is_still_useful_after_a_refusal()
    {
        using var computer = Computer(new SecureBootOptions { Deploy2023 = true });
        Set(computer, "refuses", "x");
        Set(computer, "boot", "2026-12-01T08:00:00");
        Set(computer, "event", "1803 2026-12-01T10:00:00");
        Prepare(computer, "Deploy", expected: 3010 & 0xFF);

        // La clé est refusée à chaque passage, mais le gestionnaire de démarrage (0x100) attend encore son redémarrage : l'événement 1800 le dit.
        Set(computer, "boot", "2026-12-02T08:00:00");
        const string Refused = "1803 2026-12-02T08:05:00\n1803 2026-12-01T10:00:00";
        Set(computer, "AvailableUpdates", (0x4104).ToString(CultureInfo.InvariantCulture));
        Set(computer, "event", "1800 2026-12-02T08:06:00\n" + Refused);
        Assert.Contains("redémarrage nécessaire", Prepare(computer, "Deploy", expected: 3010 & 0xFF).StandardOutput, StringComparison.Ordinal);

        // Celui d'avant le démarrage a eu son redémarrage : il ne cache pas le refus, qui l'encadre.
        Set(computer, "event", "1803 2026-12-02T08:05:00\n1800 2026-12-01T10:01:00\n1803 2026-12-01T10:00:00");
        Assert.Contains("(événement 1803)", Prepare(computer, "Deploy", expected: 1).StandardError, StringComparison.Ordinal);

        // Il ne reste que la KEK : un redémarrage n'a plus rien à terminer.
        Set(computer, "AvailableUpdates", (0x4004).ToString(CultureInfo.InvariantCulture));
        Set(computer, "event", "1800 2026-12-02T08:06:00\n" + Refused);
        Assert.Contains("(événement 1803)", Prepare(computer, "Deploy", expected: 1).StandardError, StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public async Task A_step_refused_before_anything_is_written_ends_like_a_failed_check()
    {
        using var computer = Computer(new SecureBootOptions { Revoke2011 = true });
        var plan = SecureBootPreparation.Plan(new InstalledWindows { Root = @"C:\" }, SecureBootStep.Revoke, new BuildRequest(), new DefaultToolLocator());
        var step = Assert.Single(plan.Steps, s => s.Actions.OfType<PowerShellAction>().Any(a => a.Script.Contains("Invoke-NtlikeSbPrepare", StringComparison.Ordinal)));
        var action = Assert.IsType<PowerShellAction>(Assert.Single(step.Actions));
        var script = "$TestRoot = '" + computer.Root + "'\r\n" + Doubles.ReplaceLineEndings("\r\n") + "\r\n" + ScriptWarnings.Wrap(action.Script);

        var refused = PowerShellRunner.Run(script);
        Assert.True(action.RefusalExitCode == refused.ExitCode, $"{refused.ExitCode} {refused.StandardOutput} {refused.StandardError}");
        Assert.Contains("Windows UEFI CA 2023 n'est pas dans le micrologiciel.", refused.StandardError, StringComparison.Ordinal);
        Assert.Null(Text(computer, "asked"));

        // Un refus, un échec, un redémarrage : trois issues différentes.
        Assert.Equal((ExecutionErrorCodes.ChecksFailed, false), await EndAsync(refused.ExitCode));
        Assert.Equal((ExecutionErrorCodes.StepFailed, false), await EndAsync(1));
        Assert.Equal((null, true), await EndAsync(3010));

        async Task<(string? Code, bool Restart)> EndAsync(int code)
        {
            var runner = new FakeProcessRunner { Default = _ => FakeProcessRunner.Exit(code, error: "Refusé.") };
            var result = await new PlanExecutor(runner, new InMemoryFileSystem(), new FakeDismService()).ExecuteAsync(plan, null, new RecordingObserver(), CancellationToken.None);
            return (result.ErrorCode, result.RebootRequired);
        }
    }

    [UnixPowerShellFact]
    public void The_boot_manager_is_judged_by_the_signature_written_in_it_not_by_the_catalogue_of_Windows()
    {
        using var computer = Computer(new SecureBootOptions { Revoke2011 = true });
        File.Copy(Path.Combine(computer.Root, "firmware", "db-2023"), Path.Combine(computer.Root, "firmware", "db.bin"), overwrite: true);
        Set(computer, "UEFICA2023Status", "Updated");

        // Get-AuthenticodeSignature rend le signataire du catalogue de Windows pour un fichier du système : celui de 2011, quel que soit le fichier.
        Set(computer, "manager", "Microsoft Windows Production PCA 2011");
        Set(computer, "embedded", "Windows UEFI CA 2023");
        Prepare(computer, "Revoke", expected: 3010 & 0xFF);
        Assert.Equal("0x80 ", Text(computer, "asked"));

        // Sans signature lisible dans le fichier, celle que Windows donne reste la seule.
        File.Delete(Path.Combine(computer.Root, "firmware", "embedded"));
        Set(computer, "AvailableUpdates", "0");
        Assert.Contains("Le gestionnaire de démarrage n'est pas celui de 2023.", Prepare(computer, "Revoke", expected: 1).StandardError, StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void BitLocker_is_suspended_for_the_certificates_only_when_Windows_refused_because_of_it()
    {
        using var computer = Computer(new SecureBootOptions { Deploy2023 = true });
        Set(computer, "blocks", "x");

        computer.RunWithRestarts();

        Assert.All(computer.Steps(), s => Assert.Equal("Succeeded", s.Status));
        Assert.Equal(("Updated", "2", "0x5944 "), (Text(computer, "UEFICA2023Status"), Text(computer, "suspended"), Text(computer, "asked")));

        using var other = Computer(new SecureBootOptions { Deploy2023 = true });
        other.RunWithRestarts();
        Assert.Equal(("Updated", null), (Text(other, "UEFICA2023Status"), Text(other, "suspended")));
    }

    [Fact]
    public void Preset_asks_nothing_by_default_and_warns_once_about_what_cannot_be_undone()
    {
        Assert.Empty(SecureBootPreparation.Steps(new Preset()));
        Assert.DoesNotContain(Plan(new Preset()).Issues, i => i.Code.StartsWith("NTL-SB-", StringComparison.Ordinal));

        var plan = Plan(new Preset { SecureBoot = { Deploy2023 = true, Revoke2011 = true, ApplySvn = true } });

        Assert.Equal([SecureBootIssues.Revocation, SecureBootIssues.MinimumVersion], plan.Issues.Where(i => i.Code.StartsWith("NTL-SB-", StringComparison.Ordinal)).Select(i => i.Code));
        var scripts = plan.Steps.SelectMany(s => s.Actions).OfType<WriteTextFileAction>().ToList();
        Assert.Equal(2, scripts.Count(s => s.Path.EndsWith(SecureBootPreparation.RelativePath, StringComparison.Ordinal)));
        Assert.Contains("-RestartAfter WhenRequested", scripts.First(s => s.Path.EndsWith("PostSetup.ps1", StringComparison.Ordinal)).Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Snapins_offer_each_step_apart_and_never_run_on_a_deployment()
    {
        var preset = new Preset { Name = "Postes", Deployment = { Fog = { Enabled = true } }, SecureBoot = { Deploy2023 = true, Revoke2011 = true } };

        var snapins = FogInstalledSnapin.For(preset);

        Assert.Equal(["NTLike - Secure Boot, certificats 2023 - Postes", "NTLike - Secure Boot, révocation 2011 - Postes", "NTLike - Secure Boot, arrêt - Postes"], snapins.Select(s => s.Name));
        Assert.All(snapins, s => Assert.False(s.RunsOnDeployment));
        Assert.EndsWith("-Action Revoke\r\nexit /b %ERRORLEVEL%\r\n", Encoding.ASCII.GetString(snapins[1].GeneratedFiles(null)[0].Content), StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(SecureBootPreparation.Script());
    }

    private static BuildPlan Plan(Preset preset) => new PlanBuilder().Build(preset, TestContexts.IsoRequest(1, 2));

    private static PostSetupSandbox Computer(SecureBootOptions options)
    {
        var context = TestContexts.Create(new Preset { Name = "Postes", SecureBoot = options });
        SecureBootPreparation.Contribute(context);
        var computer = new PostSetupSandbox(context);
        var firmware = Directory.CreateDirectory(Path.Combine(computer.Root, "firmware")).FullName;
        byte[] Certificate(BootAuthority authority) => TestSignatureList.Certificates(BootAuthorities.Certificates[authority]);
        byte[] revoked = [.. TestSignatureList.Hashes(new byte[32]), .. Certificate(BootAuthority.WindowsPca2011)];
        File.WriteAllBytes(Path.Combine(firmware, "db.bin"), Certificate(BootAuthority.WindowsPca2011));
        File.WriteAllBytes(Path.Combine(firmware, "db-2023"), [.. Certificate(BootAuthority.WindowsPca2011), .. Certificate(BootAuthority.WindowsUefiCa2023)]);
        File.WriteAllBytes(Path.Combine(firmware, "dbx-2011"), revoked);
        File.WriteAllBytes(Path.Combine(firmware, "dbx-svn"), [.. revoked, .. TestSignatureList.Hashes(TestSignatureList.SecurityVersion(new Guid("9d132b61-59d5-4388-ab1c-185c3cb2eb92"), 7, 0))]);
        Set(computer, "UEFISecureBootEnabled", "1");
        Set(computer, "manager", "Microsoft Windows Production PCA 2011");
        var script = SecureBootPreparation.Script().Replace(
            SecureBootPreparation.ExecutionMark,
            "$TestRoot = '" + computer.Root + "'\r\n" + Doubles.ReplaceLineEndings("\r\n") + "\r\n" + SecureBootPreparation.ExecutionMark,
            StringComparison.Ordinal);
        computer.Write(SecureBootPreparation.RelativePath, script, new UTF8Encoding(true));
        return computer;
    }

    private static PowerShellRun Prepare(PostSetupSandbox computer, string action, int expected = 0)
    {
        var run = PowerShellRunner.Run($"& '{computer.Payload("SecureBoot", "SecureBoot.ps1")}' -Action {action}\r\nexit $LASTEXITCODE");
        Assert.True(expected == (run.ExitCode & 0xFF), $"{run.ExitCode} {run.StandardOutput} {run.StandardError}");
        return run;
    }

    /// <summary>État et message de chaque passage des étapes de Secure Boot.</summary>
    private static IEnumerable<(string Status, string? Message)> Passes(PostSetupSandbox computer) =>
        computer.Steps().Zip(computer.Messages()).Where(s => s.First.Name.Contains("Secure Boot", StringComparison.Ordinal)).Select(s => (s.First.Status, s.Second));

    private static string? Text(PostSetupSandbox computer, string name) => Path.Combine(computer.Root, "firmware", name) is var path && File.Exists(path) ? File.ReadAllText(path) : null;

    private static void Set(PostSetupSandbox computer, string name, string value) => File.WriteAllText(Path.Combine(computer.Root, "firmware", name), value);
}
