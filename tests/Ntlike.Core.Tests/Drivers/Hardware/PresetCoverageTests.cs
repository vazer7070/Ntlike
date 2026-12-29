using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using static Ntlike.Core.Tests.Drivers.Hardware.HardwareSamples;

namespace Ntlike.Core.Tests.Drivers.Hardware;

public class PresetCoverageTests
{
    private const string NetworkId = @"PCI\VEN_8086&DEV_15FB";
    private const string StorageId = @"PCI\VEN_8086&DEV_A77F";

    private static readonly InMemoryPlanInputs Files = new InMemoryPlanInputs()
        .AddText(@"D:\Pilotes\net\net.inf", Inf([NetworkId]))
        .AddText(@"D:\Pilotes\net\autre.inf", Inf([@"PCI\VEN_10EC&DEV_8168"]))
        .AddText(@"D:\Pilotes\raid\raid.inf", Inf([StorageId], driverClass: "SCSIAdapter"));

    private static CoverageRequest Request(Preset preset, params HardwareComputer[] computers) => new()
    {
        Hardware = HardwareList.Merge(computers),
        Platform = Windows11,
        Sources = PresetCoverage.SourcesOf(preset, p => p.Contains('%') ? null : p),
        RefusesUnsigned = false,
    };

    private static DriverDatabase Database(params ImageDriverInfo[] drivers) =>
        new(drivers, drivers.Select(d => (d.IsInbox ? NetworkId : StorageId, new DriverDatabaseMatch(d.PublishedName ?? d.InfName, 0xFF, true))));

    [Fact]
    public void EachImage_IsComparedWithTheDriversItReceives()
    {
        var preset = new Preset();
        preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes\net", Targets = ImageTargets.Install, OnlyForHardware = true });
        preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes\raid", Targets = ImageTargets.Install | ImageTargets.BootSetup });
        preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes", Enabled = false, Targets = ImageTargets.All });
        preset.Drivers.Sources.Add(new DriverSource { Path = "%INCONNU%", Targets = ImageTargets.All });

        var coverage = PresetCoverage.Of(Request(preset, Computer(Network, Storage)), Files);

        var model = Assert.Single(coverage.Models);
        Assert.Equal("Dell Latitude 5450", model.Model.Name);
        Assert.Equal(PresetCoverage.AllImages, model.Images.Select(i => i.Image));
        Assert.True(model.Images[0].IsComplete);

        // Le pilote réseau ne va pas dans l'image de démarrage : sans elle, il reste à vérifier.
        Assert.Equal(["Intel(R) Ethernet Connection (13) I219-LM"], model.Images[1].Unknown.Select(d => d.Device.Name));
        Assert.Equal(2, model.Images[3].Unknown.Count);
        Assert.Equal(["net.inf", "raid.inf"], coverage.Drivers[ImageTargets.Install].Select(d => d.FileName));
        Assert.Equal(["autre.inf"], coverage.Skipped[ImageTargets.Install].Select(s => s.Driver.FileName));
        Assert.Equal(2, preset.Drivers.Sources.Count(s => s.Enabled && !s.Path.Contains('%')));
    }

    [Fact]
    public void KnownImage_SaysWhatIsMissing()
    {
        var request = Request(new Preset(), Computer(Network, Storage)) with
        {
            Databases = new Dictionary<ImageTargets, DriverDatabase> { [ImageTargets.Install] = Database(new ImageDriverInfo("net1ix64.inf")) },
            Images = [ImageTargets.Install],
        };

        var image = Assert.Single(PresetCoverage.Of(request, Files).Models).Images[0];

        Assert.Equal(["Contrôleur RAID"], image.Missing.Select(d => d.Device.Name));
        Assert.Empty(image.Unknown);
        Assert.False(image.IsComplete);
    }

    [Fact]
    public void RemovedDrivers_NoLongerCover()
    {
        var database = Database(new ImageDriverInfo("net1ix64.inf"), new ImageDriverInfo("iastor.inf") { PublishedName = "oem3.inf" });
        var preset = new Preset();
        Assert.Same(database, PresetCoverage.AfterRemovals(database, preset, ImageTargets.Install));

        preset.Drivers.RemoveInboxDrivers.Add("net1*");
        preset.Drivers.RemoveDrivers.Add("iastor.inf");

        var left = PresetCoverage.AfterRemovals(database, preset, ImageTargets.Install);
        Assert.Empty(left.Drivers);
        Assert.Empty(left.Find(NetworkId));
        Assert.Empty(left.Find(StorageId));
        Assert.Same(database, PresetCoverage.AfterRemovals(database, preset, ImageTargets.WinRE));
    }

    [Fact]
    public void ProtectedInboxDriver_StillCovers()
    {
        var database = Database(new ImageDriverInfo("net1ix64.inf"));
        var preset = new Preset();
        preset.Drivers.RemoveInboxDrivers.AddRange(["net1*", "!net1ix64.inf"]);
        Assert.Single(PresetCoverage.AfterRemovals(database, preset, ImageTargets.Install).Drivers);
    }

    [Fact]
    public void UnsignedDriver_DismRefuses_DoesNotCover()
    {
        var preset = new Preset();
        preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes\net" });
        var request = Request(preset, Computer(Network)) with { Images = [ImageTargets.Install] };

        var refused = PresetCoverage.Of(request with { RefusesUnsigned = true }, Files).Models[0].Images[0].Devices[0];
        Assert.Equal(DriverCoverageState.Unknown, refused.State);
        Assert.Equal(["net.inf"], refused.Refused.Select(r => r.InfName));
        Assert.Equal(DriverCoverageState.Covered, PresetCoverage.Of(request, Files).Models[0].Images[0].Devices[0].State);
    }
}
