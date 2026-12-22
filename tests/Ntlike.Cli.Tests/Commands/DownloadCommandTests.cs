using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Download;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Downloads;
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

    public DownloadCommandTests()
    {
        var french = _files.Add(Server + "fr.iso", 3_000_000);
        var english = _files.Add(Server + "en.iso", 1000);
        var sources = new DownloadSources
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
            Sources = sources,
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
        var filtered = _host.Run("download", "list", "w11", "--language", "fr-fr", "--arch", "amd64", "--edition", "enterprise", "--release", "25h2");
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

    [Fact]
    public void Url_ChecksTheFingerprint()
    {
        var hash = _files.Add(Server + "perso.iso", 5000);

        var good = _host.Run("download", "url", Server + "perso.iso", "--sha256", hash, "-o", _directory.File("a"));
        var bad = _host.Run("download", "url", Server + "perso.iso", "--sha256", new string('0', 64), "-o", _directory.File("b"));
        var absent = _host.Run("download", "url", Server + "absent.iso", "--sha256", hash, "-o", _directory.File("c"));

        Assert.Equal(ExitCodes.Success, good.ExitCode);
        Assert.Equal(_directory.File(Path.Combine("a", "perso.iso")), good.Output.Trim().Split('\n')[^1].Trim());
        Assert.Equal(ExitCodes.ExecutionFailed, bad.ExitCode);
        Assert.False(File.Exists(_directory.File(Path.Combine("b", "perso.iso"))));
        Assert.Equal(ExitCodes.RemoteServiceFailed, absent.ExitCode);
    }

    [Fact]
    public void Page_ShowsTheOfficialAddress()
    {
        Assert.Equal("https://pages.exemple.local/10", _host.Run("download", "page", "windows10").Output.Trim());
        Assert.Equal("https://pages.exemple.local/2012", _host.Run("download", "page", "server-2012-en-us").Output.Trim());
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("download", "page", "inconnue").ExitCode);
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

    /// <summary>Serveur de fichiers en mémoire, avec reprise.</summary>
    private sealed class FakeFiles : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _content = [];

        public List<HttpRequestMessage> Requests { get; } = [];

        /// <summary>Coupe la première réponse après ces octets.</summary>
        public int? CutAfter { get; set; }

        public string Add(string address, int size)
        {
            var bytes = new byte[size];
            new Random(size).NextBytes(bytes);
            _content[address] = bytes;
            return Convert.ToHexStringLower(SHA256.HashData(bytes));
        }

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
            CutAfter = null;
            content.Headers.ContentLength = body.Length;
            var response = new HttpResponseMessage(request.Headers.Range is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent) { Content = content };
            response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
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
