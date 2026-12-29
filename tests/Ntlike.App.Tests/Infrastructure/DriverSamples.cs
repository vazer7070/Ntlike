using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Ordinateur relevé par <see cref="IHardwareCollector"/>, sans interroger celui des tests.</summary>
public sealed class FakeHardwareCollector : IHardwareCollector
{
    public HardwareComputer Computer { get; set; } = DriverSamples.Latitude;

    public Exception? Failure { get; set; }

    public Task<HardwareComputer> ReadAsync(CancellationToken cancellationToken = default) => Failure is null ? Task.FromResult(Computer) : Task.FromException<HardwareComputer>(Failure);
}

/// <summary>Matériel et pilotes d'essai.</summary>
public static class DriverSamples
{
    public const string NetworkId = @"PCI\VEN_8086&DEV_550A&SUBSYS_0CB21028";
    public const string StorageId = @"PCI\VEN_8086&DEV_7D0B&SUBSYS_0CB21028";
    public const string FingerprintId = @"USB\VID_27C6&PID_633C";

    public static HardwareComputer Latitude { get; } = new()
    {
        Name = "PC-COMPTA-07",
        Manufacturer = "Dell Inc.",
        Model = "Latitude 5450",
        Sku = "0CB2",
        SerialNumber = "7XK2M44",
        Architecture = ImageArchitecture.Amd64,
        Devices =
        [
            Device("Intel(R) Ethernet Connection (18) I219-LM", "Net", NetworkId, @"PCI\VEN_8086&DEV_550A", @"PCI\CC_020000"),
            Device("Contrôleur RAID", null, StorageId, @"PCI\VEN_8086&DEV_7D0B", @"PCI\CC_010400"),
            Device("Goodix MOC Fingerprint", "Biometric", FingerprintId, null, @"USB\Class_FF"),
            Device("Intel(R) Graphics", "Display", @"PCI\VEN_8086&DEV_7D45&SUBSYS_0CB21028", @"PCI\VEN_8086&DEV_7D45", @"PCI\CC_030000"),
            Device("Contrôleur xHCI", "USB", @"PCI\VEN_8086&DEV_7E7D&SUBSYS_0CB21028", null, @"PCI\CC_0C0330"),
            Device("Realtek USB GbE (station d'accueil)", "Net", @"USB\VID_0BDA&PID_8153", null, @"USB\Class_FF") with { IsPresent = false },
        ],
        Disks =
        [
            new HardwareDisk { Number = 0, Model = "KIOXIA KXG80ZNV512G", SizeBytes = 512_110_190_592, Bus = "RAID", PartitionCount = 4 },
            new HardwareDisk { Number = 1, Model = "Samsung SSD 870", SizeBytes = 1_000_204_886_016, Bus = "SATA", PartitionCount = 1 },
        ],
    };

    public static HardwareComputer OptiPlex { get; } = new()
    {
        Name = "PC-ACCUEIL",
        Manufacturer = "Dell Inc.",
        Model = "OptiPlex 7010",
        SerialNumber = "5QR8T21",
        Architecture = ImageArchitecture.Amd64,
        Devices =
        [
            Device("Contrôleur xHCI", "USB", @"PCI\VEN_8086&DEV_7AE0&SUBSYS_0C521028", null, @"PCI\CC_0C0330"),
            Device("Contrôleur NVMe", "SCSIAdapter", @"PCI\VEN_144D&DEV_A80A&SUBSYS_A801144D", null, @"PCI\CC_010802"),
        ],
        Disks = [new HardwareDisk { Number = 0, Model = "Samsung PM9A1", SizeBytes = 256_060_514_304, Bus = "NVMe", PartitionCount = 3 }],
    };

    /// <summary>Pilotes fournis avec Windows : NVMe, xHCI et la carte réseau.</summary>
    public static DriverDatabase Windows { get; } = new(
        [
            new("stornvme.inf") { PublishedName = "stornvme.inf", ClassName = "SCSIAdapter", Provider = "Microsoft", Version = "10.0.26100.1150", Date = new DateOnly(2006, 6, 21) },
            new("usbxhci.inf") { PublishedName = "usbxhci.inf", ClassName = "USB", Provider = "Microsoft", Version = "10.0.26100.1150", Date = new DateOnly(2006, 6, 21) },
            new("e1dn.inf") { PublishedName = "e1dn.inf", ClassName = "Net", Provider = "Microsoft", Version = "12.19.2.45", Date = new DateOnly(2023, 5, 2) },
        ],
        [
            (@"PCI\CC_010802", new DriverDatabaseMatch("stornvme.inf", 0xFF, true)),
            (@"PCI\CC_0C0330", new DriverDatabaseMatch("usbxhci.inf", 0xFF, true)),
            (@"PCI\VEN_8086&DEV_550A", new DriverDatabaseMatch("e1dn.inf", 0xFF, true)),
        ]);

    public static string Json(params HardwareComputer[] computers) => new HardwareList { Computers = computers }.ToJson();

    public static string Inf(string id, string driverClass, string version = "20.2.6.1025") => $"""
        [Version]
        Signature = "$Windows NT$"
        Class = {driverClass}
        Provider = "Intel"
        DriverVer = 06/20/2025,{version}
        [Manufacturer]
        "Intel" = Models, NTamd64.10.0
        [Models.NTamd64.10.0]
        "Appareil" = Install, {id}
        """;

    private static HardwareDevice Device(string name, string? driverClass, string id, string? wider, string compatible) => new()
    {
        Name = name,
        Class = driverClass,
        HardwareIds = wider is null ? [id] : [id, wider],
        CompatibleIds = [compatible],
    };
}
