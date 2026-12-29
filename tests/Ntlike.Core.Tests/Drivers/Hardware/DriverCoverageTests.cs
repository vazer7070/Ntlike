using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using static Ntlike.Core.Tests.Drivers.Hardware.HardwareSamples;

namespace Ntlike.Core.Tests.Drivers.Hardware;

public class DriverCoverageTests
{
    private const string Exact = @"PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028";
    private const string Model = @"PCI\VEN_8086&DEV_15FB";

    private static DriverDatabase Database(params (string Id, string Inf, int Score, bool IsHardware)[] entries) => new(
        [.. entries.Select(e => e.Inf).Distinct().Select(i => i.StartsWith("oem", StringComparison.Ordinal)
            ? new ImageDriverInfo("tiers.inf") { PublishedName = i, Version = "9.0", Provider = "Tiers", ClassName = i == "oem9.inf" ? "Extension" : "Net" }
            : new ImageDriverInfo(i) { Version = "10.0.26100.1", Provider = "Microsoft", Date = new DateOnly(2006, 6, 21) })],
        entries.Select(e => (e.Id, new DriverDatabaseMatch(e.Inf, e.Score, e.IsHardware))));

    private static DeviceCoverage Cover(HardwareDevice device, DriverDatabase? database, params DriverFile[] drivers) => DriverCoverage.Cover(device, new DriverIndex(drivers), database);

    [Theory]
    [InlineData(true, 1, true, 0, 0x0001u)]
    [InlineData(true, 1, false, 4, 0x1001u)]
    [InlineData(false, 2, true, 0, 0x2002u)]
    [InlineData(false, 2, false, 3, 0x3302u)]
    public void IdentifierScore_FollowsTheDocumentedTable(bool deviceHardware, int devicePosition, bool infHardware, int infPosition, uint expected) =>
        Assert.Equal(expected, DriverCoverage.IdentifierScore(deviceHardware, devicePosition, infHardware, infPosition));

    [Fact]
    public void Rank_PutsSignatureThenFeatureThenIdentifier()
    {
        Assert.Equal(0x00FF0001u, DriverCoverage.Rank(0xFF, 0x0001, isSigned: true));
        Assert.True(DriverCoverage.Rank(0x40, 0x3000, isSigned: true) < DriverCoverage.Rank(0xFF, 0x0000, isSigned: true));
        Assert.True(DriverCoverage.Rank(0xFF, 0x3FFF, isSigned: true) < DriverCoverage.Rank(0x00, 0x0000, isSigned: false));
    }

    [Fact]
    public void HardwareId_WinsOverANewerCompatibleMatch()
    {
        var exact = Driver(@"D:\a\exact.inf", Inf([Exact], date: "01/01/2020"));
        var newer = Driver(@"D:\b\newer.inf", Inf([Model], date: "01/01/2026", version: "9.0"));

        var coverage = Cover(Network, null, newer, exact);

        Assert.Equal((DriverCoverageState.Covered, "exact.inf", Exact), (coverage.State, coverage.Best!.InfName, coverage.Best.Id));
        Assert.Equal(["newer.inf"], coverage.Others.Select(o => o.InfName));
    }

    [Fact]
    public void SameRank_DateThenVersionDecide()
    {
        var old = Driver(@"D:\a\old.inf", Inf([Model], date: "01/01/2024", version: "9.0"));
        var recent = Driver(@"D:\b\recent.inf", Inf([Model], date: "01/01/2025", version: "1.0"));
        var higher = Driver(@"D:\c\higher.inf", Inf([Model], date: "01/01/2025", version: "1.0.10"));

        Assert.Equal(["higher.inf", "recent.inf", "old.inf"], [Cover(Network, null, old, recent, higher).Best!.InfName, .. Cover(Network, null, old, recent, higher).Others.Select(o => o.InfName)]);
    }

    [Fact]
    public void FeatureScore_WinsOverTheIdentifier()
    {
        var plain = Driver(@"D:\a\plain.inf", Inf([Exact]));
        var featured = Driver(@"D:\b\featured.inf", Inf([Model], install: "FeatureScore = E0"));

        Assert.Equal("featured.inf", Cover(Network, null, plain, featured).Best!.InfName);
    }

    [Fact]
    public void WithoutImage_AnUnknownDeviceIsToCheck_NotMissing()
    {
        Assert.Equal(DriverCoverageState.Unknown, Cover(Network, null).State);
        Assert.Equal(DriverCoverageState.Missing, Cover(Network, Database((@"PCI\VEN_10EC&DEV_8168", "netrtl.inf", 0xFF, true))).State);
    }

    [Fact]
    public void InboxDriver_CoversOrIsOnlyGeneric()
    {
        var covered = Cover(Network, Database((Model, "net1ix64.inf", 0xFF, true)));
        Assert.Equal((DriverCoverageState.Windows, "Windows", "10.0.26100.1"), (covered.State, covered.Best!.Source, covered.Best.Version));

        Assert.Equal(DriverCoverageState.Generic, Cover(Display, Database((@"PCI\CC_0300", "display.inf", 0xFB, false))).State);

        // Le pilote de classe d'un contrôleur de stockage est celui qu'il lui faut.
        Assert.Equal(DriverCoverageState.Windows, Cover(Storage, Database((@"PCI\CC_0104", "storahci.inf", 0xFF, true))).State);
    }

    [Fact]
    public void AddedDriver_IsCompared_WithTheOneOfWindows()
    {
        var added = Driver(@"D:\a\net.inf", Inf([Model], date: "01/01/2020"));

        // À rang égal, la date l'emporte ; un identifiant plus précis de Windows bat un pilote plus récent.
        Assert.Equal(DriverCoverageState.Covered, Cover(Network, Database((Model, "inbox.inf", 0xFF, true)), added).State);
        Assert.Equal(DriverCoverageState.Windows, Cover(Network, Database((Exact, "inbox.inf", 0xFF, true)), added).State);
    }

    [Fact]
    public void ThirdPartyDriverOfTheImage_CoversTheDevice()
    {
        var coverage = Cover(Network, Database((Exact, "oem3.inf", 0xFF, true), (Exact, "oem9.inf", 0xFF, true)));

        Assert.Equal((DriverCoverageState.Covered, "tiers.inf", "Image"), (coverage.State, coverage.Best!.InfName, coverage.Best.Source));
        Assert.Single(coverage.Extensions);
    }

    [Fact]
    public void Extension_NeverCoversAlone_AndOnlyTheNewestStays()
    {
        const string Id = "ExtensionId = {11111111-2222-3333-4444-555555555555}";
        var older = Driver(@"D:\a\ext1.inf", Inf([Exact], "Extension", "01/01/2024", header: Id));
        var newer = Driver(@"D:\b\ext2.inf", Inf([Exact], "Extension", "01/01/2025", header: Id));

        var coverage = Cover(Network, Database(), older, newer);

        Assert.Equal(DriverCoverageState.Missing, coverage.State);
        Assert.Equal(["ext2.inf"], coverage.Extensions.Select(e => e.InfName));
    }

    [Fact]
    public void DriverOfAnotherWindows_DoesNotCover()
    {
        Assert.Equal(DriverCoverageState.Missing, Cover(Network, Database(), Driver(@"D:\a\net.inf", Inf([Model], decoration: "NTamd64.10.0...26200"))).State);
        Assert.Equal(DriverCoverageState.Missing, Cover(Network, Database(), Driver(@"D:\a\net.inf", Inf([Model], decoration: "NTarm64"))).State);
    }

    [Fact]
    public void Model_HasOneGroupPerImage_AndWinPEOnlyNeedsStorageAndNetwork()
    {
        var model = new HardwareList { Computers = [Computer(Network, Storage, Display, Disk)] }.Models().Single();
        var network = Driver(@"D:\a\net.inf", Inf([Model]));
        var storage = Driver(@"D:\a\stor.inf", Inf([@"PCI\VEN_8086&DEV_A77F"], "SCSIAdapter"));

        var coverage = DriverCoverage.Of(model, [
            new CoverageImage(ImageTargets.Install, [network, storage], Database((@"PCI\CC_0300", "display.inf", 0xFB, false))),
            new CoverageImage(ImageTargets.BootWinPE, [network], Database()),
        ]);

        Assert.Equal("Dell Latitude 5450", coverage.Model.Name);
        Assert.Equal([3, 2], coverage.Images.Select(i => i.Devices.Count));
        Assert.Equal([false, false], coverage.Images.Select(i => i.IsComplete));
        Assert.Equal("Carte graphique", Assert.Single(coverage.Images[0].Generic).Device.Name);
        Assert.Equal(["1 pilote générique", "1 sans pilote"], coverage.Images.Select(PresetCoverage.TextOf));
        Assert.Equal("Contrôleur RAID", Assert.Single(coverage.Images[1].Missing).Device.Name);
        Assert.Equal((false, 1), (coverage.IsComplete, coverage.MissingCount));
    }

    [Fact]
    public void HiddenDevice_DoesNotMakeAModelIncomplete()
    {
        var model = new HardwareList { Computers = [Computer(Network, Storage with { IsPresent = false })] }.Models().Single();

        var coverage = DriverCoverage.Of(model, [new CoverageImage(ImageTargets.Install, [Driver(@"D:\a\net.inf", Inf([Model]))], Database())]);

        Assert.True(coverage.IsComplete);
        Assert.Contains(coverage.Images[0].Devices, d => d.State == DriverCoverageState.Missing);
    }

    /// <summary>Get-PnpDevice et msinfo32 : les identifiants de classe manquent, et c'est par eux que Windows sert ces périphériques.</summary>
    [Fact]
    public void DerivedIdentifiers_NeverProveThatADriverIsMissing()
    {
        var nvme = new HardwareDevice { Name = "Contrôleur NVM Express standard", InstanceId = @"PCI\VEN_144D&DEV_A80A&REV_00\4&1", HardwareIds = [@"PCI\VEN_144D&DEV_A80A&REV_00"], AreIdsDerived = true };
        var database = Database((@"PCI\CC_010802", "stornvme.inf", 0xFF, true), (@"PCI\CC_0300", "display.inf", 0xFB, false));

        Assert.Equal(DriverCoverageState.Unknown, Cover(nvme, database).State);
        Assert.Equal(DriverCoverageState.Missing, Cover(nvme with { AreIdsDerived = false }, database).State);

        // Le pilote que l'ordinateur emploie est dans l'image.
        var used = Cover(nvme with { DriverInf = "stornvme.inf" }, database);
        Assert.Equal((DriverCoverageState.Windows, "stornvme.inf"), (used.State, used.Best!.InfName));
        Assert.Equal(DriverCoverageState.Generic, Cover(nvme with { DriverInf = "display.inf" }, database).State);
        Assert.Equal(DriverCoverageState.Unknown, Cover(nvme with { DriverInf = "oem3.inf" }, database).State);
    }

    [Fact]
    public void BootImage_CountsADeviceOfUnknownKind_WhenItsDriverIsForStorageOrNetwork()
    {
        var card = new HardwareDevice { Name = "USB LAN", InstanceId = @"USB\VID_0BDA&PID_8153\1", HardwareIds = [@"USB\VID_0BDA&PID_8153"], AreIdsDerived = true };
        var mouse = new HardwareDevice { Name = "Souris", InstanceId = @"USB\VID_046D&PID_C077\1", HardwareIds = [@"USB\VID_046D&PID_C077"], AreIdsDerived = true };
        var model = new HardwareList { Computers = [Computer(card, mouse)] }.Models().Single();

        var coverage = DriverCoverage.Of(model, [new CoverageImage(ImageTargets.WinRE, [Driver(@"D:\a\rtu.inf", Inf([@"USB\VID_0BDA&PID_8153"])), Driver(@"D:\a\s.inf", Inf([@"USB\VID_046D&PID_C077"], "Mouse"))], null)]);

        Assert.Equal(["USB LAN"], coverage.Images[0].Devices.Select(d => d.Device.Name));
    }

    [Fact]
    public void WirelessCard_IsNotNeededByWinPE()
    {
        var wireless = new HardwareDevice { Name = "Intel(R) Wi-Fi 6E AX211 160MHz", Class = "Net", HardwareIds = [@"PCI\VEN_8086&DEV_51F0"], CompatibleIds = [@"PCI\CC_028000", @"PCI\CC_0280"] };

        Assert.False(wireless.IsNetwork);
        Assert.False((wireless with { CompatibleIds = [] }).IsNetwork);
        Assert.True(Network.IsNetwork);
        Assert.True(Storage.IsStorage);
        Assert.False(Disk.NeedsDriver);
    }
}
