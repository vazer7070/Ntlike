using System.Text;
using Ntlike.Core.Downloads.Updates;

namespace Ntlike.Core.Tests.Downloads.Updates;

public sealed class UpdateCatalogClientTests : IDisposable
{
    private const string Cumulative = "2025-12 Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB5072033) (26200.7462)";

    private readonly DownloadSandbox _sandbox = new();
    private readonly CatalogSite _site = new();

    public void Dispose()
    {
        _site.Dispose();
        _sandbox.Dispose();
    }

    [Fact]
    public async Task Search_ReadsEveryColumn()
    {
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(1), Cumulative, "12/9/2025") { Products = "Windows 11 & more", Size = 4_500_123_456 });
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(2), "Intel(R) Corporation - Net - 12.19.2.45", "3/4/2024")
        {
            Products = "Windows 11 Client, version 22H2 and later, Servicing Drivers", Classification = "Drivers (Networking)", Version = "12.19.2.45", Size = 612_345,
        });
        using var catalog = _site.CreateCatalog();

        var update = Assert.Single((await catalog.SearchAsync("KB5072033")).Updates);
        Assert.Equal(CatalogSite.Id(1), update.Id);
        Assert.Equal(Cumulative, update.Title);
        Assert.Equal("Windows 11 & more", update.Products);
        Assert.Equal("Security Updates", update.Classification);
        Assert.Equal(new DateOnly(2025, 12, 9), update.Date);
        Assert.Equal(4_500_123_456, update.Size);
        Assert.Null(update.Version);
        Assert.False(update.IsDriver);

        var driver = Assert.Single((await catalog.SearchAsync("Intel Net")).Updates);
        Assert.Equal("12.19.2.45", driver.Version);
        Assert.True(driver.IsDriver);
        Assert.True(driver.IsNetworkDriver);
    }

    [Fact]
    public async Task Search_EncodesTheText()
    {
        using var catalog = _site.CreateCatalog();
        var page = await catalog.SearchAsync(@"  PCI\VEN_8086&DEV_15BB   ");
        Assert.Equal(@"PCI\VEN_8086&DEV_15BB", page.Query);
        Assert.Equal("https://www.catalog.update.microsoft.com/Search.aspx?q=PCI%5CVEN_8086%26DEV_15BB", page.Address);
        Assert.Empty(page.Updates);
        Assert.False(page.HasMore);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Search_ReadsNextPages_WhateverTheFirstNumber(bool zeroBased)
    {
        _site.IsZeroBased = zeroBased;
        for (var i = 1; i <= 60; i++)
        {
            _site.Updates.Add(new SiteUpdate(CatalogSite.Id(i), $"Paquet {i}", new DateTime(2025, 1, 1).AddDays(-i).ToString("M/d/yyyy", System.Globalization.CultureInfo.InvariantCulture)));
        }

        using var catalog = _site.CreateCatalog();
        var first = await catalog.SearchAsync("Paquet");
        var second = await catalog.SearchAsync("Paquet", 2);
        var third = await catalog.SearchAsync("Paquet", 3);
        Assert.Equal(("Paquet 1", 25, true), (first.Updates[0].Title, first.Updates.Count, first.HasMore));
        Assert.Equal(("Paquet 26", 25, true), (second.Updates[0].Title, second.Updates.Count, second.HasMore));
        Assert.Equal(("Paquet 51", 10, false), (third.Updates[0].Title, third.Updates.Count, third.HasMore));
        Assert.Empty((await catalog.SearchAsync("Paquet", 4)).Updates);
    }

    [Fact]
    public async Task ServerError_IsRetriedOnce_ThenGiven()
    {
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(1), Cumulative, "12/9/2025"));
        using var catalog = _site.CreateCatalog();
        _site.Pages.Enqueue(CatalogPages.ServerError);
        Assert.Single((await catalog.SearchAsync("KB5072033")).Updates);

        _site.Pages.Enqueue(CatalogPages.ServerError);
        _site.Pages.Enqueue(CatalogPages.ServerError);
        var error = await Assert.ThrowsAsync<UpdateCatalogException>(() => catalog.SearchAsync("KB5072033"));
        Assert.Equal(CatalogErrorKind.Server, error.Kind);
        Assert.Equal("Le catalogue Microsoft répond par l'erreur 8DDD0010.", error.Message);
        Assert.Equal(catalog.SearchAddress("KB5072033"), error.Address);
    }

    [Theory]
    [InlineData("<html><body><div class='new-design'>Search results</div></body></html>")]
    [InlineData("")]
    [InlineData("{\"error\":\"moved\"}")]
    [InlineData("<table><tr id='00000001-1111-4222-8333-444455556666_R0'><td>sans lien</td></tr></table>")]
    public async Task ChangedPage_IsNeverAnEmptyList(string html)
    {
        _site.Pages.Enqueue(html);
        using var catalog = _site.CreateCatalog();
        var error = await Assert.ThrowsAsync<UpdateCatalogException>(() => catalog.SearchAsync("KB1234567"));
        Assert.Equal(CatalogErrorKind.NotUnderstood, error.Kind);
        Assert.Contains("navigateur", error.Message);
        Assert.StartsWith("https://www.catalog.update.microsoft.com/Search.aspx?q=", error.Address, StringComparison.Ordinal);
    }

    [Fact]
    public void Parser_ToleratesOtherMarkup()
    {
        // Guillemets différents, taille en texte seulement, colonnes finales absentes, attributs dans un autre ordre.
        var page = CatalogPageParser.ParseSearch("""
            <TABLE id=ctl00_catalogBody_updateMatches><TR class=x id=AAAAAAAA-1111-4222-8333-444455556666_R0>
            <TD><a class="y" id="aaaaaaaa-1111-4222-8333-444455556666_link" href="#">Mise <b>à</b> jour &amp; co</a></TD>
            <TD>Windows 10</TD><TD>Updates</TD><TD>1/31/2020</TD><TD></TD><TD>1.5 GB</TD></TR></TABLE>
            """);
        var update = Assert.Single(page.Updates);
        Assert.Equal("aaaaaaaa-1111-4222-8333-444455556666", update.Id);
        Assert.Equal("Mise à jour & co", update.Title);
        Assert.Equal(1_610_612_736, update.Size);
        Assert.Equal(new DateOnly(2020, 1, 31), update.Date);
        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task Files_AreReadWithTheirHashes()
    {
        const string sha1 = "0123456789abcdef0123456789abcdef01234567";
        byte[] target = [1, 2, 3], checkpoint = [4, 5];
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(1), Cumulative, "12/9/2025")
        {
            Files = [($"windows11.0-kb5072033-x64_{sha1}.msu", target), ("windows11.0-kb5043080-x64_x.msu", checkpoint)],
        });
        using var catalog = _site.CreateCatalog();
        var files = await catalog.GetFilesAsync(CatalogSite.Id(1));
        Assert.Equal(2, files.Count);
        Assert.Equal($"windows11.0-kb5072033-x64_{sha1}.msu", files[0].Name);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(target)), files[0].Sha256);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(target)), files[0].Sha1);
        Assert.Equal(files[0].Sha256, files[0].Hash);
        Assert.EndsWith("/windows11.0-kb5043080-x64_x.msu", files[1].Address, StringComparison.Ordinal);
    }

    [Fact]
    public void Files_HashOfTheName_WhenNoDigest()
    {
        const string sha1 = "0123456789abcdef0123456789abcdef01234567";
        var file = Assert.Single(CatalogPageParser.ParseFiles($"downloadInformation[0].files[0].url = \"https:\\/\\/catalog.sf.dl.delivery.mp.microsoft.com\\/x\\/windows10.0-kb1-x64_{sha1}.cab\";"));
        Assert.Equal(sha1, file.Hash);
        Assert.Equal($"windows10.0-kb1-x64_{sha1}.cab", file.Name);
        Assert.Equal($"https://catalog.sf.dl.delivery.mp.microsoft.com/x/windows10.0-kb1-x64_{sha1}.cab", file.Address);
    }

    [Theory]
    [InlineData("https://exemple.test/a.msu")]
    [InlineData("https://microsoft.com.exemple.test/a.msu")]
    [InlineData("https://fauxwindowsupdate.com/a.msu")]
    public async Task Files_FromAnotherSite_AreRefused(string address)
    {
        await using var server = new TestHttpServer();
        server.Files["/DownloadDialog.aspx"] = new ServedFile { Content = Encoding.UTF8.GetBytes($"downloadInformation[0].files[0].url = '{address}';") };
        using var http = TestHttpServer.CreateClient();
        using var catalog = new UpdateCatalogClient(http, new UpdateCatalogOptions { BaseAddress = new Uri(server.Address + "/"), CacheFolder = null });
        var error = await Assert.ThrowsAsync<UpdateCatalogException>(() => catalog.GetFilesAsync(CatalogSite.Id(1)));
        Assert.Equal(CatalogErrorKind.NotUnderstood, error.Kind);
    }

    [Theory]
    [InlineData("'..\\\\..\\\\evil.msu'", "evil.msu")]
    [InlineData("'a:b.msu'", null)]
    [InlineData("'..'", null)]
    public void Files_NameNeverLeavesTheFolder(string name, string? expected)
    {
        var files = CatalogPageParser.ParseFiles($"downloadInformation[0].files[0].url = 'https://a.microsoft.com/x.msu';\ndownloadInformation[0].files[0].fileName = {name};");
        Assert.Equal(expected, files.SingleOrDefault()?.Name);
    }

    [Fact]
    public async Task RealServer_GetsOneQueryAndOneForm()
    {
        await using var server = new TestHttpServer();
        server.Files["/Search.aspx?q=KB5072033"] = new ServedFile
        {
            Content = Encoding.UTF8.GetBytes(CatalogPages.Results([new SiteUpdate(CatalogSite.Id(7), Cumulative, "12/9/2025")])),
        };
        server.Files["/DownloadDialog.aspx"] = new ServedFile
        {
            Content = Encoding.UTF8.GetBytes(CatalogPages.Dialog(new SiteUpdate(CatalogSite.Id(7), Cumulative, "12/9/2025") { Files = [("a.msu", [1])] })),
        };
        using var http = TestHttpServer.CreateClient();
        using var catalog = new UpdateCatalogClient(http, new UpdateCatalogOptions { BaseAddress = new Uri(server.Address + "/"), CacheFolder = null });
        var update = Assert.Single((await catalog.SearchAsync("KB5072033")).Updates);
        Assert.Single(await catalog.GetFilesAsync(update.Id));
        Assert.Equal("GET", server.Requests[0].Method);
        Assert.StartsWith("NTLike/", server.Requests[0].Header("User-Agent"), StringComparison.Ordinal);
        Assert.Equal("POST", server.Requests[1].Method);
        Assert.Equal(
            $$"""updateIDs=[{"size":0,"languages":"","uidInfo":"{{CatalogSite.Id(7)}}","updateID":"{{CatalogSite.Id(7)}}"}]""",
            System.Net.WebUtility.UrlDecode(server.Requests[1].Body));
    }

    [Fact]
    public async Task NetworkFailure_IsOneSentence()
    {
        _site.IsDown = true;
        using var catalog = _site.CreateCatalog();
        var error = await Assert.ThrowsAsync<UpdateCatalogException>(() => catalog.SearchAsync("KB1234567"));
        Assert.Equal(CatalogErrorKind.Network, error.Kind);
        Assert.Equal("Catalogue Microsoft : serveur injoignable : vérifiez la connexion à Internet.", error.Message);
        Assert.Single(_site.Requests);
    }

    [Fact]
    public async Task Cache_AvoidsRequests_ThenExpires()
    {
        var time = new ManualTime();
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(1), Cumulative, "12/9/2025"));
        using (var catalog = _site.CreateCatalog(_sandbox.At("cache"), time))
        {
            await catalog.SearchAsync("KB5072033");
            await catalog.SearchAsync(" kb5072033 ");
            Assert.Single(_site.Requests);
            await catalog.SearchAsync("KB5072033", read: CatalogRead.Refresh);
            Assert.Equal(2, _site.Requests.Count);
        }

        time.Advance(TimeSpan.FromHours(7));
        using var other = _site.CreateCatalog(_sandbox.At("cache"), time);
        Assert.Single((await other.SearchAsync("KB5072033", read: CatalogRead.CacheOnly)).Updates);
        Assert.Equal(2, _site.Requests.Count);
        await other.SearchAsync("KB5072033");
        Assert.Equal(3, _site.Requests.Count);
        var error = await Assert.ThrowsAsync<UpdateCatalogException>(() => other.SearchAsync("autre", read: CatalogRead.CacheOnly));
        Assert.Equal(CatalogErrorKind.NotCached, error.Kind);
    }

    [Fact]
    public async Task DamagedCache_IsReadAgain()
    {
        _site.Updates.Add(new SiteUpdate(CatalogSite.Id(1), Cumulative, "12/9/2025"));
        using var catalog = _site.CreateCatalog(_sandbox.At("cache"));
        await catalog.SearchAsync("KB5072033");
        File.WriteAllText(Assert.Single(Directory.GetFiles(_sandbox.At("cache"))), "{ cassé");
        Assert.Single((await catalog.SearchAsync("KB5072033")).Updates);
        Assert.Equal(2, _site.Requests.Count);
    }

    [Fact]
    public async Task Cancellation_StopsTheRequest()
    {
        using var cancellation = new CancellationTokenSource();
        _site.OnRequest = _ => cancellation.Cancel();
        using var catalog = _site.CreateCatalog();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.SearchAsync("KB1234567", cancellationToken: cancellation.Token));
    }
}
