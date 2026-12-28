using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Drivers.Hardware;
using static Ntlike.Core.Tests.Drivers.Hardware.HardwareSamples;

namespace Ntlike.Core.Tests.Deployment.Fog;

public sealed class FogFleetTests
{
    private static readonly InMemoryPlanInputs Files = new InMemoryPlanInputs()
        .AddText(@"D:\Pilotes\5450\net.inf", Inf([@"PCI\VEN_8086&DEV_15FB"]))
        .AddText(@"D:\Pilotes\vide\lisez-moi.txt", "rien");

    private static CoverageRequest Request(params HardwareComputer[] computers) => new() { Hardware = HardwareList.Merge(computers), Platform = Windows11, RefusesUnsigned = false };

    private static FogModelDrivers Entry(string model, string path, FogModelMatch match = FogModelMatch.Exact) => new() { Model = model, Path = path, Match = match };

    private static FogFleetHost Host(int id, string? model, string? version = null, string? manufacturer = "Dell Inc.") => new(id, "PC-" + id) { Model = model, Version = version, Manufacturer = manufacturer };

    private static IReadOnlyList<FogFleetModel> Compare(IReadOnlyList<FogFleetHost> hosts, FogModelDrivers[] entries, params HardwareComputer[] computers) =>
        FogFleet.Compare(hosts, entries, Request(computers), p => p, Files);

    [Fact]
    public async Task Server_GivesHostsAndTheirInventory()
    {
        using var fake = new FakeFogServer();
        using var client = new FogApiClient(FogServerModel.Options, fake, disposeHandler: false);
        fake.OnJson(HttpMethod.Get, "host", """{"data":[{"id":7,"name":"PC-7"},{"id":8,"name":"PC-8"}],"links":{"next":null}}""");
        fake.OnJson(HttpMethod.Get, "inventory", """{"data":[{"id":1,"hostID":"7","sysman":"LENOVO","sysproduct":"21ML0001FR ","sysversion":"ThinkPad T14 Gen 5","mbproductname":""}],"links":{"next":null}}""");

        var hosts = await FogFleet.ReadAsync(client);

        Assert.Equal(["21ML0001FR", "ThinkPad T14 Gen 5"], hosts[0].Names);
        Assert.Empty(hosts[1].Names);
    }

    [Theory]
    [InlineData(FogModelMatch.Exact, "latitude 5450", true)]
    [InlineData(FogModelMatch.Exact, "Latitude", false)]
    [InlineData(FogModelMatch.Prefix, "LATITUDE", true)]
    [InlineData(FogModelMatch.Contains, "5450", true)]
    [InlineData(FogModelMatch.Contains, " ", false)]
    public void Matches_AsTheScriptOfFos(FogModelMatch match, string model, bool expected) => Assert.Equal(expected, FogFleet.Matches(Entry(model, "x", match), ["Latitude 5450"]));

    [Fact]
    public void EachModel_HasItsState_TheOnesToCompleteFirst()
    {
        var fleet = Compare(
            [Host(1, "Latitude 5450"), Host(2, "Latitude 5450"), Host(3, "OptiPlex 7010"), Host(4, null), Host(5, "Precision 3680"), Host(6, "XPS 13")],
            [Entry("Latitude 5450", @"D:\Pilotes\5450"), Entry("Precision", @"D:\Pilotes\absent", FogModelMatch.Prefix), Entry("XPS 13", @"D:\Pilotes\vide"), Entry("Autre", @"D:\Pilotes\5450")]);

        Assert.Equal(
            [("Dell OptiPlex 7010", FogDriversState.NoEntry, 1), ("Dell Precision 3680", FogDriversState.FolderMissing, 1), ("Dell XPS 13", FogDriversState.FolderEmpty, 1), ("Dell Latitude 5450", FogDriversState.NotChecked, 2), ("Autre", FogDriversState.NotChecked, 0)],
            fleet.Select(f => (f.Name.StartsWith("Dell ", StringComparison.Ordinal) || f.Hosts.Count == 0 ? f.Name : "Dell " + f.Name, f.State, f.Hosts.Count)));
        Assert.Equal(["Aucun dossier de pilotes", "Dossier introuvable", "Aucun pilote dans le dossier", "Matériel non importé", "Matériel non importé"], fleet.Select(f => f.Text));
    }

    [Fact]
    public void ImportedHardware_SaysIfTheFolderIsComplete()
    {
        FogModelDrivers[] entries = [Entry("Latitude 5450", @"D:\Pilotes\5450")];

        Assert.Equal(FogDriversState.Complete, Assert.Single(Compare([Host(1, "Latitude 5450")], entries, Computer(HardwareSamples.Network))).State);
        var incomplete = Assert.Single(Compare([Host(1, "Latitude 5450")], entries, Computer(HardwareSamples.Network, Storage)));
        Assert.Equal((FogDriversState.Incomplete, "À vérifier avec une image"), (incomplete.State, incomplete.Text));

        // Avec la base de l'image, l'absence est certaine.
        var known = Request(Computer(HardwareSamples.Network, Storage)) with { Databases = new Dictionary<ImageTargets, DriverDatabase> { [ImageTargets.Install] = new([], []) } };
        Assert.Equal("1 périphérique sans pilote", FogFleet.Compare([Host(1, "Latitude 5450")], entries, known, p => p, Files)[0].Text);
    }

    [Fact]
    public void ImageDrivers_CanBeEnough()
    {
        var request = Request(Computer(HardwareSamples.Network)) with { Sources = [new CoverageSource(@"D:\Pilotes\5450", "Image")] };
        Assert.Equal(FogDriversState.Complete, Assert.Single(FogFleet.Compare([Host(1, "Latitude 5450")], [], request, p => p, Files)).State);
        Assert.Equal(FogDriversState.NoEntry, Assert.Single(Compare([], [], Computer(HardwareSamples.Network))).State);
    }
}
