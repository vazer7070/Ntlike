using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.PostSetup;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Tests.Execution;

namespace Ntlike.Core.Tests.PostSetup.Embedding;

public sealed class SoftwareDownloaderTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ntlike-embed-");

    private string Target => Path.Combine(_root.FullName, "logiciel");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task Url_IsDownloadedCheckedAndKeptWhenPinned()
    {
        var content = Encoding.ASCII.GetBytes("installateur");
        var server = new Responder(content);
        var download = Url() with { Sha256 = Convert.ToHexString(SHA256.HashData(content)) };
        var lines = new List<string>();

        await Downloader(server).DownloadAsync(download, "1", lines.Add);
        await Downloader(server).DownloadAsync(download, "2", lines.Add);

        Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(Target, "agent.msi")));
        Assert.Equal(1, server.Requests);
        Assert.Contains(lines, l => l.EndsWith("(vérifiée)", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("jeton", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Url_WithoutHashIsFetchedOncePerBuild()
    {
        var server = new Responder([1, 2, 3]);

        await Downloader(server).DownloadAsync(Url(), "1");
        await Downloader(server).DownloadAsync(Url(), "1");
        Assert.Equal(1, server.Requests);

        await Downloader(server).DownloadAsync(Url(), "2");
        Assert.Equal(2, server.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Url_FailedOrEmptyRefreshKeepsPreviousFileWithoutMarkingItReady(HttpStatusCode status)
    {
        var path = Path.Combine(Target, "agent.msi");
        await Downloader(new Responder([1, 2])).DownloadAsync(Url(), "1");

        await Assert.ThrowsAsync<SoftwareDownloadException>(() => Downloader(new Responder([]) { Status = status }).DownloadAsync(Url(), "2"));

        Assert.False(SoftwareDownloader.IsComplete(Url(), Target));
        Assert.Equal(new byte[] { 1, 2 }, await File.ReadAllBytesAsync(path));
        await Downloader(new Responder([3])).DownloadAsync(Url(), "2");
        Assert.Equal(new byte[] { 3 }, await File.ReadAllBytesAsync(path));
        Assert.True(SoftwareDownloader.IsComplete(Url(), Target));
    }

    [Fact]
    public async Task Url_EmptyCachedInstallerIsFetchedAgainWithinTheSameBuild()
    {
        var server = new Responder([1, 2]);
        var downloader = Downloader(server);
        await downloader.DownloadAsync(Url(), "1");
        File.WriteAllBytes(Path.Combine(Target, "agent.msi"), []);

        Assert.False(SoftwareDownloader.IsComplete(Url(), Target));
        await downloader.DownloadAsync(Url(), "1");

        Assert.Equal(2, server.Requests);
        Assert.True(SoftwareDownloader.IsComplete(Url(), Target));
    }

    [Fact]
    public async Task Url_WrongHashOrRefusal_FailsWithOneSentence()
    {
        var wrong = await Assert.ThrowsAsync<SoftwareDownloadException>(() => Downloader(new Responder([1])).DownloadAsync(Url() with { Sha256 = new string('0', 64) }, "1"));
        var missing = await Assert.ThrowsAsync<SoftwareDownloadException>(() => Downloader(new Responder([1]) { Status = HttpStatusCode.NotFound }).DownloadAsync(Url(), "1"));

        Assert.All([wrong, missing], e =>
        {
            Assert.StartsWith("« Agent » : ", e.Message, StringComparison.Ordinal);
            Assert.InRange(e.Message.Length, 20, 200);
        });
        Assert.False(File.Exists(SoftwareDownloader.MarkerPath(Target)));
    }

    [Fact]
    public async Task Winget_DescribesInstallersWithDependenciesFirst()
    {
        var runner = Winget(directory =>
        {
            Write(Path.Combine(directory, "Contoso App_2.1_Machine_X64_nullsoft_fr-FR.exe"), "app");
            Write(Path.Combine(directory, "Contoso App_2.1_Machine_X64_nullsoft_fr-FR.yaml"), """
                PackageIdentifier: Contoso.App
                PackageVersion: "2.1"
                InstallerType: nullsoft
                InstallerSwitches:
                  Custom: /AllUsers
                ExpectedReturnCodes:
                - InstallerReturnCode: 77
                  ReturnResponse: rebootRequiredToFinish
                - InstallerReturnCode: 5
                  ReturnResponse: packageInUse
                InstallerSuccessCodes:
                - 12
                Installers:
                - Architecture: x64
                  InstallerSha256: ABC
                  ProductCode: 'Contoso App'
                ManifestType: merged
                """);
            Write(Path.Combine(directory, "Dependencies", "VCRedist.exe"), "vc");
            Write(Path.Combine(directory, "Dependencies", "VCRedist.yaml"), """
                PackageIdentifier: Microsoft.VCRedist.2015+.x64
                PackageVersion: 14.40
                Installers:
                - Architecture: x64
                  InstallerType: burn
                """);
        });
        var lines = new List<string>();

        await new SoftwareDownloader(new FileDownloader(new HttpClient()), runner).DownloadAsync(Package(), "1", lines.Add);

        Assert.Equal(
            $"winget.exe download --id Contoso.App --exact --source winget --download-directory \"{Target}\" --architecture x64 --scope machine --accept-package-agreements --accept-source-agreements --disable-interactivity",
            Assert.Single(runner.CommandLines));
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Target, PostSetupPaths.EmbeddedPackageFileName)));
        Assert.Equal("Contoso.App", json.RootElement.GetProperty("id").GetString());
        Assert.Equal("2.1", json.RootElement.GetProperty("version").GetString());
        var installers = json.RootElement.GetProperty("installers").EnumerateArray().ToList();
        Assert.Equal([@"Dependencies\VCRedist.exe", "Contoso App_2.1_Machine_X64_nullsoft_fr-FR.exe"], installers.Select(i => i.GetProperty("file").GetString()));
        Assert.Equal([false, true], installers.Select(i => i.GetProperty("main").GetBoolean()));
        Assert.Equal(["/quiet /norestart", "/S /AllUsers"], installers.Select(i => i.GetProperty("arguments").GetString()));
        Assert.Equal([12], installers[1].GetProperty("successExitCodes").EnumerateArray().Select(c => c.GetInt32()));
        Assert.Equal([77], installers[1].GetProperty("rebootExitCodes").EnumerateArray().Select(c => c.GetInt32()));
        Assert.Equal(Convert.ToHexString(SHA256.HashData("app"u8)), installers[1].GetProperty("sha256").GetString(), ignoreCase: true);
        Assert.Contains(lines, l => l.StartsWith("Dépendance : ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("app.msi", null)]
    [InlineData("Dependencies/runtime.exe", null)]
    [InlineData("Dependencies/runtime.exe", "")]
    [InlineData("ntlike-package.json", "{")]
    [InlineData("ntlike-package.json", "{\"id\":\"Contoso.App\",\"installers\":[null]}")]
    [InlineData("ntlike-package.json", "{\"id\":\"Contoso.App\",\"installers\":[{\"file\":\"app.msi\"}]}")]
    [InlineData("ntlike-package.json", "{\"id\":\"Other.App\",\"installers\":[{\"file\":\"app.msi\",\"main\":true}]}")]
    public async Task Winget_IncompletePinnedCacheIsRebuiltOnce(string relative, string? replacement)
    {
        var runner = Winget(directory =>
        {
            Write(Path.Combine(directory, "app.msi"), "app");
            Write(Path.Combine(directory, "app.yaml"), "PackageIdentifier: Contoso.App\nPackageVersion: 1\nInstallerType: msi\n");
            Write(Path.Combine(directory, "Dependencies", "runtime.exe"), "runtime");
            Write(Path.Combine(directory, "Dependencies", "runtime.yaml"), "PackageIdentifier: Contoso.Runtime\nInstallerType: burn\n");
        });
        var downloader = new SoftwareDownloader(new FileDownloader(new HttpClient()), runner);
        var package = Package() with { Version = "1" };
        await downloader.DownloadAsync(package, "1");
        var path = Path.Combine(Target, relative);
        if (replacement is null)
        {
            File.Delete(path);
        }
        else
        {
            File.WriteAllText(path, replacement);
        }

        Assert.False(SoftwareDownloader.IsComplete(package, Target));
        await downloader.DownloadAsync(package, "2");
        Assert.True(SoftwareDownloader.IsComplete(package, Target));
        await downloader.DownloadAsync(package, "3");

        Assert.Equal(2, runner.CommandLines.Count);
    }

    [Theory]
    [InlineData("app.msi")]
    [InlineData("Dependencies/runtime.exe")]
    public async Task Winget_DamagedPinnedCacheIsRebuiltAtTheBuildOnly(string relative)
    {
        var runner = Winget(directory =>
        {
            Write(Path.Combine(directory, "app.msi"), "app");
            Write(Path.Combine(directory, "app.yaml"), "PackageIdentifier: Contoso.App\nPackageVersion: 1\nInstallerType: msi\n");
            Write(Path.Combine(directory, "Dependencies", "runtime.exe"), "runtime");
            Write(Path.Combine(directory, "Dependencies", "runtime.yaml"), "PackageIdentifier: Contoso.Runtime\nInstallerType: burn\n");
        });
        var downloader = new SoftwareDownloader(new FileDownloader(new HttpClient()), runner);
        var package = Package() with { Version = "1" };
        await downloader.DownloadAsync(package, "1");
        var path = Path.Combine(Target, relative);
        var original = File.ReadAllText(path);
        File.WriteAllText(path, "abîmé");

        Assert.True(SoftwareDownloader.IsComplete(package, Target));
        await downloader.DownloadAsync(package, "2");
        Assert.Equal(original, File.ReadAllText(path));
        await downloader.DownloadAsync(package, "3");

        Assert.Equal(2, runner.CommandLines.Count);
    }

    [Fact]
    public async Task Winget_EmptyInstallerDoesNotMarkPackageReady()
    {
        var runner = Winget(directory =>
        {
            Write(Path.Combine(directory, "app.msi"), "");
            Write(Path.Combine(directory, "app.yaml"), "PackageIdentifier: Contoso.App\nInstallerType: msi\n");
        });

        await Assert.ThrowsAsync<SoftwareDownloadException>(() => new SoftwareDownloader(new FileDownloader(new HttpClient()), runner).DownloadAsync(Package(), "1"));
        Assert.False(File.Exists(SoftwareDownloader.MarkerPath(Target)));
    }

    [Theory]
    [InlineData("msi", "/quiet ALLUSERS=1 NAME=\\\"a b\\\"", "Msi")]
    [InlineData("msix", "", "Msix")]
    [InlineData("inno", "/custom", "Exe")]
    public async Task Winget_InstallerTypeGivesTheKindAndArguments(string type, string silent, string kind)
    {
        var extension = type == "inno" ? ".exe" : "." + type;
        var runner = Winget(directory =>
        {
            Write(Path.Combine(directory, "app" + extension), "x");
            Write(Path.Combine(directory, "app.yaml"), $"PackageIdentifier: Contoso.App\nPackageVersion: 1\nInstallerType: {type}\n" + (silent.Length > 0 ? $"InstallerSwitches:\n  Silent: \"{silent}\"\n" : string.Empty));
        });

        await new SoftwareDownloader(new FileDownloader(new HttpClient()), runner).DownloadAsync(Package() with { CustomArguments = "/plus" }, "1");

        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Target, PostSetupPaths.EmbeddedPackageFileName)));
        var installer = json.RootElement.GetProperty("installers")[0];
        Assert.Equal(kind, installer.GetProperty("kind").GetString());
        Assert.Equal(type switch { "msi" => "ALLUSERS=1 NAME=\"a b\" /plus", "msix" => "/plus", _ => "/custom /plus" }, installer.GetProperty("arguments").GetString());
    }

    [Fact]
    public async Task Winget_NestedInstallerIsExtracted()
    {
        var runner = Winget(directory =>
        {
            Directory.CreateDirectory(directory);
            using (var zip = ZipFile.Open(Path.Combine(directory, "app.zip"), ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(zip.CreateEntry("dossier/setup.msi").Open());
                writer.Write("msi");
            }

            Write(Path.Combine(directory, "app.yaml"), "PackageIdentifier: Contoso.App\nPackageVersion: 1\nInstallerType: zip\nNestedInstallerType: msi\nNestedInstallerFiles:\n- RelativeFilePath: dossier\\setup.msi\n");
        });

        await new SoftwareDownloader(new FileDownloader(new HttpClient()), runner).DownloadAsync(Package(), "1");

        Assert.True(File.Exists(Path.Combine(Target, "app", "dossier", "setup.msi")));
        Assert.True(SoftwareDownloader.IsComplete(Package(), Target));
        Assert.False(File.Exists(Path.Combine(Target, "app.zip")));
        Assert.Contains(@"app\\dossier\\setup.msi", await File.ReadAllTextAsync(Path.Combine(Target, PostSetupPaths.EmbeddedPackageFileName)));
    }

    [Theory]
    [InlineData("zip", "portable", "programme portable")]
    [InlineData("msstore", null, "type d'installateur « msstore »")]
    public async Task Winget_UnsupportedInstallers_FailClearly(string type, string? nested, string expected)
    {
        var runner = Winget(directory =>
        {
            Write(Path.Combine(directory, "app.zip"), "x");
            Write(Path.Combine(directory, "app.yaml"), $"PackageIdentifier: Contoso.App\nInstallerType: {type}\n" + (nested is null ? string.Empty : $"NestedInstallerType: {nested}\nNestedInstallerFiles:\n- RelativeFilePath: x.exe\n"));
        });

        var error = await Assert.ThrowsAsync<SoftwareDownloadException>(() => new SoftwareDownloader(new FileDownloader(new HttpClient()), runner).DownloadAsync(Package(), "1"));

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public async Task Winget_TriesOtherArchitecturesThenNoScope()
    {
        var runner = new FakeProcessRunner { Default = _ => FakeProcessRunner.Exit(-1978335216) };

        var error = await Assert.ThrowsAsync<SoftwareDownloadException>(() => new SoftwareDownloader(new FileDownloader(new HttpClient()), runner).DownloadAsync(Package(), "1"));

        Assert.Equal("« App » : aucun installateur pour cette architecture.", error.Message);
        Assert.Equal(["x64 --scope", "x86 --scope", "x64 --accept", "x86 --accept"], runner.CommandLines.Select(c => string.Join(' ', c.Split("--architecture ")[1].Split(' ').Take(2)).Replace("-package-agreements", string.Empty, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Winget_AbsentOrFailing_IsOneSentence()
    {
        var absent = new FakeProcessRunner().OnAsync(_ => true, (_, _, _) => throw new System.ComponentModel.Win32Exception(2));
        var failing = new FakeProcessRunner { Default = _ => FakeProcessRunner.Exit(-1978335212) };

        var first = await Assert.ThrowsAsync<SoftwareDownloadException>(() => new SoftwareDownloader(new FileDownloader(new HttpClient()), absent).DownloadAsync(Package(), "1"));
        var second = await Assert.ThrowsAsync<SoftwareDownloadException>(() => new SoftwareDownloader(new FileDownloader(new HttpClient()), failing).DownloadAsync(Package(), "1"));

        Assert.Equal("« App » : winget est absent de cet ordinateur.", first.Message);
        Assert.Equal("« App » : paquet Contoso.App introuvable.", second.Message);
    }

    [Theory]
    [InlineData("--override \"/S /D=C:\\App\" --force", "/S /D=C:\\App", null, "--force")]
    [InlineData("--custom=/x", null, "/x", null)]
    [InlineData(null, null, null, null)]
    public void WingetArguments_KeepWhatTheInstallerReceives(string? text, string? replaced, string? custom, string? ignored) =>
        Assert.Equal(new WingetArguments(replaced, custom, ignored), WingetArguments.Parse(text));

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content.ReplaceLineEndings("\r\n"));
    }

    private static SoftwareDownloader Downloader(Responder server) => new(new FileDownloader(new HttpClient(server)), new FakeProcessRunner());

    private FakeProcessRunner Winget(Action<string> produce) => new FakeProcessRunner().OnAsync(
        r => r.FileName == "winget.exe",
        (_, _, _) =>
        {
            produce(Target);
            return Task.FromResult(FakeProcessRunner.Ok());
        });

    private SoftwareDownload Url() => new()
    {
        Index = 0, Name = "Agent", Directory = Target, Url = "https://download.example.org/agent.msi?jeton=1", DisplayUrl = "https://download.example.org/agent.msi", FileName = "agent.msi",
    };

    private SoftwareDownload Package() => new() { Index = 0, Name = "App", Directory = Target, PackageId = "Contoso.App", Architecture = ImageArchitecture.Amd64 };

    /// <summary>Serveur https simulé : même contenu à chaque demande.</summary>
    private sealed class Responder(byte[] content) : HttpMessageHandler
    {
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new ByteArrayContent(content), RequestMessage = request });
        }
    }
}
