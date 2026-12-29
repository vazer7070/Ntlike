using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Inventory;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>Qui a besoin de quoi dans une image montée.</summary>
public sealed class ImageDependenciesCommandTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();
    private readonly CliTestHost _host = new() { Width = 250 };

    public ImageDependenciesCommandTests()
    {
        Directory.CreateDirectory(_directory.File("Windows"));
        _host.Services.AddSingleton<IImageInventory>(new FakeInventory());
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Item_ShowsBothDirections()
    {
        var text = _host.Run("image", "dependencies", _directory.Path, "spooler");
        var json = _host.Run("image", "dependencies", _directory.Path, "Spooler", "--json");
        var all = _host.Run("image", "dependencies", _directory.Path, "Fax", "--all");

        Assert.True(text.ExitCode == ExitCodes.Success, text.All);
        Assert.All(["Nécessaire à", "Impression", "Fax", "Dépend de", "HTTP", "DependOnService"], s => Assert.Contains(s, text.Output));
        Assert.Contains("3 manifestes de paquets illisibles", text.Errors);
        Assert.Contains("2 manifestes d'applications illisibles", text.Errors);
        using var document = JsonDocument.Parse(json.Output);
        var item = document.RootElement[0];
        Assert.Equal("service", item.GetProperty("kind").GetString());
        Assert.Equal("HTTP", item.GetProperty("dependsOn")[0].GetProperty("name").GetString());
        Assert.Contains("HTTP", all.Output);
    }

    [Fact]
    public void Preset_ShowsWhatWouldStopWorking()
    {
        var preset = _directory.File("poste.ntlike.json");
        File.WriteAllText(preset, """{ "name": "x", "services": { "remove": ["HTTP"] } }""");
        var gone = _host.Run("image", "dependencies", _directory.Path, "--preset", preset);
        File.WriteAllText(preset, """{ "name": "x", "services": { "remove": ["Fax"] } }""");
        var nothing = _host.Run("image", "dependencies", _directory.Path, "--preset", preset);

        // Seule l'image dit que l'impression a besoin de ce service : il est conservé avec elle.
        File.WriteAllText(preset, """{ "name": "x", "services": { "remove": ["Contoso"] } }""");
        var chain = _host.Run("image", "dependencies", _directory.Path, "--preset", preset);
        File.WriteAllText(preset, """{ "name": "x", "components": { "protect": ["printing"] }, "services": { "remove": ["Contoso"] } }""");
        var kept = _host.Run("image", "dependencies", _directory.Path, "--preset", preset);

        Assert.All(["Spooler", "Fax", "printing", "HTTP"], s => Assert.Contains(s, gone.Output));
        Assert.All(["Spooler", "HTTP"], s => Assert.Contains(s, chain.Output));
        Assert.Contains("Rien de ce qui reste", kept.Output);
        Assert.Contains("Rien de ce qui reste", nothing.Output);
    }

    [Fact]
    public void InvalidArguments()
    {
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("image", "dependencies", _directory.Path).ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("image", "dependencies", _directory.Path, "inconnu-de-tous").ExitCode);
        Assert.Contains("Pas de Windows", _host.Run("image", "dependencies", _directory.File("vide"), "Spooler").Errors);
    }

    [Fact]
    public void Catalog_ShowsWhatAFunctionKeeps()
    {
        var list = _host.Run("catalog", "list", "protections");
        var show = _host.Run("catalog", "show", "protections", "printing");

        Assert.Contains("Imprimantes locales et réseau", list.Output);
        Assert.DoesNotContain("Risque", list.Output + show.Output);
        Assert.All(["Spooler", "components.protect", "learn.microsoft.com"], s => Assert.Contains(s, show.Output));
    }

    private sealed class FakeInventory : IImageInventory
    {
        public Task<ImageDependencyFacts> ReadDependenciesAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult(new ImageDependencyFacts
        {
            UnreadPackages = 3,
            UnreadApps = 2,
            Services = [new("Spooler") { Dependencies = ["HTTP"] }, new("HTTP") { IsDriver = true, Dependencies = ["Contoso"] }, new("Contoso"), new("Fax") { Dependencies = ["Spooler"] }],
        });

        public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
