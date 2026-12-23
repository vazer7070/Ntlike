using System.Security.Cryptography;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Tests.Dism;

namespace Ntlike.Core.Tests.Downloads.Linux;

/// <summary>Fichiers Linux dans le dossier des images et dans le téléchargement.</summary>
public sealed class LinuxImageDownloadTests : IAsyncLifetime
{
    private readonly DownloadSandbox _sandbox = new();
    private readonly TestHttpServer _server = new();
    private readonly HttpClient _http;
    private readonly ImageLibrary _library;
    private readonly byte[] _disk = Disk(2_000_000);

    public LinuxImageDownloadTests()
    {
        _http = _server.CreateMirror(followRedirects: true);
        _library = new ImageLibrary(_sandbox.At("images"), new ManualTime());
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _server.DisposeAsync();
        _sandbox.Dispose();
    }

    [Fact]
    public void Entry_keeps_the_name_and_the_whole_extension()
    {
        var entry = _library.Add(Linux("ubuntu-24.04.5-preinstalled-server-arm64.img.xz", new string('c', 128)));
        Assert.Equal(("ubuntu-24.04.5-preinstalled-server-arm64", ".img.xz"), (entry.Name, entry.Extension));
        Assert.Equal((null, null, new string('c', 128)), (entry.Sha256, entry.Sha1, entry.Checksum));
        Assert.EndsWith("arm64.img.xz", _library.FilePath(entry), StringComparison.Ordinal);

        var item = Assert.Single(_library.List());
        Assert.Equal(("Ubuntu 24.04 LTS", "Serveur", LibraryState.Incomplete), (item.Title, item.Edition, item.State));
        Assert.Equal(entry.Name, _library.Add(Linux("ubuntu-24.04.5-preinstalled-server-arm64.img.xz", new string('c', 128))).Name);
        Assert.Equal(DownloadErrorKind.InvalidAddress, Assert.Throws<DownloadException>(() => _library.Add(Linux("SHA256SUMS", null))).Kind);
    }

    [Fact]
    public void Name_of_the_server_cannot_leave_the_folder()
    {
        var entry = _library.Add(Linux("..\\../x.iso", null));
        Assert.Equal(_library.Folder, Path.GetDirectoryName(_library.FilePath(entry)));
    }

    [Theory]
    [InlineData("SHA256")]
    [InlineData("SHA512")]
    [InlineData("SHA1")]
    [InlineData("MD5")]
    public async Task Every_algorithm_is_checked(string algorithm)
    {
        var file = Linux("noble-server-cloudimg-amd64.img", Hash(algorithm, _disk));
        _server.Files[TestHttpServer.PathOf(file.Address)] = new ServedFile { Content = _disk };
        var entry = await DownloadAsync(_library.Add(file));
        Assert.True(entry.IsVerified);

        var bad = Linux("autre.img", Hash(algorithm, [1]));
        _server.Files[TestHttpServer.PathOf(bad.Address)] = new ServedFile { Content = _disk };
        await Assert.ThrowsAsync<DownloadException>(() => DownloadAsync(_library.Add(bad)));
    }

    [Fact]
    public async Task Known_checksum_lets_another_mirror_continue()
    {
        var file = Linux("noble.img", DownloadSandbox.Sha256(_disk));
        var served = new ServedFile { Content = _disk };
        served.Cuts.Enqueue(700_000);
        _server.Files[TestHttpServer.PathOf(file.Address)] = served;
        await DownloadAsync(_library.Add(file));
        var resumed = _server.Requests[^1];
        Assert.Equal("bytes=700000-", resumed.Header("Range"));
        Assert.Null(resumed.Header("If-Range"));
    }

    [Theory]
    [InlineData("https://example.org/disk.qcow2", ".qcow2", new byte[] { 0x51, 0x46, 0x49, 0xFB })]
    [InlineData("https://example.org/download?id=3", ".qcow2", new byte[] { 0x51, 0x46, 0x49, 0xFB })]
    [InlineData("https://example.org/rootfs", ".tar.gz", new byte[] { 0x1F, 0x8B })]
    [InlineData("https://example.org/ubuntu.wsl", ".wsl", new byte[] { 0x1F, 0x8B })]
    public async Task Personal_address_takes_the_extension_of_its_content(string address, string extension, byte[] head)
    {
        var content = DownloadSandbox.RandomBytes(5000);
        head.CopyTo(content, 0);
        _server.Files[TestHttpServer.PathOf(address)] = new ServedFile { Content = content };
        var entry = await DownloadAsync(_library.Add(address, sha256: null));
        Assert.Equal(extension, entry.Extension);
        Assert.True(File.Exists(_library.FilePath(entry)));
    }

    [Fact]
    public async Task Page_sent_instead_of_an_image_is_refused()
    {
        _server.Files["/example.org/disk.img"] = new ServedFile { Content = "<!DOCTYPE html><title>Connexion</title>"u8.ToArray() };
        var error = await Assert.ThrowsAsync<DownloadException>(() => DownloadAsync(_library.Add("https://example.org/disk.img", sha256: null)));
        Assert.Equal("Le fichier reçu n'est pas une image.", error.Message);
    }

    [Fact]
    public void Files_copied_by_hand_are_listed()
    {
        Directory.CreateDirectory(_library.Folder);
        foreach (var name in new[] { "a.img.xz", "b.qcow2", "c.wsl", "d.tar.gz", "e.txt" })
        {
            File.WriteAllText(Path.Combine(_library.Folder, name), "x");
        }

        Assert.Equal(["a", "b", "c"], _library.List().Select(i => i.Name).Order(StringComparer.Ordinal));
    }

    private static byte[] Disk(int size)
    {
        var bytes = DownloadSandbox.RandomBytes(size);
        (bytes[510], bytes[511]) = (0x55, 0xAA);
        return bytes;
    }

    private static string Hash(string algorithm, byte[] data)
    {
        using var hash = IncrementalHash.CreateHash(new HashAlgorithmName(algorithm));
        hash.AppendData(data);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static LinuxDownload Linux(string name, string? checksum) => new()
    {
        System = "ubuntu", SystemName = "Ubuntu", Version = "24.04", VersionName = "24.04 LTS", Edition = "Serveur", Architecture = "amd64",
        FileName = name, Address = "https://cloud-images.ubuntu.com/x/" + Uri.EscapeDataString(name), Checksum = checksum,
    };

    private async Task<LibraryEntry> DownloadAsync(LibraryEntry entry)
    {
        var files = new FileDownloader(_http, new FileDownloaderOptions { RetryDelays = [TimeSpan.Zero], FreeSpace = _ => null });
        return (await new ImageDownloader(files, new MediaPreparer(new MediaDism())).RunAsync(_library, entry)).Entry!;
    }
}
