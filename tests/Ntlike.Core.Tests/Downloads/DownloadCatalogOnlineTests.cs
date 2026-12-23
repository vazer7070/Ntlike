using System.Globalization;
using System.Text;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Tests.Downloads;

/// <summary>Sources livrées avec NTLike, servies par un serveur local : pages de Microsoft, index des versions anciennes, évaluations.</summary>
public sealed class DownloadCatalogOnlineTests : IAsyncLifetime
{
    private const string Page26H2 = "https://www.microsoft.com/en-us/download/details.aspx?id=108844";
    private const string Page25H2 = "https://www.microsoft.com/en-us/download/details.aspx?id=108396";
    private const string Link24H2 = "https://go.microsoft.com/fwlink/?LinkId=2156292";
    private const string Link10 = "https://go.microsoft.com/fwlink/?LinkId=841361";
    private const string Index = "https://worproject.com/dldserv/esd/getversions.php";
    private const string Server2025 = "https://www.microsoft.com/en-us/evalcenter/download-windows-server-2025";
    private const string Server2012 = "https://www.microsoft.com/en-us/evalcenter/download-windows-server-2012";
    private const string Enterprise11 = "https://www.microsoft.com/en-us/evalcenter/download-windows-11-enterprise";
    private const string Microsoft = "https://download.microsoft.com/download/";

    private readonly DownloadSandbox _sandbox = new();
    private readonly TestHttpServer _server = new();
    private readonly ManualTime _time = new();
    private readonly HttpClient _http;
    private readonly HttpClient _direct;

    public DownloadCatalogOnlineTests()
    {
        _http = _server.CreateMirror(followRedirects: true);
        _direct = _server.CreateMirror(followRedirects: false);
        _server.Serve(Page26H2, Page(Microsoft + "26/products.xml"));
        _server.Serve(Page25H2, Page(Microsoft + "25/products.xml"));
        _server.Serve(Microsoft + "26/products.xml", Catalog("26300.1000"));
        _server.Serve(Microsoft + "25/products.xml", Catalog("26200.6584"));
        _server.Redirect(Link24H2, Microsoft + "24/products.xml");
        _server.Serve(Microsoft + "24/products.xml", Catalog("26100.1742"));
        _server.Redirect(Link10, Microsoft + "10/products.xml");
        _server.Serve(Microsoft + "10/products.xml", Catalog("19045.3803"));
        ServeIndex(("11", "20211115", "22000.318"), ("11", "20220926", "22621.525"), ("11", "20231110", "22631.2715"), ("11", "20231208", "22631.2861"),
            ("10", "20191112", "18363.418"), ("10", "20200313", "18363.720"), ("10", "20200527", "19041.264"));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _http.Dispose();
        _direct.Dispose();
        await _server.DisposeAsync();
        _sandbox.Dispose();
    }

    // ----- Centre de téléchargement -----

    [Fact]
    public async Task Recent_versions_come_from_the_download_center()
    {
        var catalog = await Service().LoadAsync(WindowsFamily.Windows11);
        Assert.Equal([("26H2", true), ("25H2", true), ("24H2", true)], catalog.Versions.Select(v => (v.Version, v.IsAvailable)));
        Assert.All(catalog.Catalogs, c => Assert.Null(c.Error));
        Assert.Equal("26300.1000", catalog.Find(new DownloadQuery { Version = "26H2", Language = "fr-FR" })[0].Build);
        Assert.True(catalog.HasOlderVersions);
        Assert.Equal(0, _server.Hits(Index));
        Assert.All(_server.Requests, r => Assert.StartsWith("NTLike/", r.Header("User-Agent"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Page_is_read_again_after_a_day_but_not_its_unchanged_catalogue()
    {
        await Service().LoadAsync(WindowsFamily.Windows11);
        await Service().LoadAsync(WindowsFamily.Windows11);
        Assert.Equal((1, 1), (_server.Hits(Page25H2), _server.Hits(Microsoft + "25/products.xml")));

        _time.Advance(TimeSpan.FromDays(2));
        await Service().LoadAsync(WindowsFamily.Windows11);
        await Service().LoadAsync(WindowsFamily.Windows11);
        Assert.Equal((2, 1), (_server.Hits(Page25H2), _server.Hits(Microsoft + "25/products.xml")));
        Assert.Equal(1, _server.Hits(Link24H2));

        _time.Advance(TimeSpan.FromDays(2));
        _server.Serve(Page25H2, Page(Microsoft + "25b/products.xml"));
        _server.Serve(Microsoft + "25b/products.xml", Catalog("26200.7623"));
        var catalog = await Service().LoadAsync(WindowsFamily.Windows11);
        Assert.Equal("26200.7623", catalog.Find(new DownloadQuery { Version = "25H2", EditionFamily = DownloadEditionFamily.Consumer })[0].Build);

        await Service().LoadAsync(WindowsFamily.Windows11, refresh: true);
        Assert.Equal(2, _server.Hits(Microsoft + "25b/products.xml"));
    }

    [Theory]
    [InlineData("", "La page Microsoft ne propose plus de catalogue.")]
    [InlineData("<html>Nouvelle page</html>", "La page Microsoft ne propose plus de catalogue.")]
    [InlineData("<a href='https://exemple.org/products.xml'>x</a><a href='http://download.microsoft.com/products.xml'>x</a>", "La page Microsoft ne propose plus de catalogue.")]
    [InlineData(null, "Fichier introuvable sur le serveur (404).")]
    public async Task Changed_page_leaves_the_version_with_its_page(string? content, string reason)
    {
        if (content is null)
        {
            _server.Files.Remove(TestHttpServer.PathOf(Page26H2));
        }
        else
        {
            _server.Serve(Page26H2, content);
        }

        var catalog = await Service().LoadAsync(WindowsFamily.Windows11);
        var version = catalog.Versions[0];
        Assert.Equal(("26H2", false, Page26H2), (version.Version, version.IsAvailable, version.PageAddress));
        Assert.Equal(reason, catalog.Catalogs[0].Error);
        Assert.Equal(1, _server.Hits(Page26H2));

        var file = _sandbox.At("products_26H2.xml");
        await File.WriteAllTextAsync(file, Catalog("26300.1000"));
        var service = Service();
        await service.ImportAsync(file);
        Assert.True((await service.LoadAsync(WindowsFamily.Windows11)).Versions[0].IsAvailable);
    }

    [Fact]
    public async Task Changed_page_keeps_the_last_catalogue()
    {
        await Service().LoadAsync(WindowsFamily.Windows11);
        _time.Advance(TimeSpan.FromDays(2));
        _server.Serve(Page26H2, "<html></html>");
        var catalog = await Service().LoadAsync(WindowsFamily.Windows11);
        Assert.True(catalog.Versions[0].IsAvailable);
        Assert.NotNull(catalog.Catalogs[0].Error);
    }

    // ----- Versions anciennes -----

    [Fact]
    public async Task Older_versions_are_announced_then_read_one_at_a_time()
    {
        var service = Service();
        var catalog = await service.LoadOlderAsync(WindowsFamily.Windows11);
        Assert.False(catalog.HasOlderVersions);
        Assert.Equal(["26H2", "25H2", "24H2", "23H2", "22H2", "21H2"], catalog.Versions.Select(v => v.Version));
        Assert.Equal([false, false, false, true, true, true], catalog.Versions.Select(v => v.IsAnnounced));
        Assert.DoesNotContain(_server.Requests, r => r.Path.Contains("/older/", StringComparison.Ordinal));

        catalog = await service.LoadVersionAsync(WindowsFamily.Windows11, "23h2");
        Assert.Equal("22631.2861", catalog.Find(new DownloadQuery { Version = "23H2" })[0].Build);
        Assert.Equal((true, false), (catalog.Versions[3].IsAvailable, catalog.Versions[3].IsAnnounced));
        Assert.Equal(1, _server.Requests.Count(r => r.Path.Contains("/older/", StringComparison.Ordinal)));
        Assert.Equal(1, _server.Hits(Index));
    }

    [Fact]
    public async Task Older_catalogue_is_kept_for_good()
    {
        await Service().LoadVersionAsync(WindowsFamily.Windows10, "1909");
        _time.Advance(TimeSpan.FromDays(300));
        _server.Files.Clear();
        var catalog = await Service().LoadVersionAsync(WindowsFamily.Windows10, "1909");
        Assert.Equal("18363.720", catalog.Find(new DownloadQuery { Version = "1909" })[0].Build);

        // L'index perdu, sa dernière copie sert encore.
        Assert.Contains((await Service().LoadOlderAsync(WindowsFamily.Windows10)).Versions, v => v is { Version: "2004", IsAnnounced: true });
    }

    [Fact]
    public async Task Index_is_read_once_a_day()
    {
        await Service().LoadOlderAsync(WindowsFamily.Windows11);
        await Service().LoadOlderAsync(WindowsFamily.Windows10);
        Assert.Equal(1, _server.Hits(Index));
        await Service().LoadOlderAsync(WindowsFamily.Windows10, refresh: true);
        Assert.Equal(2, _server.Hits(Index));
        _time.Advance(TimeSpan.FromDays(2));
        await Service().LoadOlderAsync(WindowsFamily.Windows10);
        Assert.Equal(3, _server.Hits(Index));
        await Service().LoadOlderAsync(WindowsFamily.Server);
        Assert.Equal(3, _server.Hits(Index));
    }

    [Fact]
    public async Task Index_down_or_unreadable_is_told_in_one_sentence()
    {
        _server.Files.Remove(TestHttpServer.PathOf(Index));
        var service = Service();
        await Assert.ThrowsAsync<DownloadException>(() => service.LoadOlderAsync(WindowsFamily.Windows10));
        _server.Serve(Index, "<html>Maintenance</html>");
        var error = await Assert.ThrowsAsync<DownloadException>(() => service.LoadOlderAsync(WindowsFamily.Windows10));
        Assert.InRange(error.Message.Length, 10, 120);

        var catalog = await service.LoadVersionAsync(WindowsFamily.Windows10, "1909");
        var version = catalog.Versions.Single(v => v.Version == "1909");
        Assert.Equal((false, false, service.PageOf(WindowsFamily.Windows10)), (version.IsAvailable, version.IsAnnounced, version.PageAddress));
        Assert.Equal(error.Message, catalog.Catalogs.Single(c => c.Version == "1909").Error);
        Assert.True(catalog.Versions[0].IsAvailable);

        // Le catalogue manquant ne disparaît qu'après une nouvelle lecture.
        Assert.DoesNotContain((await service.LoadAsync(WindowsFamily.Windows10, refresh: true)).Versions, v => v.Version == "1909");
    }

    [Fact]
    public async Task Removed_catalogue_is_replaced_by_the_previous_one()
    {
        _server.Files.Remove(TestHttpServer.PathOf(Older("20231208")));
        var service = Service();
        var catalog = await service.LoadVersionAsync(WindowsFamily.Windows11, "23H2");
        Assert.Equal("22631.2715", catalog.Find(new DownloadQuery { Version = "23H2" })[0].Build);

        foreach (var date in new[] { "20211115", "20220926", "20231110" })
        {
            _server.Files.Remove(TestHttpServer.PathOf(Older(date)));
        }

        catalog = await service.LoadVersionAsync(WindowsFamily.Windows11, "22H2");
        Assert.Equal("Microsoft ne propose plus le catalogue de cette version.", catalog.Catalogs.Single(c => c.Version == "22H2").Error);
        Assert.False(catalog.Versions.Single(v => v.Version == "22H2").IsAnnounced);
        Assert.InRange(_server.Requests.Count(r => r.Path.Contains("/older/", StringComparison.Ordinal)), 2, 7);
    }

    [Fact]
    public async Task Foreign_links_of_the_index_are_never_followed()
    {
        _server.Serve(Index, "<x><r os=\"Windows 11\" d=\"20231208\" u=\"https://exemple.org/older/products.cab\"/></x>");
        var catalog = await Service().LoadVersionAsync(WindowsFamily.Windows11, "23H2");
        Assert.NotNull(catalog.Catalogs.Single(c => c.Version == "23H2").Error);
        Assert.DoesNotContain(_server.Requests, r => r.Path.StartsWith("/exemple.org", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reading_can_be_cancelled()
    {
        _server.Files[TestHttpServer.PathOf(Index)].HangAfter = 10;
        using var stop = new CancellationTokenSource();
        var service = Service();
        var reading = service.LoadVersionAsync(WindowsFamily.Windows11, "23H2", cancellationToken: stop.Token);
        await UntilAsync(() => _server.Hits(Index) == 1);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);

        // Une lecture abandonnée n'est pas un échec : la version peut être demandée de nouveau.
        _server.Files[TestHttpServer.PathOf(Index)].HangAfter = null;
        Assert.NotEmpty((await service.LoadVersionAsync(WindowsFamily.Windows11, "23H2")).Find(new DownloadQuery { Version = "23H2" }));
    }

    // ----- Évaluations -----

    [Fact]
    public async Task Evaluation_languages_are_found_by_redirection()
    {
        ServeEvaluation(Server2025, "en-us", "SERVER_EVAL_x64FRE_en-us.iso", "SERVER_EVAL_x64FRE_fr-fr.iso", "SERVER_EVAL_x64FRE_jp-jp.iso", "SERVER_EVAL_x64FRE_fr-fr.vhd", null);
        var service = Service();
        var catalog = await service.LoadAsync(WindowsFamily.Server);
        Assert.Contains("2025", catalog.UnreadEvaluations);
        Assert.Equal(["en-US"], Languages(catalog));

        catalog = await service.LoadEvaluationsAsync(WindowsFamily.Server, "2025");
        Assert.Equal(["en-US", "fr-FR", "ja-JP"], Languages(catalog));
        Assert.DoesNotContain("2025", catalog.UnreadEvaluations);
        var french = catalog.Find(new DownloadQuery { Version = "2025", Language = "fr-FR" })[0];
        Assert.Equal(("server-2025-fr-fr", Microsoft + "eval/SERVER_EVAL_x64FRE_fr-fr.iso", 180), (french.Id, french.Address, french.EvaluationDays));
        Assert.Equal((null, "2025"), (catalog.Evaluations[0].Error, catalog.Evaluations[0].Version));

        // Les ISO ne sont pas ouvertes, et la page n'est relue que le lendemain.
        Assert.DoesNotContain(_server.Requests, r => r.Path.EndsWith(".iso", StringComparison.Ordinal));
        Assert.Equal(["en-US", "fr-FR", "ja-JP"], Languages(await Service().LoadEvaluationsAsync(WindowsFamily.Server, "2025")));
        Assert.Equal(1, _server.Hits(Server2025));
        _time.Advance(TimeSpan.FromDays(2));
        await Service().LoadEvaluationsAsync(WindowsFamily.Server, "2025");
        Assert.Equal(2, _server.Hits(Server2025));
    }

    [Fact]
    public async Task Evaluation_languages_named_by_the_page_need_no_locale_in_the_file()
    {
        _server.Serve(Server2025, """
            <a href="https://go.microsoft.com/fwlink/?linkid=1&amp;culture=fr-fr&amp;country=fr">x</a><a href="https://go.microsoft.com/fwlink/?linkid=2&amp;culture=de-de&amp;country=de">x</a>
            """);
        _server.Redirect("https://go.microsoft.com/fwlink/?linkid=1&culture=fr-fr&country=fr", Microsoft + "eval/a.iso");
        _server.Redirect("https://go.microsoft.com/fwlink/?linkid=2&culture=de-de&country=de", "http://download.microsoft.com/download/eval/b.iso");
        var catalog = await Service().LoadEvaluationsAsync(WindowsFamily.Server, "2025");
        Assert.Equal(["de-DE", "en-US", "fr-FR"], Languages(catalog));
        Assert.All(catalog.Images, i => Assert.StartsWith("https://", i.Address ?? "https://", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("<html></html>")]
    [InlineData("<a href='https://go.microsoft.com/fwlink/?linkid=9&culture=en-us'>x</a>")]
    public async Task Unreadable_evaluation_page_leaves_the_known_addresses(string? page)
    {
        if (page is not null)
        {
            _server.Serve(Server2025, page);
        }

        var catalog = await Service().LoadEvaluationsAsync(WindowsFamily.Server, "2025");
        Assert.Equal(["en-US"], Languages(catalog));
        var state = Assert.Single(catalog.Evaluations);
        Assert.InRange(state.Error!.Length, 10, 120);
        Assert.Equal("https://www.microsoft.com/evalcenter/download-windows-server-2025", state.PageAddress);
        Assert.DoesNotContain("2025", catalog.UnreadEvaluations);
    }

    /// <summary>Un lien peut mener à un autre lien, et un serveur peut refuser HEAD.</summary>
    [Fact]
    public async Task Evaluation_links_are_followed_to_the_end()
    {
        const string First = "https://go.microsoft.com/fwlink/?linkid=0&culture=en-us&country=us";
        const string Second = "https://go.microsoft.com/fwlink/?linkid=1&culture=en-us&country=us";
        ServeEvaluation(Server2025, "en-us", "SERVER_EVAL_x64FRE_fr-fr.iso", "SERVER_EVAL_x64FRE_de-de.iso");
        _server.Redirect(First, "https://aka.ms/ws2025-fr");
        _server.Redirect("https://aka.ms/ws2025-fr", "https://go.microsoft.com/fwlink/?linkid=77");
        _server.Redirect("https://go.microsoft.com/fwlink/?linkid=77", Microsoft + "eval/SERVER_EVAL_x64FRE_fr-fr.iso");
        _server.Files[TestHttpServer.PathOf(Second)].Failures.Enqueue(405);
        Assert.Equal(["de-DE", "en-US", "fr-FR"], Languages(await Service().LoadEvaluationsAsync(WindowsFamily.Server, "2025")));
        Assert.DoesNotContain(_server.Requests, r => r.Path.EndsWith(".iso", StringComparison.Ordinal));
        Assert.Equal(1, _server.Requests.Count(r => r.Method == "GET" && r.Path == TestHttpServer.PathOf(Second)));
    }

    [Fact]
    public async Task Links_that_lead_elsewhere_are_named()
    {
        ServeEvaluation(Server2025, "en-us", "SERVER_EVAL_x64FRE_fr-fr.vhd");
        var state = Assert.Single((await Service().LoadEvaluationsAsync(WindowsFamily.Server, "2025")).Evaluations);
        Assert.Equal("Les liens de la page Microsoft ne mènent à aucune ISO (download.microsoft.com).", state.Error);

        // Une boucle de redirections s'arrête.
        _server.Redirect("https://go.microsoft.com/fwlink/?linkid=0&culture=en-us&country=us", "https://go.microsoft.com/fwlink/?linkid=0&culture=en-us&country=us");
        state = Assert.Single((await Service().LoadEvaluationsAsync(WindowsFamily.Server, "2025", refresh: true)).Evaluations);
        Assert.Equal("Les liens de la page Microsoft ne mènent à aucune ISO (go.microsoft.com).", state.Error);
    }

    [Fact]
    public async Task Evaluation_file_outside_Microsoft_is_ignored()
    {
        ServeEvaluation(Server2025, "en-us", "SERVER_EVAL_x64FRE_fr-fr.iso");
        _server.Redirect("https://go.microsoft.com/fwlink/?linkid=0&culture=en-us&country=us", "https://exemple.org/SERVER_EVAL_x64FRE_fr-fr.iso");
        Assert.Equal(["en-US"], Languages(await Service().LoadEvaluationsAsync(WindowsFamily.Server, "2025")));
    }

    [Fact]
    public async Task Failing_redirections_stop_and_are_retried_later()
    {
        ServeEvaluation(Server2025, "en-us", [.. Enumerable.Repeat("SERVER_EVAL_x64FRE_fr-fr.iso", 60)]);
        foreach (var file in _server.Files.Where(f => f.Key.StartsWith("/go.microsoft.com/fwlink/?linkid=", StringComparison.Ordinal)).Skip(1))
        {
            file.Value.Failures.Enqueue(503);
        }

        var service = Service();
        await service.LoadEvaluationsAsync(WindowsFamily.Server, "2025");
        Assert.InRange(_server.Requests.Count(r => r.Method == "HEAD"), 1, 12);
        Assert.Contains("2025", (await Service().LoadAsync(WindowsFamily.Server)).UnreadEvaluations);
    }

    [Fact]
    public async Task Current_evaluation_page_covers_the_newest_version()
    {
        ServeEvaluation(
            Enterprise11,
            "en-us",
            "26300.1000.260915-1905.26h2_ge_release_svc_refresh_CLIENTENTERPRISEEVAL_OEMRET_x64FRE_fr-fr.iso",
            "26100.1742.240906-0331.ge_release_svc_refresh_CLIENT_LTSC_EVAL_x64FRE_fr-fr.iso");
        var service = Service();
        var catalog = await service.LoadAsync(WindowsFamily.Windows11);
        Assert.Equal(["26H2", "25H2", "24H2"], catalog.UnreadEvaluations);
        catalog = await service.LoadEvaluationsAsync(WindowsFamily.Windows11, "26H2");
        Assert.Equal("windows11-26h2-enterprise-fr-fr", Assert.Single(catalog.Find(new DownloadQuery { Version = "26H2", Evaluation = true })).Id);
        Assert.Contains(catalog.Images, i => i.Id == "windows11-24h2-ltsc-fr-fr");

        // La page IoT reste à lire pour 24H2.
        Assert.Equal(["24H2"], catalog.UnreadEvaluations);
    }

    // ----- Ligne de commande -----

    [Fact]
    public async Task Query_reads_only_what_it_needs()
    {
        ServeEvaluation(Server2025, "en-us", "SERVER_EVAL_x64FRE_fr-fr.iso");
        Assert.NotEmpty((await Service().LoadAsync(WindowsFamily.Windows11, new DownloadQuery())).Images);
        Assert.NotEmpty((await Service().LoadAsync(WindowsFamily.Windows11, new DownloadQuery { Version = "25H2", Language = "fr-FR" })).Images);
        Assert.Equal((0, 0), (_server.Hits(Index), _server.Hits(Enterprise11)));

        var old = new DownloadQuery { Version = "1909", Language = "fr-fr" };
        Assert.NotEmpty((await Service().LoadAsync(WindowsFamily.Windows10, old)).Find(old));

        var english = new DownloadQuery { Version = "2025", Language = "en-US" };
        Assert.NotEmpty((await Service().LoadAsync(WindowsFamily.Server, english)).Find(english));
        Assert.Equal(0, _server.Hits(Server2025));
    }

    [Fact]
    public async Task Query_without_version_reads_the_evaluations_of_every_version()
    {
        ServeEvaluation(Server2025, "en-us", "SERVER_EVAL_x64FRE_fr-fr.iso");
        ServeEvaluation(Server2012 + "-r2", "fr-fr", "9600.17050.WINBLUE_REFRESH.140317-1640_X64FRE_SERVER_EVAL_FR-FR.ISO");
        var french = new DownloadQuery { Language = "fr-FR" };
        var catalog = await Service().LoadAsync(WindowsFamily.Server, french);
        Assert.Equal(["2025", "2012 R2"], catalog.Find(french).Select(i => i.Version));
        Assert.Empty(catalog.UnreadEvaluations);
        Assert.Equal(["2022", "2019", "2016"], catalog.Evaluations.Where(e => e.Error is not null).Select(e => e.Version).Distinct());

        await Service().LoadAsync(WindowsFamily.Server, french);
        Assert.Equal((1, 1), (_server.Hits(Server2025), _server.Hits(Server2012 + "-r2")));
    }

    [Fact]
    public async Task Version_known_by_its_evaluation_page_only_is_listed()
    {
        ServeEvaluation(Server2012, "fr-fr", "9200.16384.WIN8_RTM.120725-1247_X64FRE_SERVER_EVAL_FR-FR.ISO");
        var page = new EvaluationSource
        {
            Id = "windows-server-2012", Family = WindowsFamily.Server, Versions = ["2012"], Days = 180, Address = Server2012, Page = "https://www.microsoft.com/evalcenter/download-windows-server-2012",
        };
        var service = Service(new DownloadSources { Evaluations = [page] });
        var catalog = await service.LoadAsync(WindowsFamily.Server);
        var version = Assert.Single(catalog.Versions);
        Assert.Equal("2012", version.Version);
        Assert.Equal((false, "https://www.microsoft.com/evalcenter/download-windows-server-2012"), (version.IsAvailable, version.PageAddress));
        Assert.Contains("2012", catalog.UnreadEvaluations);

        catalog = await service.LoadEvaluationsAsync(WindowsFamily.Server, "2012");
        Assert.True(catalog.Versions.Single(v => v.Version == "2012").IsAvailable);
        Assert.Equal("server-2012-fr-fr", Assert.Single(catalog.Find(new DownloadQuery { Version = "2012" })).Id);
    }

    [Fact]
    public async Task Silent_server_of_an_imported_catalogue_is_given_up()
    {
        const string Address = Microsoft + "muet/products.xml";
        _server.Serve(Address, Catalog("26300.1000"));
        _server.Files[TestHttpServer.PathOf(Address)].HangAfter = 10;
        var service = new DownloadCatalogService(_http, new ProcessRunner(), _sandbox.At("cache"), time: new HastyTime());
        var error = await Assert.ThrowsAsync<DownloadException>(() => service.ImportAsync(Address).WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal("Le serveur de catalogues ne répond pas.", error.Message);
    }

    [Theory]
    [InlineData("windows11-24h2-26100.1742-fr-fr-x64-consumer", true)]
    [InlineData("windows10-1909-18363.720-fr-fr-x64-consumer", true)]
    [InlineData("server-2025-fr-fr", true)]
    [InlineData("server-2012r2-en-us", true)]
    [InlineData("windows10-1909-0.0-fr-fr-x64-consumer", false)]
    [InlineData("autre", false)]
    public async Task Identifier_is_found_wherever_the_image_is(string id, bool isFound)
    {
        ServeEvaluation(Server2025, "en-us", "SERVER_EVAL_x64FRE_fr-fr.iso");
        var image = await Service().FindAsync(id);
        Assert.Equal(isFound ? id : null, image?.Id);
    }

    [Fact]
    public async Task Read_only_cache_folder_does_not_prevent_anything()
    {
        await File.WriteAllTextAsync(_sandbox.At("cache"), "un fichier à la place du dossier");
        ServeEvaluation(Server2025, "en-us", "SERVER_EVAL_x64FRE_fr-fr.iso");
        var service = Service();
        await service.LoadVersionAsync(WindowsFamily.Windows10, "1909");
        Assert.NotEmpty((await service.LoadOlderAsync(WindowsFamily.Windows10)).Find(new DownloadQuery { Version = "1909" }));
        Assert.Equal((1, 1), (_server.Hits(Index), _server.Hits(Link10)));
        Assert.Contains("fr-FR", Languages(await service.LoadEvaluationsAsync(WindowsFamily.Server, "2025")));
    }

    /// <summary>Horloge dont les délais passent cent fois plus vite.</summary>
    private sealed class HastyTime : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state, dueTime > TimeSpan.Zero ? dueTime / 100 : dueTime, period);
    }

    private static string[] Languages(DownloadCatalog catalog) =>
        [.. catalog.Find(new DownloadQuery { Version = "2025" }).Select(i => i.Language).Distinct().Order(StringComparer.Ordinal)];

    private static async Task UntilAsync(Func<bool> condition)
    {
        while (!condition())
        {
            await Task.Delay(5);
        }
    }

    private static string Page(string file) =>
        $"<html><a href=\"https://www.microsoft.com/fr-fr/\">x</a><script>{{\"downloadFile\":[{{\"url\":\"{file.Replace("/", "\\/", StringComparison.Ordinal)}\"}}]}}</script></html>";

    private static string Catalog(string build)
    {
        var number = build.Replace(".", string.Empty, StringComparison.Ordinal);
        return SampleCatalogs.Wrap(
            SampleCatalogs.File(build + ".x_CLIENTCONSUMER_RET_x64FRE_fr-fr.esd", "fr-fr", "Core", "x64", number.PadLeft(64, '0')),
            SampleCatalogs.File(build + ".x_CLIENTBUSINESS_VOL_x64FRE_fr-fr.esd", "fr-fr", "Enterprise", "x64", number.PadLeft(64, '1')));
    }

    private static string Older(string date) => Microsoft + "older/" + date + "/products.cab";

    private void ServeIndex(params (string System, string Date, string Build)[] entries)
    {
        var xml = new StringBuilder("<productsDb><versions>");
        foreach (var system in entries.GroupBy(e => e.System))
        {
            xml.Append(CultureInfo.InvariantCulture, $"<version number=\"{system.Key}\"><releases>");
            foreach (var (_, date, build) in system)
            {
                xml.Append(CultureInfo.InvariantCulture, $"<release><date>{date}</date><cabLink>{Older(date)}</cabLink></release>");
                _server.Serve(Older(date), Catalog(build));
            }

            xml.Append("</releases></version>");
        }

        _server.Serve(Index, xml.Append("</versions></productsDb>").ToString());
    }

    /// <summary>Page dont chaque lien redirige vers un fichier ; null = lien mort.</summary>
    private void ServeEvaluation(string page, string culture, params string?[] files)
    {
        var html = new StringBuilder("<html><a href=\"https://go.microsoft.com/fwlink/?LinkId=521839\">Confidentialité</a>");
        for (var i = 0; i < files.Length; i++)
        {
            var link = $"https://go.microsoft.com/fwlink/?linkid={i}&culture={culture}&country=us";
            html.Append(CultureInfo.InvariantCulture, $"<a href=\"{link.Replace("&", "&amp;", StringComparison.Ordinal)}\">64-bit edition</a>");
            if (files[i] is { } file)
            {
                _server.Redirect(link, Microsoft + "eval/" + file);
            }
        }

        _server.Serve(page, html.Append("</html>").ToString());
    }

    private DownloadCatalogService Service(DownloadSources? sources = null) => new(_http, new ProcessRunner(), _sandbox.At("cache"), sources, time: _time, direct: _direct);
}
