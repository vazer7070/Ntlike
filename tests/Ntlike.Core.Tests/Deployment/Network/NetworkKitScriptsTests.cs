using System.Diagnostics;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Network;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Deployment.Disks;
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
        Assert.Contains("if defined NTL_DISK if /i \"%NTL_ANSWER%\"==\"OUI\" goto ntl_confirmed", deploy, StringComparison.Ordinal);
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

        Assert.Contains("if \"%NTL_CODE%\"==\"10\" goto ntl_wipe", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("/Add-Driver", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("wpeutil reboot\r\n", deploy, StringComparison.Ordinal);
        Assert.Contains("tapez wpeutil reboot pour redemarrer", deploy, StringComparison.Ordinal);
    }

    [Fact]
    public void Deploy_ChoosesTheDiskImmediatelyBeforePartitioning()
    {
        var deploy = NetworkKitScripts.Deploy(Settings(confirm: false) with { DiskId = 2 });
        var check = deploy.IndexOf("\"%NTL_SRC%\\Scripts\\disks.vbs\" \"%NTL_WORK%\" \"%NTL_PART%\" %NTL_SRC% %NTL_NEED% %NTL_ASKED%", StringComparison.Ordinal);
        var stop = deploy.IndexOf("if \"%NTL_CODE%\"==\"13\" goto ntl_fail_target", StringComparison.Ordinal);
        var ask = deploy.IndexOf("set /p \"NTL_ANSWER=Tapez OUI", StringComparison.Ordinal);
        var copy = deploy.IndexOf(":ntl_wipe\r\nset \"NTL_PART=%NTL_WORK%\\partition.txt\"\r\n", StringComparison.Ordinal);
        var wipe = deploy.IndexOf("diskpart /s \"%NTL_PART%\"", StringComparison.Ordinal);
        Assert.True(check > 0 && check < stop && stop < ask && ask < copy && copy < wipe);
        Assert.Contains("if not defined NTL_DISK set \"NTL_DISK=2\"", deploy, StringComparison.Ordinal);
        Assert.Contains(":ntl_fail_target\r\n", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("goto ntl_wipe\r\n", NetworkKitScripts.Deploy(Settings()), StringComparison.Ordinal);
    }

    [Fact]
    public void Deploy_WithARule_HasNoNumberOfItsOwn()
    {
        var settings = Settings(DiskLayoutKind.UefiGptWithRecovery, autoDetect: true) with { DiskId = 2, RequiredGb = 27, Disk = new() { Choice = TargetDiskChoice.Smallest } };
        var deploy = NetworkKitScripts.Deploy(settings);
        Assert.DoesNotContain("NTL_DISK=2", deploy, StringComparison.Ordinal);
        Assert.Contains("set \"NTL_NEED=0\"\r\nif /i \"%NTL_IMAGE%\"==\"%NTL_SRC%\\Images\\install.wim\" set \"NTL_NEED=27\"\r\n", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("NTL_KEEP goto", deploy, StringComparison.Ordinal);
        foreach (var script in new[] { NetworkKitScripts.DiskpartUefi(settings), NetworkKitScripts.DiskpartBios(settings) })
        {
            Assert.DoesNotContain(script.Split("\r\n"), l => l.StartsWith("select disk", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Deploy_KeepingPartitions_RemakesOnlyTheBootFilesOfWindows()
    {
        var keep = new TargetDiskOptions { KeepOtherPartitions = true };
        var deploy = NetworkKitScripts.Deploy(Settings(DiskLayoutKind.UefiGptWithRecovery) with { Disk = keep });
        Assert.Contains("if not defined NTL_KEEP goto ntl_boot_clean\r\nif exist S:\\EFI\\Microsoft\\ rd /s /q S:\\EFI\\Microsoft\r\n", deploy, StringComparison.Ordinal);
        Assert.Contains("if not exist R:\\ goto ntl_no_recovery\r\n", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("rd /s", NetworkKitScripts.Deploy(Settings(DiskLayoutKind.UefiGptWithRecovery)), StringComparison.Ordinal);
    }

    /// <summary>
    /// Choix du disque de deploy.cmd exécuté par cmd.exe, disks.vbs et diskpart remplacés. Arguments : confirmation demandée par le
    /// preset, codes successifs de disks.vbs (« absent » : WinPE sans VBScript), code de diskpart, réponses tapées, résultat.
    /// </summary>
    [CmdFact]
    public void Deploy_TargetCheck_WipesAsksOrStops()
    {
        AssertTarget(false, "10", 0, [], "WIPE 4");
        AssertTarget(false, "11", 0, ["OUI"], "WIPE 4");
        AssertTarget(false, "11", 0, ["non"], "CANCEL");
        AssertTarget(false, "11", 0, [""], "CANCEL");
        AssertTarget(false, "12", 0, [""], "CANCEL");
        AssertTarget(false, "12", 0, ["OUI"], "CANCEL");
        AssertTarget(false, "13", 0, ["OUI"], "STOP");
        AssertTarget(false, "1", 0, ["OUI"], "WIPE 0");
        AssertTarget(false, "1", 0, ["non"], "CANCEL");
        AssertTarget(false, "absent", 0, ["OUI"], "WIPE 0");
        AssertTarget(false, "absent", 0, [""], "CANCEL");
        AssertTarget(true, "10", 0, ["OUI"], "WIPE 4");
        AssertTarget(true, "10", 0, ["oui"], "WIPE 4");
        AssertTarget(true, "absent", 0, ["OUI"], "WIPE 0");

        // Un autre numéro se tape, puis se confirme.
        AssertTarget(false, "12", 0, ["7", "OUI"], "WIPE 7");
        AssertTarget(true, "10", 0, ["7", "OUI"], "WIPE 7");
        AssertTarget(true, "10", 0, ["7", "non"], "CANCEL");
        AssertTarget(true, "absent", 0, ["7", "OUI"], "WIPE 7");

        // diskpart ne trouve pas le disque : rien à confirmer.
        AssertTarget(true, "absent", 5, ["OUI"], "CANCEL");
        AssertTarget(false, "1", 5, ["7", "OUI"], "CANCEL");
    }

    private static void AssertTarget(bool confirm, string check, int diskpart, string[] answers, string expected)
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-target-").FullName;
        try
        {
            var native = WindowsPrograms.PathOf(folder);
            var script = NetworkKitScripts.Deploy(Settings(confirm: confirm));
            var start = script.IndexOf(":ntl_layout_ok", StringComparison.Ordinal);
            var end = script.IndexOf("call :ntl_log \"Partitionnement du disque", StringComparison.Ordinal);
            var labels = script.IndexOf(":ntl_log\r\n", StringComparison.Ordinal);
            var body = script[start..end]
                .Replace("X:\\Windows\\System32\\cscript.exe", native + "\\cscript.cmd", StringComparison.Ordinal)
                .Replace("\"%NTL_CSCRIPT%\" //Nologo //E:vbscript \"%NTL_SRC%\\Scripts\\disks.vbs\" \"%NTL_WORK%\"", "cmd /d /c %NTL_CSCRIPT% -", StringComparison.Ordinal)
                .Replace("diskpart /s \"%NTL_WORK%\\listdisk.txt\"", "cmd /d /c " + native + "\\diskpart.cmd", StringComparison.Ordinal)
                .Replace("set /p \"NTL_ANSWER=", "call :answer \"", StringComparison.Ordinal);
            const string Filter = "find /i /v \"select disk\" <\"%NTL_PART%\"";
            Assert.Contains(Filter, body, StringComparison.Ordinal);
            if (!OperatingSystem.IsWindows())
            {
                // Le find de Wine ne connaît ni /i ni /v.
                body = body.Replace(Filter, "echo clean", StringComparison.Ordinal);
            }

            for (var i = 0; i < answers.Length; i++)
            {
                File.WriteAllText(Path.Combine(folder, "answer" + (i + 1) + ".txt"), answers[i] + "\r\n");
            }

            File.WriteAllText(
                Path.Combine(folder, "deploy.cmd"),
                "@echo off\r\nset \"NTL_WORK=" + native + "\"\r\nset \"NTL_LOG=" + native + "\\deploy.log\"\r\nset \"NTL_SRC=Z:\"\r\nset \"NTL_NEED=0\"\r\nset \"NTL_PART=" + native + "\\part.txt\"\r\n"
                + "cmd /c exit 1\r\n" + body + "echo RESULT=WIPE %NTL_DISK% %NTL_PART%\r\nexit /b 0\r\n:ntl_fail_target\r\necho RESULT=STOP\r\nexit /b 1\r\n:ntl_cancelled\r\necho RESULT=CANCEL\r\nexit /b 2\r\n"
                + ":answer\r\necho %~1\r\nset /a NTL_TURN+=1 >nul\r\nif exist " + native + "\\answer%NTL_TURN%.txt set /p \"NTL_ANSWER=\" <" + native + "\\answer%NTL_TURN%.txt\r\nexit /b 0\r\n"
                + script[labels..]);
            File.WriteAllText(Path.Combine(folder, "part.txt"), "select disk 0\r\nclean\r\n");
            File.WriteAllText(Path.Combine(folder, "diskpart.cmd"), "@echo INVENTAIRE DISKPART\r\n@exit /b " + diskpart + "\r\n");
            if (check != "absent")
            {
                // Un numéro tapé (cinquième argument) donne une confirmation, comme le vrai script.
                File.WriteAllText(
                    Path.Combine(folder, "cscript.cmd"),
                    "@echo off\r\necho INVENTAIRE WMI %*\r\nif not \"%5\"==\"\" goto typed\r\n>" + native + "\\disk.txt echo DISK=4\r\n>" + native + "\\partition.txt echo select disk 4\r\nexit /b " + check
                    + "\r\n:typed\r\n>" + native + "\\disk.txt echo DISK=%5\r\n>" + native + "\\partition.txt echo select disk %5\r\n" + (check == "1" ? "exit /b 1" : "exit /b 11") + "\r\n");
            }

            var (_, output) = WindowsPrograms.Run(WindowsPrograms.Cmd!, ["/d", "/c", native + "\\deploy.cmd"]);
            Assert.True(output.Contains("RESULT=" + expected, StringComparison.Ordinal), $"{confirm} {check} {diskpart} {string.Join('|', answers)} : attendu {expected}\n{output}");
            var log = File.ReadAllText(Path.Combine(folder, "deploy.log"));
            var listed = check is "1" or "absent";
            Assert.Equal(check != "absent", log.Contains("INVENTAIRE WMI", StringComparison.Ordinal));
            Assert.Equal(listed, log.Contains("INVENTAIRE DISKPART", StringComparison.Ordinal));
            if (expected.StartsWith("WIPE", StringComparison.Ordinal))
            {
                var plan = File.ReadAllLines(Path.Combine(folder, "partition.txt")).Select(l => l.TrimEnd()).ToList();
                Assert.Equal("select disk " + expected[5..], plan[0]);
                Assert.Equal(listed ? ["clean"] : [], plan.Skip(1));
            }

            if (listed && answers.All(a => a is not "7"))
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
