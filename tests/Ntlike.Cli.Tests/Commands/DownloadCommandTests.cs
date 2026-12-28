using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Download;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Spectre.Console.Testing;

namespace Ntlike.Cli.Tests.Commands;

public sealed class DownloadCommandTests : IDisposable
{
    private const string Server = "https://images.exemple.local/";

    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();
    private readonly FakeFiles _files = new();
    private readonly DownloadSources _sources;

    public DownloadCommandTests()
    {
        var french = _files.Add(Server + "fr.iso", 3_000_000);
        var english = _files.Add(Server + "en.iso", 1000);
        _sources = new DownloadSources
        {
            IsoImages =
            [
                new IsoImageSource
                {
                    Id = "windows11-25h2-enterprise", Family = WindowsFamily.Windows11, Version = "25H2", Build = "26200.1", Edition = "Entreprise", EditionFamily = DownloadEditionFamily.Enterprise, EvaluationDays = 90,
                    Images = [new() { Language = "fr-FR", Address = Server + "fr.iso", Size = 3_000_000, Sha256 = french }, new() { Language = "en-US", Address = Server + "en.iso", Sha256 = english }],
                },
                new IsoImageSource { Id = "server-2012", Family = WindowsFamily.Server, Version = "2012", Edition = "Standard", EditionFamily = DownloadEditionFamily.Server, Page = "https://pages.exemple.local/2012", Languages = ["en-US"] },
            ],
            Pages = [new() { Family = WindowsFamily.Windows10, Address = "https://pages.exemple.local/10" }],
        };
        _host.Services.AddSingleton(new DownloadConnection(DownloadHttp.Configure(new HttpClient(_files))));
        _host.Services.AddSingleton(sp => new DownloadService(
            sp.GetRequiredService<DownloadConnection>(), _host.Runner, sp.GetRequiredService<IToolLocator>(), _host.Dism, _host.Host)
        {
            Sources = _sources,
            LinuxSources = Distributions(),
            CacheFolder = _directory.File("cache"),
        });
    }

    public void Dispose()
    {
        _host.Dispose();
        _files.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void List_GroupsTheLanguagesOfAnImage()
    {
        var all = _host.Run("download", "list");
        var filtered = _host.Run("download", "list", "w11", "--language", "fr-fr", "--architecture", "amd64", "--edition", "enterprise", "--release", "25h2");
        var none = _host.Run("download", "list", "server", "--edition", "Core");

        Assert.Equal(ExitCodes.Success, all.ExitCode);
        Assert.Contains("windows11-25h2-enterprise ", all.Output);
        Assert.Contains("en-US, fr-FR", all.Output);
        Assert.Contains("adresse à fournir", all.Output);
        Assert.Contains("windows11-25h2-enterprise-fr-fr", filtered.Output);
        Assert.Contains("ISO, 3 Mo", filtered.Output);
        Assert.DoesNotContain("server-2012", filtered.Output);
        Assert.Contains("aucune image", none.Errors);
    }

    [Fact]
    public void List_Json()
    {
        using var json = JsonDocument.Parse(_host.Run("download", "list", "windows11", "--json").Output);

        var image = json.RootElement.EnumerateArray().Single(i => i.GetProperty("language").GetString() == "fr-FR");
        Assert.Equal("windows11-25h2-enterprise-fr-fr", image.GetProperty("id").GetString());
        Assert.Equal("x64", image.GetProperty("architecture").GetString());
        Assert.Equal("enterprise", image.GetProperty("editionFamily").GetString());
        Assert.Equal(90, image.GetProperty("evaluationDays").GetInt32());
        Assert.Equal("iso", image.GetProperty("format").GetString());
    }

    [Fact]
    public void List_ReadsAnOlderVersionOnlyWhenItIsAsked()
    {
        ServeOlder();

        var current = _host.Run("download", "list", "windows10");
        Assert.Contains("aucune image", current.Errors);
        Assert.Empty(_files.Requests);

        var versions = _host.Run("download", "list", "windows10", "--versions");
        Assert.Matches(@"Windows 10\s+│?\s*1809\s+│?\s*oui", versions.Output);
        using var json = JsonDocument.Parse(_host.Run("download", "list", "windows10", "--versions", "--json").Output);
        Assert.Equal("1809", json.RootElement.EnumerateArray().Single(v => v.GetProperty("available").GetBoolean()).GetProperty("version").GetString());

        var older = _host.Run("download", "list", "--release", "1809");
        Assert.Contains("windows10-1809-", older.Output);
        Assert.Contains("fr-FR", older.Output);
    }

    [Fact]
    public void Get_FindsAnOlderVersionByItsIdentifier()
    {
        ServeOlder();
        using var json = JsonDocument.Parse(_host.Run("download", "list", "windows10", "--release", "1809", "--json").Output);
        var id = json.RootElement[0].GetProperty("id").GetString()!;
        var group = id.Replace("-fr-fr", string.Empty, StringComparison.Ordinal);

        // Fichier absent du serveur simulé : l'identifiant, lui, est trouvé.
        Assert.All(
            [_host.Run("download", "get", id, "-o", _directory.File("a")), _host.Run("download", "get", group, "--language", "fr-FR", "-o", _directory.File("b"))],
            r => Assert.Equal(ExitCodes.RemoteServiceFailed, r.ExitCode));
        Assert.Equal("https://pages.exemple.local/10", _host.Run("download", "page", id).Output.Trim());
    }

    [Fact]
    public void List_SaysWhichSourceIsUnreadable()
    {
        _sources.Index = Server + "absent.php";

        var versions = _host.Run("download", "list", "windows10", "--versions");
        var older = _host.Run("download", "list", "windows10", "--release", "1809");

        Assert.Equal(ExitCodes.Success, versions.ExitCode);
        Assert.Contains("Windows 10, versions anciennes : ", versions.Errors);
        Assert.Contains("Windows 10 1809 : ", older.Errors);
    }

    [Fact]
    public void List_NamesInOneLineTheEvaluationPagesNotRead()
    {
        _sources.Evaluations = [Evaluation("2016"), Evaluation("2012")];

        var list = _host.Run("download", "list", "server", "--language", "fr-FR");
        var versions = _host.Run("download", "list", "server", "--versions");

        Assert.Equal(ExitCodes.Success, list.ExitCode);
        Assert.Contains("Windows Server 2016, 2012 : Fichier introuvable sur le serveur (404).", list.Errors);
        Assert.Contains("2016", versions.Output);

        static EvaluationSource Evaluation(string version) =>
            new() { Id = version, Family = WindowsFamily.Server, Versions = [version], Address = Server + "eval/" + version, Page = "https://pages.exemple.local/" + version };
    }

    [Fact]
    public void List_KeepsTheEvaluationsOnly()
    {
        var evaluations = _host.Run("download", "list", "--evaluation");

        Assert.Contains("windows11-25h2-enterprise", evaluations.Output);
        Assert.DoesNotContain("server-2012", evaluations.Output);
    }

    [Theory]
    [InlineData("windows11-25h2-enterprise", "--language", "fr-FR")]
    [InlineData("windows11-25h2-enterprise-fr-fr")]
    public void Get_EndsWithThePathOfTheVerifiedImage(string id, params string[] options)
    {
        var result = _host.Run(["download", "get", id, .. options, "--output", _directory.File("images"), "--yes"]);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Empty(result.Errors);
        var path = _directory.File(Path.Combine("images", "Windows11_25H2_26200.1_fr-FR_x64_Enterprise_Eval.iso"));
        Assert.Equal(path, result.Output.Trim().Split('\n')[^1].Trim());
        Assert.Equal(3_000_000, new FileInfo(path).Length);
        Assert.Contains("Téléchargement 100 %", result.Output);

        // Image présente : rien n'est téléchargé à nouveau, sauf avec --force.
        var requests = _files.Requests.Count;
        var again = _host.Run(["download", "get", id, .. options, "-o", _directory.File("images")]);
        Assert.Equal(path, again.Output.Trim());
        Assert.Equal(requests, _files.Requests.Count);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run(["download", "get", id, .. options, "-o", _directory.File("images"), "--force"]).ExitCode);
        Assert.Equal(ExitCodes.Success, _host.Run(["download", "get", id, .. options, "-o", _directory.File("images"), "--force", "--yes"]).ExitCode);
        Assert.True(_files.Requests.Count > requests);
    }

    [Fact]
    public void Get_WritesTheRequestedFileAndResumesIt()
    {
        var file = _directory.File("Win11.iso");
        _files.CutAfter = 1_000_000;

        var cut = _host.Run("download", "get", "windows11-25h2-enterprise", "--language", "fr-FR", "--output", file, "--json");
        var resumed = _host.Run("download", "get", "windows11-25h2-enterprise", "--language", "fr-FR", "--output", file, "--json");

        // Le moteur reprend lui-même après une coupure ; dans les deux cas, le fichier final est complet.
        Assert.Contains(_files.Requests, r => r.Headers.Range is { } range && range.Ranges.First().From > 0);
        Assert.Equal(ExitCodes.Success, cut.ExitCode);
        Assert.Equal(ExitCodes.Success, resumed.ExitCode);
        Assert.Equal(3_000_000, new FileInfo(file).Length);
        Assert.Equal([file], Directory.GetFiles(_directory.Path));
        using var json = JsonDocument.Parse(cut.Output);
        Assert.Equal(file, json.RootElement.GetProperty("path").GetString());
        Assert.Equal("ready", json.RootElement.GetProperty("state").GetString());
        Assert.True(json.RootElement.GetProperty("verified").GetBoolean());
        Assert.Contains("Téléchargement", cut.Errors);
    }

    [Fact]
    public void Get_RefusesWhatItCannotChoose()
    {
        var language = _host.Run("download", "get", "windows11-25h2-enterprise");
        var missing = _host.Run("download", "get", "windows11-25h2-enterprise", "--language", "de-DE");
        var unknown = _host.Run("download", "get", "windows95");
        var page = _host.Run("download", "get", "server-2012", "--language", "en-US");
        var extension = _host.Run("download", "get", "windows11-25h2-enterprise-fr-fr", "-o", _directory.File("x.esd"));

        Assert.All([language, missing, unknown, extension], r => Assert.Equal(ExitCodes.InvalidArguments, r.ExitCode));
        Assert.Contains("en-US, fr-FR", language.Errors);
        Assert.Contains("en-US, fr-FR", missing.Errors);
        Assert.Contains("ntlike download list", unknown.Errors);
        Assert.Equal(ExitCodes.Error, page.ExitCode);
        Assert.Contains("https://pages.exemple.local/2012", page.Errors);
        Assert.Contains("x.iso", extension.Errors);
        Assert.Empty(_files.Requests);
    }

    [Theory]
    [InlineData("windows11-enterprise", "fr-FR", "windows11-26h2-enterprise-fr-fr")]
    [InlineData("windows11-enterprise", "de-DE", "windows11-25h2-enterprise-de-de")]
    [InlineData("w11-enterprise-fr", null, "windows11-26h2-enterprise-fr-fr")]
    [InlineData("26h2-enterprise", "fr-fr", "windows11-26h2-enterprise-fr-fr")]
    [InlineData("windows11-25h2-enterprise", "de-DE", "windows11-25h2-enterprise-de-de")]
    [InlineData("windows11-26h2-arm64", "fr-FR", "windows11-26h2-enterprise-arm64-fr-fr")]
    public void Get_AcceptsAPartOfAnIdentifier(string request, string? language, string expected)
    {
        _sources.IsoImages =
        [
            .. _sources.IsoImages, Image("windows11-26h2-enterprise", "26H2", "fr-FR", "en-US"), Image("windows11-25h2-enterprise", "25H2", "de-DE"),
            Image("windows11-26h2-enterprise-arm64", "26H2", "fr-FR"),
        ];

        // Les adresses n'existent pas sur le serveur simulé : la première demande dit quelle image a été choisie.
        string[] options = language is null ? [] : ["--language", language];
        var result = _host.Run(["download", "get", request, .. options, "-o", _directory.File("images")]);

        Assert.True(_files.Requests.Count > 0, result.All);
        Assert.Equal(Server + expected + ".iso", _files.Requests[0].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public void Get_NamesTheImagesBetweenWhichItCannotChoose()
    {
        _sources.IsoImages = [.. _sources.IsoImages, Image("windows11-25h2-ltsc", "25H2", "fr-FR"), Image("windows11-24h2-ltsc", "24H2", "fr-FR")];

        var several = _host.Run("download", "get", "windows11", "--language", "fr-FR");
        var unknown = _host.Run("download", "get", "windows11-consumer", "--language", "fr-FR");

        Assert.All([several, unknown], r => Assert.Equal(ExitCodes.InvalidArguments, r.ExitCode));
        Assert.Contains("windows11-25h2-enterprise-fr-fr", several.Errors);
        Assert.Contains("windows11-25h2-ltsc-fr-fr", several.Errors);
        Assert.DoesNotContain("24h2", several.Errors);
        Assert.Contains("Image inconnue", unknown.Errors);
    }

    [Fact]
    public void Url_ChecksTheFingerprint()
    {
        var hash = _files.Add(Server + "perso.iso", 5000);

        var good = _host.Run("download", "url", Server + "perso.iso", "--sha256", hash, "-o", _directory.File("a"));
        var bad = _host.Run("download", "url", Server + "perso.iso", "--sha256", new string('0', 64), "-o", _directory.File("b"));
        var absent = _host.Run("download", "url", Server + "absent.iso", "--sha256", hash, "-o", _directory.File("c"));

        Assert.Equal(ExitCodes.Success, good.ExitCode);
        Assert.Equal(_directory.File(Path.Combine("a", "perso.iso")), good.Output.Trim().Split('\n')[^1].Trim());
        Assert.Equal(ExitCodes.RemoteServiceFailed, bad.ExitCode);
        Assert.False(File.Exists(_directory.File(Path.Combine("b", "perso.iso"))));
        Assert.Equal(ExitCodes.RemoteServiceFailed, absent.ExitCode);
    }

    [Fact]
    public void Url_WithoutAVersion_AsksForTheFingerprint()
    {
        var hash = _files.Add(Server + "perso.iso", 5000);
        (_files.CutAfter, _files.KeepsCutting, _files.Version) = (1000, true, null);
        var folder = _directory.File("images");

        var cut = _host.Run("download", "url", Server + "perso.iso", "-o", folder);
        var good = _host.Run("download", "url", Server + "perso.iso", "--sha256", hash, "-o", folder);

        Assert.Equal(ExitCodes.RemoteServiceFailed, cut.ExitCode);
        Assert.Contains("n'identifie pas la version du fichier", cut.Errors);
        Assert.Contains("Ajoutez --sha256 <EMPREINTE>.", cut.Errors);
        Assert.Equal(ExitCodes.Success, good.ExitCode);
    }

    [Fact]
    public void Page_ShowsTheOfficialAddress()
    {
        Assert.Equal("https://pages.exemple.local/10", _host.Run("download", "page", "windows10").Output.Trim());
        Assert.Equal("https://pages.exemple.local/2012", _host.Run("download", "page", "server-2012-en-us").Output.Trim());
        Assert.Equal("https://pages.exemple.local/2012", _host.Run("download", "page", "server-en").Output.Trim());
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("download", "page", "inconnue").ExitCode);
    }

    [Fact]
    public void List_NamesTheFamiliesOfWindowsAndLinux()
    {
        var table = _host.Run("download", "list", "--families");
        using var json = JsonDocument.Parse(_host.Run("download", "list", "--families", "--json").Output);

        Assert.Matches(@"server\s+│\s+Windows Server", table.Output);
        Assert.Matches(@"demo\s+│\s+Démo\s+│\s+https://demo.exemple.local/", table.Output);
        Assert.Equal(["windows11", "windows10", "server", "demo", "compte"], json.RootElement.EnumerateArray().Select(f => f.GetProperty("id").GetString()));
        Assert.Equal([false, false, false, true, true], json.RootElement.EnumerateArray().Select(f => f.GetProperty("linux").GetBoolean()));
        Assert.Empty(_files.Requests);
    }

    [Fact]
    public void List_ShowsTheVersionsAndTheFilesOfADistribution()
    {
        ServeDistribution();
        var versions = _host.Run("download", "list", "demo", "--versions");
        var files = _host.Run("download", "list", "Démo");
        var chosen = _host.Run("download", "list", "demo", "--release", "vieille", "--edition", "bureau", "--architecture", "x64");
        var none = _host.Run("download", "list", "demo", "--architecture", "riscv64");
        using var json = JsonDocument.Parse(_host.Run("download", "list", "demo", "--json").Output);
        using var versionsJson = JsonDocument.Parse(_host.Run("download", "list", "demo", "--versions", "--json").Output);

        Assert.Matches(@"Démo\s+│\s+2 LTS\s+│\s+neuve\s+│\s+02/05/2025\s+│\s+02/05/2035", versions.Output);
        Assert.Contains("demo/2/demo-2-serveur-amd64.iso", files.Output);
        Assert.Contains("demo/2/demo-2-cloud-arm64.img.xz", files.Output);
        Assert.DoesNotContain("demo/1/", files.Output);
        Assert.Contains("demo/1/demo-1-bureau-amd64.iso", chosen.Output);
        Assert.Contains("aucune image", none.Errors);

        var first = json.RootElement[0];
        Assert.Equal("demo/2/demo-2-serveur-amd64.iso", first.GetProperty("id").GetString());
        Assert.Equal(("Démo 2 LTS", "Serveur", "amd64", "2035-05-02"), (
            first.GetProperty("name").GetString(), first.GetProperty("edition").GetString(), first.GetProperty("architecture").GetString(), first.GetProperty("endOfSupport").GetString()));
        Assert.Equal(64, first.GetProperty("checksum").GetString()!.Length);
        Assert.Equal(["2", "1"], versionsJson.RootElement.EnumerateArray().Select(v => v.GetProperty("version").GetString()));
    }

    [Fact]
    public void Get_DownloadsTheFileOfADistribution()
    {
        ServeDistribution();
        var folder = _directory.File("images");
        var all = _host.Run("download", "get", "demo", "-o", folder);
        var part = _host.Run("download", "get", "demo/2/cloud-arm64", "-o", folder, "--json");
        var named = _host.Run("download", "get", "demo/neuve/cloud", "-o", _directory.File("disque.img.xz"));
        var again = _host.Run("download", "get", "demo/neuve/cloud", "-o", _directory.File("disque.img.xz"));
        var extension = _host.Run("download", "get", "demo/neuve/cloud", "-o", _directory.File("disque.iso"));

        Assert.Equal((ExitCodes.Success, Path.Combine(folder, "demo-2-serveur-amd64.iso")), (all.ExitCode, all.Output.Trim().Split('\n')[^1].Trim()));
        using var json = JsonDocument.Parse(part.Output);
        Assert.Equal((Path.Combine(folder, "demo-2-cloud-arm64.img.xz"), true), (json.RootElement.GetProperty("path").GetString(), json.RootElement.GetProperty("verified").GetBoolean()));
        Assert.Equal(_directory.File("disque.img.xz"), named.Output.Trim().Split('\n')[^1].Trim());
        Assert.Equal((ExitCodes.Success, 5000), (again.ExitCode, new FileInfo(_directory.File("disque.img.xz")).Length));
        Assert.Contains("disque.img.xz", extension.Errors);
    }

    [Fact]
    public void Distribution_ErrorsSayWhatToDo()
    {
        ServeDistribution();
        (string[] Command, int ExitCode, string Text)[] cases =
        [
            (["list", "beos"], ExitCodes.InvalidArguments, "ntlike download list --families"),
            (["list", "demo", "--release", "9"], ExitCodes.InvalidArguments, "ntlike download list demo --versions"),
            (["list", "demo", "--language", "fr-FR"], ExitCodes.InvalidArguments, "--language ne vaut que pour Windows."),
            (["list", "demo", "--evaluation"], ExitCodes.InvalidArguments, "--evaluation ne vaut que pour Windows."),
            (["list", "windows11", "--architecture", "riscv64"], ExitCodes.InvalidArguments, "Architecture absente de Windows : riscv64."),
            (["list", "compte"], ExitCodes.Error, "https://compte.exemple.local/"),
            (["get", "compte"], ExitCodes.Error, "ntlike download url"),
            (["get", "demo/2/absent"], ExitCodes.InvalidArguments, "Image inconnue : demo/2/absent."),
            (["get", "demo", "--language", "fr-FR"], ExitCodes.InvalidArguments, "--language ne vaut que pour Windows."),
        ];
        foreach (var (command, exitCode, text) in cases)
        {
            var result = _host.Run(["download", .. command]);
            Assert.True(exitCode == result.ExitCode && result.Errors.Contains(text, StringComparison.Ordinal), string.Join(' ', command) + "\n" + result.All);
        }

        Assert.Equal("https://compte.exemple.local/", _host.Run("download", "page", "compte").Output.Trim());
        Assert.Equal("https://demo.exemple.local/", _host.Run("download", "page", "demo/2").Output.Trim());
    }

    [Fact]
    public void Distribution_ThatDoesNotAnswerIsNamed()
    {
        // Rien n'est servi : la page des versions est absente.
        var files = _host.Run("download", "list", "demo");
        var versions = _host.Run("download", "list", "demo", "--versions");

        Assert.Equal(ExitCodes.RemoteServiceFailed, files.ExitCode);
        Assert.Contains("Aucune version trouvée chez l'éditeur.", files.Errors);
        Assert.Equal(ExitCodes.Success, versions.ExitCode);
        Assert.Contains("aucune version ; page : https://demo.exemple.local/", versions.Errors);
    }

    [Fact]
    public void Progress_WritesOneLinePerFivePercent()
    {
        var console = new TestConsole();
        var lines = new DownloadProgressView.Lines(console);

        for (var i = 0; i <= 1000; i++)
        {
            lines.Report(new DownloadProgress(DownloadStage.Download, i * 6_600_000L, 6_600_000_000, 52_000_000, TimeSpan.FromSeconds(120)));
        }

        lines.Report(new DownloadProgress(DownloadStage.Prepare, 0, null) { StagePercent = 0, Notice = "Reprise" });
        lines.Report(new DownloadProgress(DownloadStage.Prepare, 0, null) { StagePercent = 50 });

        var written = console.Output.Trim().Split('\n');
        Assert.Equal(21 + 3, written.Length);
        Assert.Equal("Téléchargement   5 %  315 Mo sur 6,1 Go · 50 Mo/s · reste 2 min", written[1].Trim());
        Assert.StartsWith("Téléchargement 100 %", written[20]);
        Assert.Equal(["Reprise", "Préparation   0 %", "Préparation  50 %"], written[21..].Select(l => l.Trim()));
    }

    /// <summary>Deux distributions : une avec sa liste, une qui demande un compte.</summary>
    private static LinuxDownloadSources Distributions() => LinuxDownloadSources.Parse($$"""
        {"systems":[
          {"id":"demo","name":"Démo","page":"https://demo.exemple.local/","order":["Serveur"],
           "versions":[{"version":"2","name":"2 LTS","codename":"neuve","date":"2025-05-02","end":"2035-05-02","lts":true},{"version":"1","codename":"vieille","date":"2015-05-02","end":"2020-05-02"}],
           "editions":[{"match":"serveur","name":"Serveur"},{"match":"bureau","name":"Bureau"},{"match":"cloud","name":"Cloud"}],
           "sites":[{"index":"{{Server}}demo/","match":"^(?<version>\\d+)$","folders":["{name}/"]}]},
          {"id":"compte","name":"Compte","page":"https://compte.exemple.local/"}
        ]}
        """);

    private void ServeDistribution()
    {
        _files.Add(Server + "demo/", "<a href=\"1/\">1/</a> <a href=\"2/\">2/</a>");
        foreach (var (version, names) in new[] { ("1", new[] { "demo-1-bureau-amd64.iso" }), ("2", ["demo-2-cloud-arm64.img.xz", "demo-2-serveur-amd64.iso"]) })
        {
            var folder = $"{Server}demo/{version}/";
            _files.Add(folder + "SHA256SUMS", string.Concat(names.Select(n => _files.Add(folder + n, 5000) + "  " + n + "\n")));
            _files.Add(folder, "<a href=\"SHA256SUMS\">SHA256SUMS</a>" + string.Concat(names.Select(n => $"<a href=\"{n}\">{n}</a> 2026-03-14 09:26 4.9K\n")));
        }
    }

    private static IsoImageSource Image(string id, string version, params string[] languages) => new()
    {
        Id = id, Family = WindowsFamily.Windows11, Version = version, Edition = "Entreprise", EditionFamily = DownloadEditionFamily.Enterprise,
        Architecture = id.EndsWith("arm64", StringComparison.Ordinal) ? "arm64" : "x64", Build = version == "25H2" ? "26200.1" : null,
        Images = [.. languages.Select(l => new IsoFileSource { Language = l, Address = Server + id + "-" + l.ToLowerInvariant() + ".iso" })],
    };

    /// <summary>Index des versions anciennes, qui mène à un catalogue de Windows 10 1809.</summary>
    private void ServeOlder()
    {
        const string Catalog = "https://download.microsoft.com/download/1809/products.xml";
        _sources.Index = Server + "versions.php";
        _sources.Releases = [new WindowsReleaseDate(WindowsFamily.Windows10, "1809", new DateOnly(2018, 11, 13))];
        _files.Add(_sources.Index, $"<productsDb><versions><version number=\"10\"><releases><release><date>20181130</date><cabLink>{Catalog}</cabLink></release></releases></version></versions></productsDb>");
        _files.Add(Catalog, """
            <MCT><Catalogs><Catalog version="2.0"><PublishedMedia id="" release=""><Files><File id="">
              <FileName>17763.107.101029-1455.rs5_release_svc_refresh_CLIENTCONSUMER_RET_x64FRE_fr-fr.esd</FileName><LanguageCode>fr-fr</LanguageCode><Language>x</Language>
              <Edition>Core</Edition><Architecture>x64</Architecture><Size>3400000000</Size><Sha1>aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa</Sha1>
              <FilePath>http://dl.delivery.mp.microsoft.com/filestreamingservice/files/x/17763.107.101029-1455.rs5_release_svc_refresh_CLIENTCONSUMER_RET_x64FRE_fr-fr.esd</FilePath><Key />
              <Architecture_Loc>x</Architecture_Loc><Edition_Loc>x</Edition_Loc><IsRetailOnly>False</IsRetailOnly>
            </File></Files></PublishedMedia></Catalog></Catalogs></MCT>
            """);
    }

    /// <summary>Serveur de fichiers en mémoire, avec reprise.</summary>
    private sealed class FakeFiles : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _content = [];

        public List<HttpRequestMessage> Requests { get; } = [];

        /// <summary>Coupe la première réponse après ces octets.</summary>
        public int? CutAfter { get; set; }

        /// <summary>Coupe toute réponse complète, et pas seulement la première.</summary>
        public bool KeepsCutting { get; set; }

        public string? Version { get; set; } = "\"v1\"";

        public string Add(string address, int size)
        {
            var bytes = new byte[size];
            new Random(size).NextBytes(bytes);
            _content[address] = bytes;
            return Convert.ToHexStringLower(SHA256.HashData(bytes));
        }

        public void Add(string address, string text) => _content[address] = System.Text.Encoding.UTF8.GetBytes(text);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (!_content.TryGetValue(request.RequestUri!.AbsoluteUri, out var bytes))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            var from = (int)(request.Headers.Range?.Ranges.First().From ?? 0);
            var body = bytes[from..];
            HttpContent content = CutAfter is { } cut && from == 0 ? new CutContent(body, cut) : new ByteArrayContent(body);
            CutAfter = KeepsCutting ? CutAfter : null;
            content.Headers.ContentLength = body.Length;
            var response = new HttpResponseMessage(request.Headers.Range is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent) { Content = content };
            response.Headers.ETag = Version is null ? null : new EntityTagHeaderValue(Version);
            response.Headers.AcceptRanges.Add("bytes");
            if (request.Headers.Range is not null)
            {
                content.Headers.ContentRange = new ContentRangeHeaderValue(from, bytes.Length - 1, bytes.Length);
            }

            return Task.FromResult(response);
        }
    }

    private sealed class CutContent(byte[] body, int length) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new NotSupportedException();

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new MemoryStream(body, 0, length));

        protected override bool TryComputeLength(out long size)
        {
            size = body.Length;
            return true;
        }
    }
}
