using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;
using static Ntlike.Core.Tests.Downloads.Linux.LinuxSamples;

namespace Ntlike.Core.Tests.Downloads.Linux;

/// <summary>Catalogue livré, sites servis par un serveur local.</summary>
public sealed class LinuxDownloadServiceTests : IAsyncLifetime
{
    private const string Releases = "https://releases.ubuntu.com/";
    private const string Images = "https://cdimage.ubuntu.com/ubuntu/releases/";
    private const string Old = "https://old-releases.ubuntu.com/releases/";
    private const string Cloud = "https://cloud-images.ubuntu.com/releases/";

    private readonly DownloadSandbox _sandbox = new();
    private readonly TestHttpServer _server = new();
    private readonly ManualTime _time = new();
    private readonly HttpClient _http;

    public LinuxDownloadServiceTests() => _http = _server.CreateMirror(followRedirects: true);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _server.DisposeAsync();
        _sandbox.Dispose();
    }

    [Fact]
    public async Task Ubuntu_versions_come_from_every_site()
    {
        ServeUbuntu();
        var list = await Service().GetVersionsAsync("ubuntu");

        Assert.Equal("26.04 LTS", list.Default!.Name);
        Assert.Equal("4.10", list.Versions[^1].Version);
        Assert.Equal(list.Versions.Count, list.Versions.Select(v => v.Version).Distinct().Count());
        Assert.DoesNotContain(list.Versions, v => v.Version == "27.04");
        var noble = list.Versions.Single(v => v.Version == "24.04");
        Assert.Equal(("noble", true), (noble.Codename, noble.IsLongTerm));
        Assert.True(list.Versions[^1].IsEnded(new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public async Task Files_of_a_version_merge_the_sites_with_their_checksums()
    {
        ServeUbuntu();
        var list = await Service().GetFilesAsync("ubuntu", "24.04");

        Assert.Equal("ubuntu-24.04.5.1-desktop-amd64.iso", list.Default!.FileName);
        Assert.Equal(("Bureau", "amd64", "ubuntu/24.04/ubuntu-24.04.5.1-desktop-amd64.iso"), (list.Default.Edition, list.Default.Architecture, list.Default.Id));
        Assert.Equal("4da4a0c9035da8e68a59a838674f403f0a54472c78a83b4fb7f78d03588f85a7", list.Default.Checksum);
        Assert.Equal("Ubuntu 24.04 LTS", list.Default.Name);
        Assert.Contains(list.Files, f => f is { Edition: "Serveur", Architecture: "arm64" });
        Assert.Contains(list.Files, f => f is { Edition: "WSL", FileName: "ubuntu-24.04.5-wsl-amd64.wsl" });
        Assert.Contains(list.Files, f => f is { Edition: "Cloud", Architecture: "amd64" } && f.FileName.EndsWith(".img", StringComparison.Ordinal));
        Assert.Equal(list.Files.Count, list.Files.Select(f => f.Id).Distinct().Count());
        Assert.All(list.Files, f => Assert.StartsWith("https://", f.Address, StringComparison.Ordinal));
        Assert.EndsWith("-amd64.img", list.Files.First(f => f.Edition == "Cloud").FileName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task File_cited_but_absent_of_the_list_is_not_proposed()
    {
        _server.Serve("https://cdimage.ubuntu.com/kubuntu/releases/", Apache(("noble/", "-")));
        _server.Serve("https://cdimage.ubuntu.com/kubuntu/releases/noble/release/", "<a href='kubuntu-24.04.4-desktop-amd64.iso'>PC</a>" + Apache(("kubuntu-24.04.5-desktop-amd64.iso", "4.1G")));
        var files = (await Service().GetFilesAsync("kubuntu", "24.04")).Files;
        Assert.Equal("kubuntu-24.04.5-desktop-amd64.iso", Assert.Single(files).FileName);
    }

    [Fact]
    public async Task Daily_images_come_last_and_open_the_version_in_development()
    {
        const string Daily = "https://cdimage.ubuntu.com/ubuntu/";
        ServeUbuntu();
        _server.Serve(Daily, Apache(("noble/", "-"), ("releases/", "-"), ("tenacious/", "-")));
        _server.Serve(Daily + "noble/daily-live/current/", Apache(("noble-desktop-amd64.iso", "6.1G")));
        _server.Serve(Daily + "tenacious/daily-live/current/", Apache(("tenacious-desktop-amd64.iso", "6.3G")));
        var service = Service();

        var versions = await service.GetVersionsAsync("ubuntu");
        Assert.Equal(("27.04", "27.04 (en développement)", true), (versions.Versions[0].Version, versions.Versions[0].Name, versions.Versions[0].IsInDevelopment));
        Assert.Equal("26.04", versions.Default!.Version);

        var noble = await service.GetFilesAsync("ubuntu", "24.04");
        Assert.Equal("ubuntu-24.04.5.1-desktop-amd64.iso", noble.Default!.FileName);
        Assert.Equal("Quotidienne", noble.Files.Single(f => f.FileName == "noble-desktop-amd64.iso").Edition);
        Assert.Equal("tenacious-desktop-amd64.iso", (await service.FindAsync("ubuntu/tenacious"))!.FileName);
    }

    [Fact]
    public async Task First_ubuntu_is_checked_with_md5()
    {
        ServeUbuntu();
        var file = (await Service().FindAsync("ubuntu/warty/warty-release-install-amd64.iso"))!;
        Assert.Equal("7159290f68dff2a93f1a07d2c2b6ce35", file.Checksum);
        Assert.Equal("4.10", file.Version);
    }

    [Fact]
    public async Task Identifier_can_stop_at_the_system_or_the_version()
    {
        ServeUbuntu();
        var service = Service();
        Assert.Equal("ubuntu-24.04.5.1-desktop-amd64.iso", (await service.FindAsync("Ubuntu/24.04 LTS"))!.FileName);
        Assert.Null(await service.FindAsync("ubuntu/99.04"));
        Assert.Null(await service.FindAsync("ubuntu/24.04/absent.iso"));
        Assert.Equal("ubuntu-24.04.5-live-server-amd64.iso", (await service.FindAsync("ubuntu/24.04/serveur"))!.FileName);
        Assert.Equal("ubuntu-24.04.5-netboot-s390x.tar.gz", (await service.FindAsync("ubuntu/noble/netboot-s390x"))!.FileName);
        Assert.Null(await service.FindAsync("beos"));
        Assert.Null(await service.FindAsync("rhel"));
    }

    [Fact]
    public async Task Silent_site_is_named_and_does_not_hide_the_others()
    {
        ServeUbuntu();
        _server.Files[TestHttpServer.PathOf(Old)] = new ServedFile { Content = [] };
        _server.Files[TestHttpServer.PathOf(Old)].Failures.Enqueue(503);
        _server.Files[TestHttpServer.PathOf(Old)].Failures.Enqueue(503);
        var list = await Service().GetVersionsAsync("ubuntu");

        Assert.StartsWith("old-releases.ubuntu.com : ", Assert.Single(list.Errors), StringComparison.Ordinal);
        Assert.Contains(list.Versions, v => v.Version == "24.04");
        Assert.DoesNotContain(list.Versions, v => v.Version == "4.10");
    }

    [Fact]
    public async Task Pages_are_kept_a_day_then_reused_when_the_site_is_silent()
    {
        ServeUbuntu();
        await Service().GetVersionsAsync("ubuntu");
        await Service().GetVersionsAsync("ubuntu");
        Assert.Equal(1, _server.Hits(Releases));

        await Service().GetVersionsAsync("ubuntu", refresh: true);
        Assert.Equal(2, _server.Hits(Releases));

        _time.Advance(TimeSpan.FromDays(2));
        foreach (var file in _server.Files.Values)
        {
            Enumerable.Range(0, 4).ToList().ForEach(_ => file.Failures.Enqueue(500));
        }

        var stale = await Service().GetVersionsAsync("ubuntu");
        Assert.Contains(stale.Versions, v => v.Version == "24.04");
        Assert.NotEmpty(stale.Errors);
        Assert.Equal(new DateOnly(2026, 12, 1), DateOnly.FromDateTime(stale.Date!.Value.UtcDateTime));
    }

    [Fact]
    public async Task Resolve_completes_the_size_and_the_checksum()
    {
        const string Address = "https://download.example.org/x.iso";
        _server.Files[TestHttpServer.PathOf(Address)] = new ServedFile { Content = new byte[1234] };
        _server.Serve(Address + ".sha256", $"{A}  x.iso\n");
        var resolved = await Service().ResolveAsync(File(Address) with { ChecksumAddress = Address + ".sha256" });
        Assert.Equal((1234L, A), (resolved.Size, resolved.Checksum));

        // Une empreinte servie par un autre site que celui de l'éditeur ne compte pas.
        _server.Redirect("https://download.example.org/y.sha256", "https://mirror.example.net/y.sha256");
        _server.Serve("https://mirror.example.net/y.sha256", A);
        Assert.Null((await Service().ResolveAsync(File(Address) with { ChecksumAddress = "https://download.example.org/y.sha256" })).Checksum);

        var gone = await Assert.ThrowsAsync<DownloadException>(() => Service().ResolveAsync(File("https://download.example.org/absent.iso")));
        Assert.Equal("Fichier retiré par l'éditeur.", gone.Message);
    }

    [Fact]
    public async Task Unreadable_checksum_stops_the_download()
    {
        var sums = new ServedFile { Content = [] };
        sums.Failures.Enqueue(500);
        sums.Failures.Enqueue(500);
        _server.Files["/download.example.org/x.sha256"] = sums;
        var error = await Assert.ThrowsAsync<DownloadException>(() =>
            Service().ResolveAsync(File("https://download.example.org/x.iso") with { ChecksumAddress = "https://download.example.org/x.sha256" }));
        Assert.Equal("Empreinte illisible chez l'éditeur : réessayez.", error.Message);
    }

    /// <remarks>Exemple : dossiers de Debian, dont les adresses n'ont pas été lues ici.</remarks>
    [Fact]
    public async Task Debian_sample_merges_current_live_and_cloud()
    {
        const string Current = "https://cdimage.debian.org/debian-cd/";
        const string Archive = "https://cdimage.debian.org/cdimage/archive/";
        _server.Serve(Current, Apache(("13.3.0/", "-"), ("13.3.0-live/", "-"), ("current/", "-")));
        _server.Serve(Archive, Apache(("12.9.0/", "-"), ("4.0_r9/", "-")));
        _server.Serve(Current + "13.3.0/", Apache(("amd64/", "-"), ("source/", "-")));
        _server.Serve(Current + "13.3.0/amd64/", Apache(("iso-cd/", "-"), ("jigdo-cd/", "-")));
        _server.Serve(Current + "13.3.0/amd64/iso-cd/", Apache(("SHA256SUMS", "1K"), ("debian-13.3.0-amd64-netinst.iso", "754M"), ("debian-edu-13.3.0-amd64-netinst.iso", "754M")));
        _server.Serve(Current + "13.3.0/amd64/iso-cd/SHA256SUMS", $"{A}  debian-13.3.0-amd64-netinst.iso\n");
        _server.Serve(Current + "13.3.0-live/", Apache(("amd64/", "-")));
        _server.Serve(Current + "13.3.0-live/amd64/", Apache(("iso-hybrid/", "-")));
        _server.Serve(Current + "13.3.0-live/amd64/iso-hybrid/", Apache(("debian-live-13.3.0-amd64-gnome.iso", "3.4G")));
        _server.Serve("https://cloud.debian.org/images/cloud/trixie/latest/", Apache(("debian-13-generic-amd64.qcow2", "340M"), ("SHA512SUMS", "4K")));
        _server.Serve("https://cloud.debian.org/images/cloud/trixie/latest/SHA512SUMS", $"{C512}  debian-13-generic-amd64.qcow2\n");

        var service = Service();
        var versions = await service.GetVersionsAsync("debian");
        Assert.Equal("13.3.0", versions.Versions.First(v => char.IsAsciiDigit(v.Version[0])).Version);
        Assert.Contains(versions.Versions, v => v.Version == "4.0_r9");

        var files = await service.GetFilesAsync("debian", "13.3.0");
        Assert.Equal(("debian-13.3.0-amd64-netinst.iso", A), (files.Default!.FileName, files.Default.Checksum));
        Assert.Contains(files.Files, f => f.FileName == "debian-live-13.3.0-amd64-gnome.iso" && !f.HasChecksum);
        Assert.Contains(files.Files, f => f.FileName == "debian-13-generic-amd64.qcow2" && f.Checksum == C512);
        Assert.Equal(0, _server.Hits(Current + "13.3.0/source/"));
    }

    /// <remarks>Exemple : dossiers d'AlmaLinux et de Rocky Linux.</remarks>
    [Theory]
    [InlineData("almalinux", "https://repo.almalinux.org/almalinux/", "AlmaLinux-10.1-x86_64-dvd.iso")]
    [InlineData("rocky", "https://dl.rockylinux.org/pub/rocky/", "Rocky-10.1-x86_64-dvd1.iso")]
    public async Task Rebuilds_of_red_hat_sample(string system, string index, string name)
    {
        _server.Serve(index, Nginx(("10/", "-"), ("10.1/", "-"), ("9.7/", "-")));
        _server.Serve(index + "10.1/isos/", Nginx(("x86_64/", "-")));
        _server.Serve(index + "10.1/isos/x86_64/", Nginx((name, "9000000000"), ("CHECKSUM", "400")));
        _server.Serve(index + "10.1/isos/x86_64/CHECKSUM", Bsd(name, 9_000_000_000, B));
        var service = Service();
        Assert.Equal(["10.1", "9.7"], (await service.GetVersionsAsync(system)).Versions.Select(v => v.Version));
        var file = (await service.GetFilesAsync(system, "10.1")).Default!;
        Assert.Equal((name, "amd64", 9_000_000_000L, B), (file.FileName, file.Architecture, file.Size, file.Checksum));
    }

    [Fact]
    public async Task Lists_of_publishers_are_read_by_the_service()
    {
        _server.Serve("https://fedoraproject.org/releases.json", LinuxSamples.Fedora);
        _server.Serve("https://archlinux.org/releng/releases/json/", LinuxSamples.Arch);
        _server.Serve("https://dl-cdn.alpinelinux.org/alpine/", Nginx(("v3.23/", "-"), ("edge/", "-")));
        _server.Serve("https://dl-cdn.alpinelinux.org/alpine/v3.23/releases/", Nginx(("x86_64/", "-")));
        _server.Serve("https://dl-cdn.alpinelinux.org/alpine/v3.23/releases/x86_64/", Nginx(("alpine-standard-3.23.2-x86_64.iso", "365953024"), ("latest-releases.yaml", "900")));
        _server.Serve("https://dl-cdn.alpinelinux.org/alpine/v3.23/releases/x86_64/latest-releases.yaml", LinuxSamples.Alpine);
        var service = Service();

        Assert.Equal(["44", "43"], (await service.GetVersionsAsync("fedora")).Versions.Select(v => v.Version));
        Assert.Equal(("Workstation", A), (await service.FindAsync("fedora/44")) is { } fedora ? (fedora.Edition, fedora.Checksum) : default);
        Assert.Equal("archlinux-2026.12.01-x86_64.iso", (await service.FindAsync("arch"))!.FileName);
        Assert.Equal(A, (await service.FindAsync("alpine"))!.Checksum);
    }

    [Fact]
    public async Task Known_files_replace_a_list_that_cannot_be_read()
    {
        var service = Service();
        var versions = await service.GetVersionsAsync("opensuse-leap");
        Assert.Contains(versions.Versions, v => v.Version == "15.6");
        var file = (await service.GetFilesAsync("opensuse-leap", "15.6")).Default!;
        Assert.StartsWith("https://download.opensuse.org/distribution/leap/15.6/iso/", file.Address, StringComparison.Ordinal);
        Assert.True(file.HasChecksum);
        Assert.Contains((await service.GetVersionsAsync("oraclelinux")).Versions, v => v.Version == "9.6");
    }

    [Fact]
    public async Task Unknown_system_is_refused() => await Assert.ThrowsAsync<ArgumentException>(() => Service().GetVersionsAsync("beos"));

    private static LinuxDownload File(string address) => new()
    {
        System = "x", SystemName = "X", Version = "1", VersionName = "1", Edition = "Bureau", FileName = "x.iso", Address = address,
    };

    private LinuxDownloadService Service() => new(_http, _sandbox.At("cache"), null, _time, TimeSpan.Zero);

    private void ServeUbuntu()
    {
        _server.Serve(Releases, Real("releases.html"));
        _server.Serve(Releases + "noble/", Real("releases-noble.html"));
        _server.Serve(Releases + "noble/SHA256SUMS", Real("releases-noble.sums"));
        _server.Serve(Images, Real("cdimage.html"));
        _server.Serve(Images + "noble/release/", Real("cdimage-noble.html"));
        _server.Serve(Images + "noble/release/SHA256SUMS", Real("cdimage-noble.sums"));
        _server.Serve(Old, Real("old.html"));
        _server.Serve(Old + "warty/", Real("old-warty.html"));
        _server.Serve(Old + "warty/MD5SUMS", Real("old-warty.md5"));
        _server.Serve(Cloud, Real("cloud.html"));
        _server.Serve(Cloud + "noble/release/", Real("cloud-noble.html"));
        _server.Serve(Cloud + "noble/release/SHA256SUMS", Real("cloud-noble.sums"));
    }
}
