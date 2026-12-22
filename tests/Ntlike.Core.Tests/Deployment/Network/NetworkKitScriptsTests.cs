using Ntlike.Core.Deployment.Network;
using Ntlike.Core.Presets;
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
        Assert.Contains("copy /y \"%NTL_SRC%\\Unattend\\unattend.xml\" W:\\Windows\\Panther\\unattend.xml >nul", deploy, StringComparison.Ordinal);
        Assert.Contains("if exist W:\\Windows\\System32\\bcdboot.exe set \"NTL_BCDBOOT=W:\\Windows\\System32\\bcdboot.exe\"", deploy, StringComparison.Ordinal);
        Assert.Contains("\"%NTL_BCDBOOT%\" W:\\Windows /s S: /f %NTL_MODE%%NTL_BOOTEX%", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("/bootex", deploy, StringComparison.Ordinal);
        Assert.Contains("copy /y \"%NTL_WORK%\\*.log\" W:\\Windows\\Logs\\NTLike\\", deploy, StringComparison.Ordinal);
        Assert.Contains("wpeutil reboot\r\n", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("Reagentc", deploy, StringComparison.Ordinal);
    }

    [Fact]
    public void Deploy_WithoutConfirmationDriversOrReboot()
    {
        var deploy = NetworkKitScripts.Deploy(Settings(confirm: false, drivers: false, reboot: false));

        Assert.DoesNotContain("set /p", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("/Add-Driver", deploy, StringComparison.Ordinal);
        Assert.DoesNotContain("wpeutil reboot\r\n", deploy, StringComparison.Ordinal);
        Assert.Contains("tapez wpeutil reboot pour redemarrer", deploy, StringComparison.Ordinal);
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

    [Fact]
    public void Deploy_SplitImage_UsesSwmFile()
    {
        var deploy = NetworkKitScripts.Deploy(Settings(image: @"Win11\Poste.swm"));

        Assert.Contains("set \"NTL_SWM=%NTL_SRC%\\Win11\\Poste*.swm\"", deploy, StringComparison.Ordinal);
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
