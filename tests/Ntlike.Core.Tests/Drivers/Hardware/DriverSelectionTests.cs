using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using static Ntlike.Core.Tests.Drivers.Hardware.HardwareSamples;

namespace Ntlike.Core.Tests.Drivers.Hardware;

public class DriverSelectionTests
{
    private static readonly DriverFile Net = Driver(@"D:\p\net\net.inf", Inf([@"PCI\VEN_8086&DEV_15FB"]));
    private static readonly DriverFile Raid = Driver(@"D:\p\raid\raid.inf", Inf([@"PCI\VEN_8086&DEV_A77F"], "SCSIAdapter"));
    private static readonly DriverFile Other = Driver(@"D:\p\other\other.inf", Inf([@"PCI\VEN_10EC&DEV_8168"]));

    private static IEnumerable<string> Skipped(IReadOnlyList<DriverFile> drivers, HardwareComputer computer, ImageTargets image = ImageTargets.Install) =>
        DriverSelection.NotNeeded(drivers, [computer], image).Select(s => s.Driver.FileName);

    [Fact]
    public void OnlyTheDriversOfTheDevices_Stay_PerImage()
    {
        var display = Driver(@"D:\p\gfx\gfx.inf", Inf([@"PCI\VEN_8086&DEV_7D55"], "Display"));
        DriverFile[] drivers = [Net, Raid, Other, display];

        Assert.Equal(["other.inf"], Skipped(drivers, Computer(Network, Storage, Display)));
        Assert.Equal(["other.inf", "gfx.inf"], Skipped(drivers, Computer(Network, Storage, Display), ImageTargets.WinRE));
    }

    [Fact]
    public void ExtensionComponentAndCopiedInf_FollowTheKeptDriver()
    {
        const string Components = """
            CopyINF = copied.inf
            [Install.NT.Components]
            AddComponent = panel,,Panel_Component
            [Panel_Component]
            ComponentIds = VID_CONTOSO&PID_PANEL
            """;
        var main = Driver(@"D:\p\main.inf", Inf([@"PCI\VEN_8086&DEV_15FB"], install: Components));
        var extension = Driver(@"D:\p\ext\ext.inf", Inf([@"PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028"], "Extension"));
        var component = Driver(@"D:\p\swc\panel.inf", Inf([@"SWC\VID_CONTOSO&PID_PANEL"], "SoftwareComponent"));
        var orphan = Driver(@"D:\p\swc\orphan.inf", Inf([@"SWC\VID_CONTOSO&PID_OTHER"], "SoftwareComponent"));
        var copied = Driver(@"D:\p\copied.inf", Inf([@"PCI\VEN_1111&DEV_2222"]));
        var otherExtension = Driver(@"D:\p\ext\ext2.inf", Inf([@"PCI\VEN_8086&DEV_15FB&SUBSYS_99991028"], "Extension"));

        Assert.Equal(["orphan.inf", "ext2.inf"], Skipped([main, extension, component, orphan, copied, otherExtension], Computer(Network)));
    }

    [Fact]
    public void BusThatTheListCannotShow_KeepsItsDrivers()
    {
        var audio = Driver(@"D:\p\audio.inf", Inf([@"INTELAUDIO\FUNC_01&VEN_10EC&DEV_0236"], "MEDIA"));
        var device = new HardwareDevice { Name = "Realtek Audio", HardwareIds = [@"INTELAUDIO\FUNC_01&VEN_10EC&DEV_0257"] };

        // Relevé sans pilote audio : le codec n'y est pas encore, son pilote reste. Relevé avec un autre codec : le pilote est inutile.
        Assert.Empty(Skipped([audio], Computer(Network)));
        Assert.Equal(["audio.inf"], Skipped([audio], Computer(Network, device)));
        Assert.Equal(["audio.inf"], Skipped([audio], Computer(Network), ImageTargets.WinRE));
    }

    [Fact]
    public void ListMadeInWindowsPE_OrWithAControllerWithoutDriver_KeepsTheDriversBehindIt()
    {
        var touchpad = Driver(@"D:\p\elan.inf", Inf([@"HID\ELAN0676&COL01"], "Mouse"));
        var keyboard = new HardwareDevice { Name = "Clavier USB", HardwareIds = [@"HID\VID_046D&PID_C31C"], InstanceId = @"HID\VID_046D&PID_C31C\1" };
        var controller = new HardwareDevice { Name = "PCI Device", Problem = 28, HardwareIds = [@"PCI\VEN_8086&DEV_51E8"], InstanceId = @"PCI\VEN_8086&DEV_51E8\3" };

        Assert.Empty(Skipped([touchpad], Computer(keyboard, controller) with { Origin = HardwareOrigin.WinPE }));
        Assert.Empty(Skipped([touchpad], Computer(keyboard, controller)));
        Assert.Equal(["elan.inf"], Skipped([touchpad], Computer(keyboard, controller with { Problem = 0 })));
        Assert.Equal(["elan.inf"], Skipped([touchpad], Computer(keyboard, controller with { IsPresent = false })));
    }

    /// <summary>Get-PnpDevice et msinfo32 ne donnent que l'instance : les identifiants de classe des .inf (<c>CC_0104</c>) n'y sont jamais.</summary>
    [Theory]
    [InlineData("SCSIAdapter", "Net")]
    [InlineData(null, null)]
    public void DerivedIdentifiers_KeepTheDriversThatMayServe(string? storageClass, string? networkClass)
    {
        static HardwareDevice Derived(string name, string? deviceClass, string instance)
        {
            var (hardware, compatible) = DeviceIds.FromInstance(instance);
            return new HardwareDevice { Name = name, Class = deviceClass, InstanceId = instance, HardwareIds = hardware, CompatibleIds = compatible, AreIdsDerived = true };
        }

        var computer = Computer(
            Derived("Intel RST VMD", storageClass, @"PCI\VEN_8086&DEV_467F&SUBSYS_0A1F1028&REV_01\3&1&0&70"),
            Derived("Intel I219-LM", networkClass, @"PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028&REV_20\3&1&0&FE"),
            Derived("Intel(R) Wi-Fi 6E AX211", networkClass, @"PCI\VEN_8086&DEV_51F0&SUBSYS_00908086&REV_01\3&1&0&A3"),
            Derived("Souris", null, @"USB\VID_046D&PID_C077\6&1"),
            Derived("Contrôleur", null, @"ACPI\INT34C5\0"));
        DriverFile[] drivers =
        [
            Driver(@"D:\p\iaStorVD.inf", Inf([@"PCI\VEN_8086&DEV_467F&CC_0104"], "SCSIAdapter")),
            Driver(@"D:\p\e1d.inf", Inf([@"PCI\VEN_8086&DEV_15FB"])),
            Driver(@"D:\p\classe.inf", Inf([@"PCI\VEN_8086&CC_0108"], "HDC")),
            Driver(@"D:\p\wifi.inf", Inf([@"PCI\VEN_8086&DEV_51F0"])),
            Driver(@"D:\p\souris.inf", Inf([@"USB\VID_046D&PID_C077&REV_7200"], "Mouse")),
            Driver(@"D:\p\autre.inf", Inf([@"PCI\VEN_8086&DEV_A77F&CC_0104", @"PCI\VEN_144D&CC_0108"], "SCSIAdapter")),
            Driver(@"D:\p\sous-systeme.inf", Inf([@"PCI\VEN_8086&DEV_467F&SUBSYS_99991028&CC_0104"], "SCSIAdapter")),
            Driver(@"D:\p\acpi.inf", Inf([@"ACPI\VEN_INT&DEV_1111", @"USB\VID_046D&PID_C534"], "System")),
        ];

        Assert.Equal(["autre.inf", "sous-systeme.inf", "acpi.inf"], Skipped(drivers, computer));
        foreach (var image in new[] { ImageTargets.WinRE, ImageTargets.BootSetup })
        {
            Assert.Equal(["wifi.inf", "souris.inf", "autre.inf", "sous-systeme.inf", "acpi.inf"], Skipped(drivers, computer, image));
        }
    }

    [Fact]
    public void BootImage_KeepsFibreChannel_AndAnUnknownUsbNetworkCard()
    {
        var fibre = new HardwareDevice { Name = "QLogic", Class = "SCSIAdapter", HardwareIds = [@"PCI\VEN_1077&DEV_2432"], CompatibleIds = [@"PCI\CC_0C0400", @"PCI\CC_0C04"] };
        var card = new HardwareDevice { Name = "USB 10/100/1000 LAN", HardwareIds = [@"USB\VID_0BDA&PID_8153"], CompatibleIds = [@"USB\Class_FF&SubClass_FF&Prot_00", @"USB\Class_FF"] };
        DriverFile[] drivers = [Driver(@"D:\p\ql2300.inf", Inf([@"PCI\VEN_1077&DEV_2432"], "SCSIAdapter")), Driver(@"D:\p\rtux64.inf", Inf([@"USB\VID_0BDA&PID_8153"]))];

        Assert.Empty(Skipped(drivers, Computer(fibre, card), ImageTargets.WinRE));
        Assert.True((fibre with { Class = null }).IsStorage);

        // La classe, connue, dit que ce n'est pas une carte réseau.
        Assert.Equal(["rtux64.inf"], Skipped(drivers, Computer(fibre, card with { Class = "Biometric" }), ImageTargets.WinRE));
    }

    [Fact]
    public void ComputerOfAnotherArchitecture_DoesNotCount()
    {
        var arm = Computer(Storage) with { Architecture = ImageArchitecture.Arm64, SerialNumber = "ARM0001" };
        IEnumerable<string> Skipped(params HardwareComputer[] computers) => DriverSelection.NotNeeded([Net, Raid], computers, ImageTargets.Install, ImageArchitecture.Amd64).Select(s => s.Driver.FileName);

        Assert.Equal(["raid.inf"], Skipped(Computer(Network), arm));
        Assert.Empty(Skipped(arm));
    }

    [Fact]
    public void InfThatSaysNothing_Stays()
    {
        var silent = Driver(@"D:\p\pack.inf", "[Version]\nSignature=\"$Windows NT$\"\n[DefaultInstall]\nCopyFiles=X\n");

        Assert.Empty(Skipped([silent], Computer(Network)));
        Assert.Equal(["arm.inf"], Skipped([Driver(@"D:\p\arm.inf", Inf([@"PCI\VEN_8086&DEV_15FB"], decoration: "NTarm64"))], Computer(Network)));
    }

    [Fact]
    public void Duplicates_KeepTheBest_ButNeverLoseADevice()
    {
        var best = Driver(@"D:\a\net.inf", Inf([@"PCI\VEN_8086&DEV_15FB", @"PCI\VEN_8086&DEV_15FC"], date: "01/01/2025", version: "2.0"));
        var same = Driver(@"D:\b\net.inf", Inf([@"PCI\VEN_8086&DEV_15FB", @"PCI\VEN_8086&DEV_15FC"], date: "01/01/2025", version: "2.0"));
        var older = Driver(@"D:\c\net.inf", Inf([@"PCI\VEN_8086&DEV_15FB"], date: "01/01/2024", version: "1.0"));
        var olderWithMore = Driver(@"D:\d\net.inf", Inf([@"PCI\VEN_8086&DEV_1111"], date: "01/01/2023", version: "0.9"));
        var stranger = Driver(@"D:\e\net.inf", Inf([@"PCI\VEN_8086&DEV_15FB"], date: "01/01/2020", provider: "Fabrikam"));

        var skipped = DriverSelection.Duplicates([older, best, same, olderWithMore, stranger]);

        Assert.Equal([(@"D:\b\net.inf", DriverSkipReason.Duplicate), (@"D:\c\net.inf", DriverSkipReason.OlderVersion)], skipped.Select(s => (s.Driver.Path, s.Reason)));
        Assert.All(skipped, s => Assert.Same(best, s.ReplacedBy));
    }

    [Fact]
    public void Size_CountsOnlyTheFoldersThatAreNotUsed()
    {
        var inputs = new InMemoryPlanInputs()
            .AddFile(@"D:\p\other\other.inf", 10).AddFile(@"D:\p\other\x64\other.sys", 1000)
            .AddFile(@"D:\p\other\net\net.inf", 5).AddFile(@"D:\p\other\net\net.sys", 500)
            .AddFile(@"D:\p\raid\raid.inf", 7);
        var kept = Driver(@"D:\p\other\net\net.inf", Inf([@"PCI\VEN_8086&DEV_15FB"]));

        Assert.Equal(1010, DriverSelection.SizeOf(inputs, [Other], [kept]));
        Assert.Equal(1010 + 7, DriverSelection.SizeOf(inputs, [Other, Raid], [kept]));
        Assert.Equal(0, DriverSelection.SizeOf(inputs, [Other], [kept, Driver(@"D:\p\other\b.inf", Inf([@"PCI\VEN_1&DEV_1"]))]));

        // Un pilote gardé à la racine ne prend pas les fichiers des dossiers voisins.
        Assert.Equal(1515, DriverSelection.SizeOf(inputs, [Other], [Driver(@"D:\p\racine.inf", Inf([@"PCI\VEN_1&DEV_1"]))]));
    }
}
