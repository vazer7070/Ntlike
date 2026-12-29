using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Imaging;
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
        var preset = new Preset { BootImage = { Enabled = true } };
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

    [Theory]
    [InlineData(false, false, false, ImageTargets.Install)]
    [InlineData(true, false, false, ImageTargets.Install | ImageTargets.BootSetup | ImageTargets.BootWinPE)]
    [InlineData(false, true, false, ImageTargets.Install | ImageTargets.WinRE)]
    [InlineData(false, false, true, ImageTargets.Install | ImageTargets.BootWinPE)]
    public void Source_OnlyReachesTheImagesThatTheBuildProcesses(bool boot, bool recovery, bool kit, ImageTargets expected)
    {
        var preset = new Preset { BootImage = { Enabled = boot, ServiceWinRE = recovery }, Deployment = { Network = { Enabled = kit } } };
        preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes\raid", Targets = ImageTargets.All });

        Assert.Equal(expected, Assert.Single(PresetCoverage.SourcesOf(preset, p => p)).Targets);
    }

    [Fact]
    public void ComputerWhereTheImageCannotBeInstalled_IsLeftAside()
    {
        var surface = Computer(Storage) with { Manufacturer = "Microsoft Corporation", Model = "Surface Pro 11", SerialNumber = "S1234", Architecture = ImageArchitecture.Arm64 };
        var request = Request(new Preset(), Computer(Network) with { Architecture = ImageArchitecture.Amd64 }, surface) with { Images = [ImageTargets.Install] };

        Assert.Equal(["Dell Latitude 5450"], PresetCoverage.Of(request with { ImageArchitecture = ImageArchitecture.Amd64 }, Files).Models.Select(m => m.Model.Name));
        Assert.Equal(["Microsoft Corporation Surface Pro 11"], PresetCoverage.Of(request with { ImageArchitecture = ImageArchitecture.Arm64 }, Files).Models.Select(m => m.Model.Name));
        Assert.Equal(2, PresetCoverage.Of(request, Files).Models.Count);

        // Dans le doute, l'ordinateur reste.
        Assert.Single(PresetCoverage.Of(Request(new Preset(), Computer(Network)) with { Images = [ImageTargets.Install], ImageArchitecture = ImageArchitecture.Arm64 }, Files).Models);
    }

    [Theory]
    [InlineData(ImageArchitecture.Amd64, false, DriverCoverageState.Covered)]
    [InlineData(ImageArchitecture.Amd64, true, DriverCoverageState.Unknown)]
    [InlineData(ImageArchitecture.Arm64, false, DriverCoverageState.Unknown)]
    [InlineData(ImageArchitecture.X86, true, DriverCoverageState.Covered)]
    public void ForceUnsigned_OnlyWorksOnX64(ImageArchitecture architecture, bool refuses, DriverCoverageState expected)
    {
        var files = new InMemoryPlanInputs().AddText(@"D:\Pilotes\net.inf", Inf([NetworkId], decoration: architecture switch { ImageArchitecture.Arm64 => "NTarm64", ImageArchitecture.X86 => "NTx86", _ => "NTamd64" }));
        var request = Request(new Preset(), Computer(Network)) with
        {
            Platform = DriverPlatform.Of(architecture, 26100),
            Sources = [new CoverageSource(@"D:\Pilotes", "Source")],
            Images = [ImageTargets.Install],
            RefusesUnsigned = refuses,
        };

        Assert.Equal(expected, PresetCoverage.Of(request, files).Models[0].Images[0].Devices[0].State);
    }

    [Fact]
    public void UnreadableList_NeverFilters()
    {
        var request = Request(new Preset(), Computer(Network)) with { Sources = [new CoverageSource(@"D:\Pilotes", "Source") { OnlyForHardware = true }], Images = [ImageTargets.Install] };

        Assert.Equal(2, PresetCoverage.Of(request, Files).Skipped[ImageTargets.Install].Count);
        Assert.Empty(PresetCoverage.Of(request with { HasUnreadableHardware = true }, Files).Skipped[ImageTargets.Install]);
    }

    [Fact]
    public void FolderThatFogCopiesForTheModel_Counts_ForInstalledWindowsOnly()
    {
        using var certificate = TestCatalog.Certificate("Contoso");
        var inf = Utf8(Inf([StorageId], "SCSIAdapter", header: "CatalogFile = raid.cat"));
        var files = new InMemoryPlanInputs()
            .AddBytes(@"D:\5450\raid.inf", inf).AddBytes(@"D:\5450\raid.cat", TestCatalog.Build(certificate, [inf]))
            .AddText(@"D:\brut\raid.inf", Inf([StorageId], "SCSIAdapter"));
        var preset = new Preset { Deployment = { Fog = { Enabled = true, ModelDrivers = { Enabled = true, Models = [new FogModelDrivers { Model = "Latitude 5450", Path = @"D:\5450" }] } } } };
        ModelCoverage Model(params HardwareComputer[] computers) => Assert.Single(PresetCoverage.Of(
            Request(preset, computers) with { Images = [ImageTargets.Install, ImageTargets.WinRE], ModelFolders = FogModelFolder.Of(preset, p => p, files) }, files).Models);

        var coverage = Model(Computer(Storage));
        Assert.Equal((DriverCoverageState.Covered, "FOG"), (coverage.Images[0].Devices[0].State, coverage.Images[0].Devices[0].Best!.Source));
        Assert.Equal(DriverCoverageState.Unknown, coverage.Images[1].Devices[0].State);

        // Un poste du même modèle que l'entrée ne désigne pas reste sans pilote.
        var lenovo = Computer(Storage) with { Manufacturer = "LENOVO", Model = "Latitude 5450", Version = "ThinkPad" };
        Assert.Equal(DriverCoverageState.Unknown, Model(lenovo, lenovo with { Model = "21ML0011FR", SerialNumber = "Z9", Name = "B" }).Images[0].Devices[0].State);

        // pnputil n'a pas d'option pour un pilote sans signature, quoi que dise le preset.
        preset.Deployment.Fog.ModelDrivers.Models[0].Path = @"D:\brut";
        Assert.Equal(["raid.inf"], Model(Computer(Storage)).Images[0].Devices[0].Refused.Select(r => r.InfName));

        preset.Deployment.Fog.ModelDrivers.Enabled = false;
        Assert.Empty(FogModelFolder.Of(preset, p => p, files));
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
