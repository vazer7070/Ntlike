using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;
using Ntlike.Core.Tests.Dism;

namespace Ntlike.Core.Tests.Downloads;

public sealed class ImageDownloaderTests : IAsyncLifetime
{
    private readonly DownloadSandbox _sandbox = new();
    private readonly TestHttpServer _server = new();
    private readonly HttpClient _client = TestHttpServer.CreateClient();
    private readonly MediaDism _dism = new();
    private readonly RecordingProgress<DownloadProgress> _progress = new();
    private readonly byte[] _esd = DownloadSandbox.Wim(size: 400_000);
    private readonly byte[] _iso = DownloadSandbox.Iso();
    private string? _blocker;

    private ImageLibrary Library => new(_sandbox.At("Images"));

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _server.DisposeAsync();
        foreach (var item in Library.List())
        {
            Library.Delete(item);
        }

        _sandbox.Dispose();
    }

    [Fact]
    public async Task Esd_is_downloaded_prepared_and_removed()
    {
        var library = Library;
        var entry = library.Add(Esd());
        Assert.Equal(LibraryState.Incomplete, library.Describe(entry).State);

        var item = await RunAsync(library, entry);

        Assert.Equal(LibraryState.Ready, item.State);
        Assert.Equal(_sandbox.At("Images/Windows11_26H2_26300.9711_fr-FR_x64_Consumer").Replace('/', Path.DirectorySeparatorChar), item.Path);
        Assert.False(File.Exists(library.FilePath(entry)));
        Assert.Equal(DownloadStage.Prepare, _progress.Values[^1].Stage);
        Assert.Equal(100, _progress.Values[^1].Percent);

        // Retrouvée par un autre programme.
        var found = Assert.Single(Library.List());
        Assert.Equal(("Windows 11 26H2", "Français (France)", "Famille, Professionnel, Éducation"), (found.Title, found.Language, found.Edition));
        Assert.True(found.Entry!.IsVerified);
        Assert.True(found.Size > 0);
    }

    [Fact]
    public async Task Esd_is_kept_when_asked()
    {
        var library = Library;
        var entry = library.Add(Esd());
        await RunAsync(library, entry, Options() with { KeepEsd = true });
        Assert.True(File.Exists(library.FilePath(entry)));
        Assert.Single(library.List());
    }

    [Fact]
    public async Task Without_rights_the_image_waits_for_its_preparation()
    {
        _blocker = "La préparation demande les droits d'administrateur.";
        var library = Library;
        var entry = library.Add(Esd());
        Assert.Equal(LibraryState.ToPrepare, (await RunAsync(library, entry)).State);
        Assert.Empty(_dism.Commands);

        _blocker = null;
        entry = library.Find(entry.Name)!;
        Assert.Equal(LibraryState.Ready, (await RunAsync(library, entry)).State);
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task Cancelled_preparation_keeps_the_downloaded_file()
    {
        using var stop = new CancellationTokenSource();
        _dism.Before = n => stop.Cancel();
        var library = Library;
        var entry = library.Add(Esd());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(library, entry, cancellationToken: stop.Token));
        Assert.Equal(LibraryState.ToPrepare, library.Describe(library.Find(entry.Name)!).State);
    }

    [Fact]
    public async Task Preparation_needs_space()
    {
        _blocker = "non";
        var library = Library;
        var entry = library.Add(Esd());
        await RunAsync(library, entry);
        _blocker = null;
        var error = await Assert.ThrowsAsync<DownloadException>(() => RunAsync(library, library.Find(entry.Name)!, Options() with { FreeSpace = _ => 1000 }));
        Assert.Equal(DownloadErrorKind.DiskFull, error.Kind);
        Assert.InRange(error.Message.Length, 1, 120);
    }

    [Fact]
    public async Task Personal_address_is_ready_without_preparation()
    {
        _server.Files["/mes%20images/Win%2011.iso?sig=1"] = new ServedFile { Content = _iso };
        var library = Library;
        var address = _server.Address + "/mes%20images/Win%2011.iso?sig=1";
        var refused = Assert.Throws<DownloadException>(() => library.Add(address));
        Assert.Equal("Adresse http sans empreinte : le fichier peut être modifié en route.", refused.Message);

        var entry = library.Add(address, allowInsecure: true);
        Assert.Equal("Win_11", entry.Name);
        var item = await RunAsync(library, entry);
        Assert.Equal((LibraryState.Ready, "Win_11.iso"), (item.State, item.Title));
        Assert.False(item.Entry!.IsVerified);
        Assert.Equal(DownloadSandbox.Sha256(_iso), item.Entry.Sha256);
        Assert.Equal(entry.Name, library.Add(address, allowInsecure: true).Name);
    }

    [Fact]
    public async Task Personal_setup_esd_is_prepared()
    {
        _server.Files["/w.esd"] = new ServedFile { Content = _esd };
        var library = Library;
        var item = await RunAsync(library, library.Add(_server.Address + "/w.esd", DownloadSandbox.Sha256(_esd)));
        Assert.Equal((LibraryState.Ready, library.MediaPath(item.Entry!)), (item.State, item.Path));
    }

    [Fact]
    public async Task Files_that_are_not_images_are_deleted()
    {
        _server.Files["/x.iso"] = new ServedFile { Content = DownloadSandbox.RandomBytes(100_000) };
        _server.Files["/chiffre.esd"] = new ServedFile { Content = DownloadSandbox.Wim("<ESD><ENCRYPTED/></ESD>") };
        var library = Library;
        await FailsAsync("/x.iso", DownloadErrorKind.NotAnImage);
        await FailsAsync("/chiffre.esd", DownloadErrorKind.Encrypted);
        Assert.All(library.List(), i => Assert.Equal(LibraryState.Incomplete, i.State));

        async Task FailsAsync(string path, DownloadErrorKind kind)
        {
            var entry = library.Add(_server.Address + path, allowInsecure: true);
            Assert.Equal(kind, (await Assert.ThrowsAsync<DownloadException>(() => RunAsync(library, entry))).Kind);
            Assert.False(File.Exists(library.FilePath(entry)));
        }
    }

    [Fact]
    public void Library_lists_files_copied_by_hand_and_never_replaces_them()
    {
        var folder = _sandbox.At("Images");
        Directory.CreateDirectory(Path.Combine(folder, "Support", "sources"));
        File.WriteAllText(Path.Combine(folder, "Support", "sources", "install.wim"), "xxx");
        Directory.CreateDirectory(Path.Combine(folder, "Autre"));
        File.WriteAllText(Path.Combine(folder, "copie.iso"), "x");
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "x");
        File.WriteAllText(Path.Combine(folder, "casse.image.json"), "{");

        var library = Library;
        Assert.Equal(["Support", "copie"], library.List().Select(i => i.Name).Order(StringComparer.Ordinal));
        Assert.Equal(3, library.List().Single(i => i.Name == "Support").Size);

        Assert.Equal("copie_2", library.Add("https://serveur/copie.iso").Name);
    }

    [Fact]
    public async Task Deleting_removes_everything()
    {
        var library = Library;
        var entry = library.Add(Esd());
        await RunAsync(library, entry, Options() with { KeepEsd = true });
        library.Delete(Assert.Single(library.List()));
        Assert.Empty(Directory.EnumerateFileSystemEntries(library.Folder));
    }

    [Fact]
    public void Same_name_with_another_content_gets_another_name()
    {
        var library = Library;
        var first = library.Add(Esd());
        Assert.Equal((first.Name, first.Date), (library.Add(Esd()).Name, library.Find(first.Name)!.Date));
        var other = library.Add(Esd() with { Sha256 = new string('9', 64) });
        Assert.Equal(first.Name + "_2", other.Name);
        Assert.Equal(2, library.List().Count);
    }

    [Fact]
    public void Unusable_images_are_refused()
    {
        var encrypted = Assert.Throws<DownloadException>(() => Library.Add(Esd() with { IsEncrypted = true }));
        Assert.Equal(DownloadErrorKind.Encrypted, encrypted.Kind);
        var unknown = Assert.Throws<DownloadException>(() => Library.Add(Esd() with { Address = null }));
        Assert.InRange(unknown.Message.Length, 1, 120);
        Assert.Throws<DownloadException>(() => Library.Add("http://serveur/a.iso", "123"));
    }

    private DownloadableImage Esd()
    {
        _server.Files["/w.esd"] = new ServedFile { Content = _esd };
        return new DownloadableImage
        {
            Id = "w",
            Family = WindowsFamily.Windows11,
            Version = "26H2",
            Build = "26300.9711",
            Language = "fr-FR",
            EditionFamily = DownloadEditionFamily.Consumer,
            EditionLabel = "Famille, Professionnel, Éducation",
            Address = _server.Address + "/w.esd",
            Size = _esd.Length,
            Sha256 = DownloadSandbox.Sha256(_esd),
        };
    }

    private ImageDownloaderOptions Options() => new() { PreparationBlocker = () => _blocker, FreeSpace = _ => null };

    private Task<LibraryItem> RunAsync(ImageLibrary library, LibraryEntry entry, ImageDownloaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        var downloader = new FileDownloader(_client, new FileDownloaderOptions { RetryDelays = [TimeSpan.Zero], FreeSpace = _ => null });
        return new ImageDownloader(downloader, new MediaPreparer(_dism)).RunAsync(library, entry, options ?? Options(), _progress, cancellationToken);
    }
}
