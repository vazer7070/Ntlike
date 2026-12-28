using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Downloads.Drivers;

public sealed class DriverPackShelfTests : IAsyncLifetime
{
    private readonly DriverPackSite _site = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _site.DisposeAsync();

    private static Preset Asks(string manufacturer, string model, string? os = null)
    {
        var preset = new Preset();
        preset.Drivers.Packs.Add(new DriverPackReference { Manufacturer = manufacturer, Model = model, OsVersion = os });
        return preset;
    }

    private async Task<string> GetAsync(DriverPack pack) => await _site.Store.GetAsync(_site.Root, pack);

    [Fact]
    public async Task Packs_AreMeasured_AndSharedFoldersCountOnce()
    {
        var hp = (await _site.Catalog.LoadAsync()).Packs.Where(p => p.Address == DriverPackSite.HpPack).ToList();
        var folder = await GetAsync(hp[0]);
        await GetAsync(hp[1]);
        await GetAsync(await _site.PackAsync(DriverPackSite.DellPack));

        var shelf = DriverPackShelf.Read(_site.Root);

        Assert.Equal(["Dell", "HP"], shelf.Select(s => s.Pack.Manufacturer));
        Assert.Equal((folder, 2), (shelf[1].Folder, shelf[1].Packs.Count));
        Assert.Equal(new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length), shelf[1].SizeBytes);
        Assert.True(shelf[1].SizeBytes > 0);
        Assert.All(shelf, s => Assert.False(s.IsSuperseded));
    }

    [Fact]
    public async Task LastUse_FollowsTheBuilds()
    {
        var pack = await _site.PackAsync(DriverPackSite.DellPack);
        await GetAsync(pack);
        var note = Assert.Single(Directory.GetFiles(_site.Root, "*.json", SearchOption.AllDirectories));
        var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(note, old);
        Assert.Equal(old, DriverPackShelf.Read(_site.Root)[0].LastUsed.UtcDateTime);

        await GetAsync(pack);

        Assert.True(DriverPackShelf.Read(_site.Root)[0].LastUsed.UtcDateTime > old);
    }

    [Fact]
    public async Task OlderRevision_IsSuperseded_AndDeletedAlone()
    {
        var pack = await _site.PackAsync(DriverPackSite.DellPack);
        var old = pack with { Address = DriverPackSite.DellPack.Replace(".exe", "-ancien.exe", StringComparison.OrdinalIgnoreCase), Date = new DateOnly(2020, 1, 1), Sha256 = DriverPackSite.Sha256(DriverPackSite.HpBytes), Sha1 = null, Md5 = null, Size = null };
        _site.Serve(old.Address, DriverPackSite.HpBytes);
        var oldFolder = await GetAsync(old);
        var folder = await GetAsync(pack);
        Assert.NotEqual(oldFolder, folder);

        var superseded = Assert.Single(DriverPackShelf.Read(_site.Root), s => s.IsSuperseded);
        Assert.Equal(oldFolder, superseded.Folder);
        DriverPackShelf.Delete(_site.Root, superseded);

        Assert.False(Directory.Exists(oldFolder));
        Assert.Equal(folder, Assert.Single(DriverPackShelf.Read(_site.Root)).Folder);
    }

    [Fact]
    public async Task Unused_IsWhatNoPresetAsks()
    {
        await GetAsync(await _site.PackAsync(DriverPackSite.DellPack));
        await GetAsync(await _site.PackAsync(DriverPackSite.HpPack));
        var shelf = DriverPackShelf.Read(_site.Root);

        Assert.Equal(["HP"], DriverPackShelf.Unused(shelf, [Asks("Dell", "Latitude 5450")]).Select(s => s.Pack.Manufacturer));
        Assert.Equal(2, DriverPackShelf.Unused(shelf, [new Preset()]).Count);
        var fog = new Preset();
        fog.Deployment.Fog.ModelDrivers.Models.Add(new FogModelDrivers { Model = "x", Pack = new DriverPackReference { Address = DriverPackSite.HpPack } });
        Assert.Equal(["Dell"], DriverPackShelf.Unused(shelf, [fog]).Select(s => s.Pack.Manufacturer));
    }

    [Fact]
    public async Task Delete_RemovesEmptyParents_AndNothingOutside()
    {
        await GetAsync(await _site.PackAsync(DriverPackSite.DellPack));
        var shelved = DriverPackShelf.Read(_site.Root)[0];
        Assert.Throws<InvalidOperationException>(() => DriverPackShelf.Delete(_site.Root, shelved with { Folder = _site.Sandbox.Folder }));
        Assert.Throws<InvalidOperationException>(() => DriverPackShelf.Delete(_site.Root, shelved with { Folder = Path.Combine(_site.Root, "..", "autre") }));

        DriverPackShelf.Delete(_site.Root, shelved);

        Assert.Empty(Directory.GetFileSystemEntries(_site.Root));
    }

}
