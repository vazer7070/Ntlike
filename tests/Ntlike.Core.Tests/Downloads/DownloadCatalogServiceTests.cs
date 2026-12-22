using System.Text;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Tests.Downloads;

public sealed class DownloadCatalogServiceTests : IAsyncLifetime
{
    private readonly DownloadSandbox _sandbox = new();
    private readonly TestHttpServer _server = new();
    private readonly HttpClient _client;
    private readonly ManualTime _time = new();
    private readonly ExtractingRunner _runner = new();

    public DownloadCatalogServiceTests() => _client = _server.CreateMirror(followRedirects: true);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _server.DisposeAsync();
        _sandbox.Dispose();
    }

    [Fact]
    public async Task Dead_catalog_does_not_hide_the_others()
    {
        Serve("/win11.xml", SampleCatalogs.Recent);
        var catalog = await Service().LoadAsync(WindowsFamily.Windows11);

        Assert.Equal(4, catalog.Images.Count);
        Assert.Equal([("26H2", true), ("23H2", false), ("22H2", false)], catalog.Versions.Select(v => (v.Version, v.IsAvailable)));
        Assert.Equal("https://www.microsoft.com/x", catalog.Versions[2].PageAddress);
        var dead = catalog.Catalogs.Single(c => c.Id == "dead");
        Assert.False(dead.IsAvailable);
        Assert.Equal("Fichier introuvable sur le serveur (404).", dead.Error);
    }

    [Fact]
    public async Task Cache_is_used_until_it_expires_or_is_refreshed()
    {
        Serve("/win11.xml", SampleCatalogs.Recent);
        await Service().LoadAsync(WindowsFamily.Windows11);
        await Service().LoadAsync(WindowsFamily.Windows11);
        Assert.Equal(1, Hits("/win11.xml"));

        await Service().LoadAsync(WindowsFamily.Windows11, refresh: true);
        Assert.Equal(2, Hits("/win11.xml"));

        _time.Advance(TimeSpan.FromDays(2));
        await Service().LoadAsync(WindowsFamily.Windows11);
        Assert.Equal(3, Hits("/win11.xml"));

        _time.Advance(TimeSpan.FromDays(2));
        _server.Files.Remove("/win11.xml");
        var stale = await Service().LoadAsync(WindowsFamily.Windows11);
        Assert.Equal(4, stale.Images.Count);
        Assert.NotNull(stale.Catalogs.Single(c => c.Id == "current").Error);
        Assert.True(stale.Catalogs.Single(c => c.Id == "current").IsAvailable);
    }

    /// <remarks>expand.exe donne le nom du CAB au fichier extrait lorsqu'il est seul.</remarks>
    [Theory]
    [InlineData("products.xml")]
    [InlineData("products.cab")]
    public async Task Cabinet_is_extracted_with_the_system_tool(string extracted)
    {
        _server.Files["/win11.xml"] = new ServedFile { Content = SampleCatalogs.Cabinet("products.xml", Encoding.UTF8.GetBytes(SampleCatalogs.Recent)) };
        _runner.Xml = SampleCatalogs.Recent;
        _runner.Extracted = extracted;

        var catalog = await Service().LoadAsync(WindowsFamily.Windows11);

        Assert.Equal(4, catalog.Images.Count);
        var request = Assert.Single(_runner.Requests);
        Assert.Equal(OperatingSystem.IsWindows() ? "expand.exe" : "cabextract", request.FileName);
        Assert.Contains("products.cab", request.Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Real_tool_extracts_a_cabinet()
    {
        if (!OperatingSystem.IsWindows() && !File.Exists("/usr/bin/cabextract"))
        {
            return;
        }

        var xml = Encoding.UTF8.GetBytes(SampleCatalogs.Recent.PadRight(100_000));
        var cabinet = SampleCatalogs.Cabinet("products.xml", xml);
        if (OperatingSystem.IsWindows())
        {
            // Un vrai CAB compressé, comme celui de Microsoft.
            var (source, packed) = (_sandbox.At("products.xml"), _sandbox.At("products.cab"));
            await File.WriteAllBytesAsync(source, xml);
            var made = await new ProcessRunner().RunAsync(new ProcessRequest("makecab.exe", $"\"{source}\" \"{packed}\""), null, CancellationToken.None);
            Assert.True(made.ExitCode == 0, made.StandardOutput + made.StandardError);
            cabinet = await File.ReadAllBytesAsync(packed);
        }

        var result = await CatalogCabinet.ReadXmlAsync(cabinet, new ProcessRunner(), Ntlike.Core.Planning.DefaultToolLocator.Instance, CancellationToken.None);
        Assert.Equal(xml, result);
    }

    [Fact]
    public async Task Files_outside_Microsoft_are_ignored()
    {
        Serve("/win11.xml", SampleCatalogs.Wrap(
            SampleCatalogs.File("26300.1.261011-1601.x_CLIENTCONSUMER_RET_x64FRE_fr-fr.esd", "fr-fr", "Core", "x64", new string('a', 64), host: "http://exemple.org"),
            SampleCatalogs.File("26300.2.261011-1601.x_CLIENTCONSUMER_RET_x64FRE_fr-fr.esd", "fr-fr", "Core", "x64", new string('b', 64))));
        var catalog = await Service().LoadAsync(WindowsFamily.Windows11);
        Assert.Equal("26300.2", Assert.Single(catalog.Images).Build);
    }

    [Fact]
    public async Task Imported_catalog_stays_available()
    {
        var file = _sandbox.At("products_25H2.xml");
        await File.WriteAllTextAsync(file, SampleCatalogs.Wrap(
            SampleCatalogs.File("26200.6584.250915-1905.25h2_ge_release_svc_refresh_CLIENTCONSUMER_RET_x64FRE_fr-fr.esd", "fr-fr", "Core", "x64", new string('9', 64))));

        Assert.True(DownloadCatalogService.LooksLikeCatalog(file));
        Assert.False(DownloadCatalogService.LooksLikeCatalog("https://x/a.iso"));
        var images = await Service().ImportAsync($"\"{file}\"");
        Assert.Equal("Windows 11 25H2", Assert.Single(images).Name);

        var catalog = await Service().LoadAsync(WindowsFamily.Windows11);
        Assert.Contains(catalog.Versions, v => v is { Version: "25H2", IsAvailable: true });
        Assert.Empty((await Service().LoadAsync(WindowsFamily.Windows10)).Images);

        await Assert.ThrowsAsync<DownloadException>(() => Service().ImportAsync("https://exemple.org/products.xml"));
        await Assert.ThrowsAsync<DownloadException>(() => Service().ImportAsync("http://download.microsoft.com/products.xml"));
        await Assert.ThrowsAsync<DownloadException>(() => Service().ImportAsync(_sandbox.At("absent.xml")));
    }

    [Fact]
    public async Task Queries_select_images()
    {
        Serve("/win11.xml", SampleCatalogs.Recent);
        var catalog = await Service().LoadAsync(WindowsFamily.Windows11);

        Assert.Equal(2, catalog.Find(new DownloadQuery { Language = "fr-fr" }).Count);
        Assert.Single(catalog.Find(new DownloadQuery { Version = "26h2", Language = "FR-FR", Architecture = ImageArchitecture.Arm64 }));
        Assert.Single(catalog.Find(new DownloadQuery { EditionFamily = DownloadEditionFamily.Business }));
        Assert.Single(catalog.Find(new DownloadQuery { Edition = "professional" }));
        Assert.Empty(catalog.Find(new DownloadQuery { Evaluation = true }));
        Assert.Equal(4, catalog.Find(new DownloadQuery()).Count);
    }

    [Fact]
    public async Task Cancellation_is_not_an_unavailable_catalog()
    {
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service().LoadAsync(WindowsFamily.Windows11, cancellationToken: stop.Token));
    }

    private void Serve(string path, string text) => _server.Files[path] = new ServedFile { Content = Encoding.UTF8.GetBytes(text) };

    private int Hits(string path) => _server.Requests.Count(r => r.Path == path);

    private DownloadCatalogService Service(DownloadSources? sources = null) => new(
        _client,
        _runner,
        _sandbox.At("cache"),
        sources ?? new DownloadSources
        {
            Catalogs =
            [
                new MediaCatalogSource { Id = "current", Family = WindowsFamily.Windows11, Address = _server.Address + "/win11.xml" },
                new MediaCatalogSource { Id = "dead", Family = WindowsFamily.Windows11, Version = "23H2", Address = _server.Address + "/dead.cab" },
                new MediaCatalogSource { Id = "manual", Family = WindowsFamily.Windows11, Version = "22H2", Page = "https://www.microsoft.com/x" },
            ],
        },
        time: _time)
    {
        IsTrustedHost = address => address.StartsWith(_server.Address, StringComparison.Ordinal) || new Uri(address).Host.EndsWith(".microsoft.com", StringComparison.Ordinal),
    };

    /// <summary>Remplace <c>expand.exe</c> : dépose le XML dans le dossier demandé.</summary>
    private sealed class ExtractingRunner : IProcessRunner
    {
        public List<ProcessRequest> Requests { get; } = [];

        public string Xml { get; set; } = string.Empty;

        public string Extracted { get; set; } = "products.xml";

        public async Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var cabinet = request.Arguments.Split('"').First(p => p.EndsWith("products.cab", StringComparison.Ordinal));
            await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(cabinet)!, "xml", Extracted), Xml, cancellationToken);
            return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        }
    }
}
