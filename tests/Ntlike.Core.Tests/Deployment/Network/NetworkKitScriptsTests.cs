using System.Diagnostics;
using Ntlike.Core.Deployment.Network;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Deployment.Network;

public class NetworkKitScriptsTests
{
    private static KitSettings Settings(
        DiskLayoutKind layout = DiskLayoutKind.UefiGpt,
        bool autoDetect = false,
        bool confirm = true,
        bool drivers = true,
        bool reboot = true,
        bool bootEx = false,
        string image = @"Images\install.wim") => new(
        SharePath: @"\\srv-deploy\NTLikeDeploy$",
        ShareUser: @"CORP\svc-deploy",
        EmbeddedPassword: null,
        KeyboardLayout: null,
        NetworkTimeoutSeconds: 120,
        DiskId: 0,
        Layout: layout,
        AutoDetectFirmware: autoDetect,
        IncludeBiosLayout: layout is DiskLayoutKind.BiosMbr or DiskLayoutKind.BiosMbrWithRecovery || autoDetect,
        ConfirmBeforeWipe: confirm,
        DriversByModel: drivers,
        AutoReboot: reboot,
        ImageRelativePath: image,
        ImageIndex: 1,
        UseBootEx: bootEx,
        EfiSizeMb: 300,
        RecoverySizeMb: 1024,
        SystemSizeMb: 500);

    private static KitSettings Variant(string name) => name switch
    {
        "uefi" => Settings(),
        "uefi-recovery-auto" => Settings(DiskLayoutKind.UefiGptWithRecovery, autoDetect: true),
        "bios-auto" => Settings(DiskLayoutKind.BiosMbr, autoDetect: true),
        "bios-recovery" => Settings(DiskLayoutKind.BiosMbrWithRecovery),
        "unattended" => Settings(confirm: false, drivers: false, reboot: false),
        "bootex-swm" => Settings(bootEx: true, image: @"Images\install.swm"),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [InlineData("uefi")]
    [InlineData("uefi-recovery-auto")]
    [InlineData("bios-auto")]
    [InlineData("bios-recovery")]
    [InlineData("unattended")]
    [InlineData("bootex-swm")]
    public void AllScripts_AreAsciiWithCrlf(string name)
    {
        var settings = Variant(name);

        ScriptChecks.AssertBatchFile(NetworkKitScripts.Startnet(settings));
        ScriptChecks.AssertBatchFile(NetworkKitScripts.Deploy(settings));
        ScriptChecks.AssertBatchFile(NetworkKitScripts.DiskpartUefi(settings));
        ScriptChecks.AssertBatchFile(NetworkKitScripts.DiskpartBios(settings));
        Deploy.AssertCrlf(NetworkKitScripts.DriversReadme());
    }

    [Fact]
    public void Deploy_ChecksTheImageAndFirmwareBeforeWipingTheDisk()
    {
        var deploy = NetworkKitScripts.Deploy(Settings());

        var imageCheck = deploy.IndexOf("if not exist \"%NTL_IMAGE%\" goto ntl_fail_image", StringComparison.Ordinal);
        var firmware = deploy.IndexOf("reg query HKLM\\System\\CurrentControlSet\\Control /v PEFirmwareType", StringComparison.Ordinal);
        var mismatch = deploy.IndexOf("goto ntl_fail_mismatch", StringComparison.Ordinal);
        var confirm = deploy.IndexOf("set /p \"NTL_ANSWER=Tapez OUI", StringComparison.Ordinal);
        var diskpart = deploy.IndexOf("diskpart /s \"%NTL_PART%\"", StringComparison.Ordinal);
        Assert.True(imageCheck > 0 && imageCheck < firmware && firmware < mismatch && mismatch < confirm && confirm < diskpart);
        Assert.Contains("wpeutil UpdateBootInfo", deploy, StringComparison.Ordinal);
        Assert.Contains("if \"%NTL_FW%\"==\"0x1\" set \"NTL_MODE=BIOS\"", deploy, StringComparison.Ordinal);
        Assert.Contains("if \"%NTL_FW%\"==\"0x2\" set \"NTL_MODE=UEFI\"", deploy, StringComparison.Ordinal);
        Assert.Contains("if /i not \"%NTL_ANSWER%\"==\"OUI\" goto ntl_cancelled", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("diskpart-bios.txt", deploy, StringComparison.Ordinal);
    }

    [Fact]
    public void Deploy_AppliesTheImage_AddsDrivers_PlacesTheAnswerFile_AndWritesBootFiles()
    {
        var deploy = NetworkKitScripts.Deploy(Settings());

        Assert.Contains("dism /Apply-Image /ImageFile:\"%NTL_IMAGE%\" /Index:%NTL_INDEX% /ApplyDir:W:\\ /LogPath:\"%NTL_WORK%\\dism-apply.log\"\r\n", deploy, StringComparison.Ordinal);
        Assert.Contains("reg query \"HKLM\\HARDWARE\\DESCRIPTION\\System\\BIOS\" /v SystemProductName", deploy, StringComparison.Ordinal);
        Assert.Contains("dism /Image:W:\\ /Add-Driver /Driver:\"%NTL_SRC%\\Drivers\\%NTL_MODEL%\" /Recurse", deploy, StringComparison.Ordinal);
        Assert.Contains("dism /Image:W:\\ /Add-Driver /Driver:\"%NTL_SRC%\\Drivers\\Common\" /Recurse", deploy, StringComparison.Ordinal);
        Assert.Contains("copy /y \"%NTL_UNATTEND%\" W:\\Windows\\Panther\\unattend.xml >nul", deploy, StringComparison.Ordinal);
        Assert.Contains("if exist W:\\Windows\\System32\\bcdboot.exe set \"NTL_BCDBOOT=W:\\Windows\\System32\\bcdboot.exe\"", deploy, StringComparison.Ordinal);
        Assert.Contains("\"%NTL_BCDBOOT%\" W:\\Windows /s S: /f %NTL_MODE%%NTL_BOOTEX%", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("/bootex", deploy, StringComparison.Ordinal);
        Assert.Contains("copy /y \"%NTL_WORK%\\*.log\" W:\\Windows\\Logs\\NTLike\\", deploy, StringComparison.Ordinal);
        Assert.Contains("wpeutil reboot\r\n", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("Reagentc", deploy, StringComparison.Ordinal);
    }

    /// <summary>Un code négatif (0x800F081E, 0xC1420127…) est un échec : <c>if errorlevel 1</c> le laisserait passer.</summary>
    [Theory]
    [InlineData("uefi-recovery-auto")]
    [InlineData("bios-recovery")]
    [InlineData("bootex-swm")]
    public void Deploy_SeesNegativeExitCodes(string name)
    {
        var lines = NetworkKitScripts.Deploy(Variant(name)).Split("\r\n");

        Assert.DoesNotContain(lines, l => l.Contains("errorlevel 1", StringComparison.OrdinalIgnoreCase));
        foreach (var program in new[] { "diskpart /s \"%NTL_PART%\"", "dism /Image:", "copy /y \"%NTL_UNATTEND%\"", "\"%NTL_BCDBOOT%\"" })
        {
            var calls = Enumerable.Range(0, lines.Length).Where(i => lines[i].StartsWith(program, StringComparison.Ordinal)).ToList();
            Assert.NotEmpty(calls);
            Assert.All(calls, i => Assert.StartsWith("if %ERRORLEVEL% NEQ 0 ", lines[i + 1], StringComparison.Ordinal));
        }

        Assert.Contains("if %ERRORLEVEL% NEQ 0 goto ntl_fail_apply", lines[Array.IndexOf(lines, ":ntl_applied") + 1], StringComparison.Ordinal);
    }

    [Fact]
    public void Deploy_WithoutConfirmationDriversOrReboot()
    {
        var deploy = NetworkKitScripts.Deploy(Settings(confirm: false, drivers: false, reboot: false));

        Assert.Contains("if \"%NTL_CODE%\"==\"0\" goto ntl_wipe", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("/Add-Driver", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("wpeutil reboot\r\n", deploy, StringComparison.Ordinal);
        Assert.Contains("tapez wpeutil reboot pour redemarrer", deploy, StringComparison.Ordinal);
    }

    [Fact]
    public void Deploy_VerifiesTheLocalScriptAndDiskImmediatelyBeforePartitioning()
    {
        var deploy = NetworkKitScripts.Deploy(Settings(confirm: false) with { DiskId = 2 });
        var copy = deploy.IndexOf("set \"NTL_PART=%NTL_WORK%\\partition.txt\"", StringComparison.Ordinal);
        var check = deploy.IndexOf(NetworkKitScripts.UnattendedDiskCommand, StringComparison.Ordinal);
        var stop = deploy.IndexOf("if \"%NTL_CODE%\"==\"3\" goto ntl_fail_target", StringComparison.Ordinal);
        var ask = deploy.IndexOf("set /p \"NTL_ANSWER=Tapez OUI", StringComparison.Ordinal);
        var wipe = deploy.IndexOf("diskpart /s \"%NTL_PART%\"", StringComparison.Ordinal);
        Assert.True(copy > 0 && copy < check && check < stop && stop < ask && ask < wipe);
        Assert.Contains("set \"NTL_DISK=2\"", deploy, StringComparison.Ordinal);
        Assert.Contains(":ntl_fail_target\r\n", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain(NetworkKitScripts.UnattendedDiskCheck, NetworkKitScripts.Deploy(Settings()), StringComparison.Ordinal);
        Assert.All(deploy.Split("\r\n"), l => Assert.True(l.Length < 8191, "ligne trop longue pour cmd.exe"));
        Assert.DoesNotContain('"', NetworkKitScripts.UnattendedDiskCommand);
        Assert.DoesNotContain('%', NetworkKitScripts.UnattendedDiskCommand);
        ScriptChecks.AssertPowerShell51(NetworkKitScripts.UnattendedDiskCommand);
    }

    /// <summary>Verdict : vide = effacement sans question, sinon le motif de la confirmation (ou de l'arrêt, code 3).</summary>
    [Fact]
    public void UnattendedDiskCheck_AcceptsTheOnlyInternalDisk_AndSaysWhyOtherwise()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        // Les deux commandes sont remplacées. Aucun appel au matériel ni à diskpart.
        var script = """
            $env:NTL_DISK='2'
            $env:NTL_PART='simulation'
            function Get-Content($LiteralPath) { $linesForTest }
            function Get-CimInstance($ClassName, $Namespace) {
                if ($ClassName -eq 'Win32_DiskDrive') { return $physical }
                if ($ClassName -eq 'MSFT_Disk') { if ($noStorage) { throw 'classe absente' }; return $storage }
                throw 'unexpected class'
            }
            function New-Disk($Number, $BusType, $Size = 512GB) {
                [pscustomobject]@{Number=$Number; FriendlyName="Modele $Number"; SerialNumber=" SN$Number "; BusType=[uint16]$BusType; IsOffline=$false; IsReadOnly=$false; Size=$Size; UniqueId='test'}
            }
            function New-Drive($Index, $InterfaceType = 'SCSI', $Size = 512GB) {
                [pscustomobject]@{Index=$Index; Model="Modele $Index"; SerialNumber="SN$Index"; InterfaceType=$InterfaceType; Size=$Size}
            }
            function Test-Target([string]$name, [string]$expected, [int]$exit = 1) {
                $code=1; $verdict=''
                try { $script:output = @(& { CHECK_DISK }) } catch { $verdict=$_.Exception.Message }
                if (($verdict -eq '') -ne ($expected -eq '') -or -not $verdict.StartsWith($expected)) { throw ('Unexpected verdict: '+$name+' / '+$verdict) }
            }
            $linesForTest=@('rem NTLike','select disk 2','clean')
            $noStorage=$false
            $physical=@(New-Drive 2)
            foreach ($type in 1,3,8,10,11,13,17,19) { $storage=@(New-Disk 2 $type); Test-Target "bus $type" '' }
            if ($output[0] -ne 'Disque 2 : Modele 2, 512 Go, bus UFS, serie SN2') { throw $output[0] }
            if ($output[1] -ne 'Disque 2 retenu : seul disque interne') { throw $output[1] }

            $storage=@((New-Disk 2 17), (New-Disk 0 7 16GB))
            $physical=@((New-Drive 2), (New-Drive 0 'USB' 16GB))
            Test-Target 'USB boot key' ''
            $physical=@((New-Drive 2), (New-Drive 0 'SCSI' 16GB))
            Test-Target 'UASP key' ''
            $storage=@(New-Disk 2 17)
            $physical=@((New-Drive 2), (New-Drive 1 'USB' $null))
            Test-Target 'empty card reader' ''
            if ($output[1] -ne 'Disque 1 : Modele 1, 0 Go, interface USB, serie SN1') { throw $output[1] }
            $physical=@((New-Drive 2), (New-Drive 1 'SCSI' $null))
            Test-Target 'empty internal reader' ''

            $physical=@((New-Drive 2), (New-Drive 3))
            Test-Target 'second disk missing in storage' 'Plusieurs disques internes'
            $storage=@((New-Disk 2 17), (New-Disk 3 11))
            Test-Target 'two internal disks' 'Plusieurs disques internes'
            $physical=@(New-Drive 2)
            $storage=@()
            Test-Target 'empty storage' 'Inventaires de disques divergents'
            $storage=@(New-Disk 3 17)
            Test-Target 'other number in storage' 'Inventaires de disques divergents'
            $physical=@(New-Drive 3)
            Test-Target 'wrong number' 'Le seul disque interne est le disque 3, pas le disque 2'
            $physical=@(New-Drive 2 'USB')
            $storage=@(New-Disk 2 7)
            Test-Target 'USB only' 'Aucun disque interne'
            $physical=@(New-Drive 2)
            $storage=@(New-Disk 2 0)
            Test-Target 'unknown bus' 'Type de bus inconnu'
            $storage=@(New-Disk 2 11); $storage[0].IsOffline=$true
            Test-Target 'offline' 'Disque hors ligne'
            $storage=@(New-Disk 2 11); $storage[0].IsReadOnly=$true
            Test-Target 'read only' 'Disque hors ligne'
            $storage=@(New-Disk 2 11); $storage[0].UniqueId=''
            Test-Target 'missing identifier' 'Disque sans identifiant'
            $noStorage=$true
            Test-Target 'no storage provider' 'Inventaire du stockage impossible : classe absente'
            $noStorage=$false

            $storage=@(New-Disk 2 11)
            $linesForTest=@('select disk 0','clean')
            Test-Target 'inconsistent script' 'Script diskpart incoherent'
            $linesForTest=@('select disk 2','clean','select disk 1')
            Test-Target 'second selection' 'Script diskpart incoherent'
            $linesForTest=@('select disk 2','clean')
            Test-Target 'consistent script' ''
            function Get-CimInstance { throw 'unavailable' }
            Test-Target 'no inventory' 'unavailable'
            'verified'
            """.Replace("CHECK_DISK", NetworkKitScripts.UnattendedDiskCheck, StringComparison.Ordinal);
        var result = PowerShellRunner.Run(script);
        Assert.True(result.ExitCode == 0, result.StandardError);
        Assert.Contains("verified", result.StandardOutput, StringComparison.Ordinal);
    }

    /// <summary>Codes lus par deploy.cmd : 0 (effacement), 3 (arrêt), autre (confirmation).</summary>
    [Theory]
    [InlineData("select disk 0", "[pscustomobject]@{Index=0; Model='M'; SerialNumber='S'; InterfaceType='SCSI'; Size=1GB}", 0, "retenu")]
    [InlineData("select disk 0", "", 1, "Aucun disque interne")]
    [InlineData("select disk 1", "", 3, "Script diskpart incoherent")]
    public void UnattendedDiskCommand_ReturnsItsVerdict(string selection, string drive, int code, string reason)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var result = PowerShellRunner.Run($$"""
            $env:NTL_DISK='0'
            $env:NTL_PART='simulation'
            function Get-Content($LiteralPath) { '{{selection}}'; 'clean' }
            function Get-CimInstance($ClassName, $Namespace) {
                if ($ClassName -eq 'Win32_DiskDrive') { {{drive}} }
                elseif ('{{drive.Length}}' -ne '0') { [pscustomobject]@{Number=0; FriendlyName='M'; SerialNumber='S'; BusType=17; IsOffline=$false; IsReadOnly=$false; Size=1GB; UniqueId='u'} }
            }
            {{NetworkKitScripts.UnattendedDiskCommand}}
            """);

        Assert.Equal(code, result.ExitCode);
        Assert.Contains(reason, result.StandardOutput, StringComparison.Ordinal);
        Assert.Empty(result.StandardError);
    }

    /// <summary>
    /// Contrôle du disque de deploy.cmd exécuté par cmd.exe, PowerShell et diskpart remplacés : effacement, arrêt ou question.
    /// Arguments : confirmation demandée par le preset, code du contrôle (« absent » : sans PowerShell), code de diskpart, réponse.
    /// </summary>
    [WindowsFact]
    public void Deploy_TargetCheck_WipesAsksOrStops()
    {
        AssertTarget(false, "0", 0, "", "WIPE");
        AssertTarget(false, "3", 0, "OUI", "STOP");
        AssertTarget(false, "1", 0, "OUI", "WIPE");
        AssertTarget(false, "1", 0, "non", "CANCEL");
        AssertTarget(false, "absent", 0, "OUI", "WIPE");
        AssertTarget(false, "absent", 0, "", "CANCEL");
        AssertTarget(false, "1", 5, "OUI", "STOP");
        AssertTarget(true, "absent", 0, "OUI", "WIPE");
        AssertTarget(true, "absent", 5, "OUI", "STOP");
    }

    private static void AssertTarget(bool confirm, string check, int diskpart, string answer, string expected)
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-target-").FullName;
        try
        {
            var script = NetworkKitScripts.Deploy(Settings(confirm: confirm));
            var start = script.IndexOf(":ntl_layout_ok", StringComparison.Ordinal);
            var end = script.IndexOf("call :ntl_log \"Partitionnement du disque", StringComparison.Ordinal);
            var labels = script.IndexOf(":ntl_log\r\n", StringComparison.Ordinal);
            var body = script[start..end]
                .Replace("X:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe", Path.Combine(folder, "ps.cmd"), StringComparison.Ordinal)
                .Replace("\"%NTL_PS%\" -NoLogo -NoProfile -NonInteractive -Command \"" + NetworkKitScripts.UnattendedDiskCommand + "\"", "cmd /d /c \"%NTL_PS%\"", StringComparison.Ordinal)
                .Replace("diskpart /s \"%NTL_WORK%\\listdisk.txt\"", "cmd /d /c \"" + Path.Combine(folder, "diskpart.cmd") + "\"", StringComparison.Ordinal);
            File.WriteAllText(
                Path.Combine(folder, "deploy.cmd"),
                "@echo off\r\nset \"NTL_WORK=" + folder + "\"\r\nset \"NTL_LOG=" + folder + "\\deploy.log\"\r\nset \"NTL_DISK=0\"\r\nset \"NTL_PART=" + folder + "\\part.txt\"\r\n"
                + "cmd /c exit 1\r\n" + body + "echo RESULT=WIPE\r\nexit /b 0\r\n:ntl_fail_target\r\necho RESULT=STOP\r\nexit /b 1\r\n:ntl_cancelled\r\necho RESULT=CANCEL\r\nexit /b 2\r\n" + script[labels..]);
            File.WriteAllText(Path.Combine(folder, "part.txt"), "select disk 0\r\nclean\r\n");
            File.WriteAllText(Path.Combine(folder, "diskpart.cmd"), "@echo INVENTAIRE DISKPART\r\n@exit /b " + diskpart + "\r\n");
            if (check != "absent")
            {
                File.WriteAllText(Path.Combine(folder, "ps.cmd"), "@echo INVENTAIRE CIM\r\n@exit /b " + check + "\r\n");
            }

            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c \"{Path.Combine(folder, "deploy.cmd")}\"") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false })!;
            process.StandardInput.WriteLine(answer);
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();

            Assert.Contains("RESULT=" + expected, output, StringComparison.Ordinal);
            var asked = confirm || check is "1" or "absent";
            var log = File.ReadAllText(Path.Combine(folder, "deploy.log"));
            Assert.Equal(!confirm && check != "absent", log.Contains("INVENTAIRE CIM", StringComparison.Ordinal));
            Assert.Equal(asked, log.Contains("INVENTAIRE DISKPART", StringComparison.Ordinal));
            Assert.Equal(asked && diskpart == 0, output.Contains("Tapez OUI", StringComparison.Ordinal));
            if (asked)
            {
                Assert.Equal(["list disk", "select disk 0", "detail disk"], File.ReadAllLines(Path.Combine(folder, "listdisk.txt")).Select(l => l.TrimEnd()));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Deploy_WithRecovery_ConfiguresWindowsRE_AndFallsBackToBios()
    {
        var deploy = NetworkKitScripts.Deploy(Settings(DiskLayoutKind.UefiGptWithRecovery, autoDetect: true));

        Assert.Contains("xcopy /h /y W:\\Windows\\System32\\Recovery\\Winre.wim R:\\Recovery\\WindowsRE\\", deploy, StringComparison.Ordinal);
        Assert.Contains("W:\\Windows\\System32\\Reagentc.exe /Setreimage /Path R:\\Recovery\\WindowsRE /Target W:\\Windows", deploy, StringComparison.Ordinal);
        Assert.Contains("set \"NTL_PART=%NTL_SRC%\\Scripts\\diskpart-bios.txt\"", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("goto ntl_fail_mismatch\r\n", deploy, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(DiskLayoutKind.BiosMbr, false)]
    [InlineData(DiskLayoutKind.BiosMbrWithRecovery, true)]
    public void Deploy_BiosLayout_UsesTheMbrScript(DiskLayoutKind layout, bool recovery)
    {
        var deploy = NetworkKitScripts.Deploy(Settings(layout));

        Assert.Contains("set \"NTL_PART=%NTL_SRC%\\Scripts\\diskpart-bios.txt\"", deploy, StringComparison.Ordinal);
        Assert.Contains("if \"%NTL_MODE%\"==\"BIOS\" goto ntl_layout_ok", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("diskpart-uefi.txt", deploy, StringComparison.Ordinal);
        Assert.Equal(recovery, deploy.Contains("Reagentc.exe /Setreimage /Path R:\\Recovery\\WindowsRE", StringComparison.Ordinal));
    }

    /// <summary>Début de deploy.cmd exécuté par cmd.exe : choix de l'image, puis arrêt avant toute action sur le poste.</summary>
    [WindowsFact]
    public void Deploy_Menu_SelectsTheImage()
    {
        AssertMenu("", local: false, @"\Images\install.wim|2||\Unattend\unattend.xml");
        AssertMenu("2", local: false, @"\Images\install.wim|3||\Unattend\unattend.xml");
        AssertMenu("3", local: true, @"\Images\serveur.swm|1|\Images\serveur*.swm|\Unattend\serveur.xml");
        AssertMenu("9 1", local: true, @"\Images\install.wim|2||\Unattend\unattend.xml");
    }

    private static void AssertMenu(string answers, bool local, string expected)
    {
        var share = Directory.CreateTempSubdirectory("ntlike-menu-").FullName;
        try
        {
            Assert.Equal(expected, RunMenu(share, answers, local));
        }
        finally
        {
            Directory.Delete(share, recursive: true);
        }
    }

    private static string RunMenu(string share, string answers, bool local)
    {
        Directory.CreateDirectory(Path.Combine(share, "Scripts"));
        Directory.CreateDirectory(Path.Combine(share, "Images"));
        Directory.CreateDirectory(Path.Combine(share, "work"));
        File.WriteAllText(Path.Combine(share, "Images", "install.wim"), string.Empty);
        File.WriteAllText(Path.Combine(share, "Images", "serveur.swm"), string.Empty);
        var settings = Settings() with { ImageIndex = 2, Menu = [("Windows 11 Pro", 2), ("Windows 11 Entreprise", 3)] };
        File.WriteAllText(Path.Combine(share, "Scripts", NetworkKitScripts.MenuFileName), NetworkKitScripts.MenuFile(settings));
        if (local)
        {
            File.WriteAllText(Path.Combine(share, "Scripts", NetworkKitScripts.LocalMenuFileName), "Serveur|Images\\serveur.swm|1|Unattend\\serveur.xml\r\n");
        }

        var script = NetworkKitScripts.Deploy(settings);
        var stop = script.IndexOf("wpeutil UpdateBootInfo", StringComparison.Ordinal);
        script = script[..stop] + "echo.\r\necho RESULT=%NTL_IMAGE%#%NTL_INDEX%#%NTL_SWM%#%NTL_UNATTEND%\r\nexit /b 0\r\n" + script[stop..];
        script = script.Replace("%~d0", share, StringComparison.Ordinal).Replace("X:\\NTLike", Path.Combine(share, "work"), StringComparison.Ordinal);
        var file = Path.Combine(share, "menu-test.cmd");
        File.WriteAllText(file, script);

        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c \"{file}\"") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false })!;
        foreach (var answer in answers.Split(' '))
        {
            process.StandardInput.WriteLine(answer);
        }

        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        var parts = Assert.Single(output.Split("\r\n"), l => l.StartsWith("RESULT=", StringComparison.Ordinal))["RESULT=".Length..].Split('#');
        Assert.Contains("  1. Windows 11 Pro", output, StringComparison.Ordinal);
        return string.Join('|', parts.Select(p => p.IndexOf(@"\Images\", StringComparison.Ordinal) is >= 0 and var i ? p[i..] : p.IndexOf(@"\Unattend\", StringComparison.Ordinal) is >= 0 and var u ? p[u..] : p));
    }

    [Fact]
    public void Deploy_SplitImage_UsesSwmFile()
    {
        var deploy = NetworkKitScripts.Deploy(Settings(image: @"Win11\Poste.swm"));

        Assert.Contains("set \"NTL_IMAGE=%NTL_SRC%\\Win11\\Poste.swm\"", deploy, StringComparison.Ordinal);
        Assert.Contains("/SWMFile:\"%NTL_SWM%\"", deploy, StringComparison.Ordinal);
    }

    [Fact]
    public void Diskpart_Uefi_CreatesEfiMsrWindowsAndRecovery()
    {
        var script = NetworkKitScripts.DiskpartUefi(Settings(DiskLayoutKind.UefiGptWithRecovery));

        Assert.Equal(
            new[]
            {
                "select disk 0", "clean", "convert gpt", "create partition efi size=300", "format quick fs=fat32 label=\"System\"", "assign letter=\"S\"",
                "create partition msr size=16", "create partition primary", "shrink minimum=1024", "format quick fs=ntfs label=\"Windows\"", "assign letter=\"W\"",
                "create partition primary", "format quick fs=ntfs label=\"Recovery\"", "assign letter=\"R\"", "set id=\"de94bba4-06d1-4d40-a16a-bfd50179d6ac\"",
                "gpt attributes=0x8000000000000001", "list volume", "exit",
            },
            script.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith("rem ", StringComparison.Ordinal)).ToArray());
    }

    [Fact]
    public void Diskpart_Bios_CreatesAnActiveSystemPartition()
    {
        var script = NetworkKitScripts.DiskpartBios(Settings(DiskLayoutKind.BiosMbr));

        Assert.Equal(
            new[]
            {
                "select disk 0", "clean", "create partition primary size=500", "format quick fs=ntfs label=\"System\"", "assign letter=\"S\"", "active",
                "create partition primary", "format quick fs=ntfs label=\"Windows\"", "assign letter=\"W\"", "list volume", "exit",
            },
            script.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith("rem ", StringComparison.Ordinal)).ToArray());
    }

    [Theory]
    [InlineData(DiskLayoutKind.BiosMbrWithRecovery, false)]
    [InlineData(DiskLayoutKind.UefiGptWithRecovery, true)]
    public void Diskpart_Bios_CreatesTheRecoveryPartitionAfterWindows(DiskLayoutKind layout, bool autoDetect)
    {
        var script = NetworkKitScripts.DiskpartBios(Settings(layout, autoDetect: autoDetect));

        Assert.Equal(
            new[]
            {
                "active", "create partition primary", "shrink minimum=1024", "format quick fs=ntfs label=\"Windows\"", "assign letter=\"W\"",
                "create partition primary", "format quick fs=ntfs label=\"Recovery\"", "assign letter=\"R\"", "set id=27", "list volume", "exit",
            },
            script.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).SkipWhile(l => l != "active").ToArray());
        Assert.DoesNotContain("gpt attributes", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Startnet_WaitsForAnAddressBeforeConnecting()
    {
        var startnet = NetworkKitScripts.Startnet(Settings());

        var wait = startnet.IndexOf("ipconfig | find \"IPv4\" | find /v \"169.254.\" >nul", StringComparison.Ordinal);
        var connect = startnet.IndexOf("net use %NTL_DRIVE%", startnet.IndexOf(":ntl_connect", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(wait > 0 && wait < connect);
        Assert.Contains("if %NTL_TRY% GEQ 3 goto ntl_connect_failed", startnet, StringComparison.Ordinal);
    }
}
