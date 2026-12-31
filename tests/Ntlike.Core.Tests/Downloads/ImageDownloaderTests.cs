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

        // Le fichier préparé ne dit que la base (26100) ; la description dit la version, pour lui seul.
        Assert.Equal(26300, ImageLibrary.BuildOf(item.Path));
        Assert.Equal(26300, ImageLibrary.BuildOf(item.Path + Path.DirectorySeparatorChar));
        Assert.Equal(26300, ImageLibrary.BuildOf(Path.Combine(item.Path, "sources", "install.wim")));
        Assert.Null(ImageLibrary.BuildOf(item.Path + "_2"));
        Assert.Null(ImageLibrary.BuildOf(library.FilePath(entry) + ".autre"));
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
        Assert.Equal((null, DownloadSandbox.Sha256(_iso)), (item.Entry.Sha256, item.Entry.ReceivedSha256));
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

    // ----- Remplacement -----

    [Fact]
    public async Task Computed_checksum_is_never_expected_from_a_changed_file()
    {
        var library = Library;
        var served = Serve("/latest.iso", _iso);
        var address = _server.Address + "/latest.iso";
        var item = await RunAsync(library, library.Add(address, allowInsecure: true));

        // Autre taille, puis même taille.
        foreach (var content in new[] { DownloadSandbox.Iso(700_000, seed: 2), DownloadSandbox.Iso(700_000, seed: 3) })
        {
            (served.Content, served.ETag) = (content, $"\"{content[0]}\"");
            item = await RunAsync(library, library.Add(address, allowInsecure: true), Options() with { Replace = true });
            Assert.Equal(content, await File.ReadAllBytesAsync(item.Path));
            Assert.Equal((false, DownloadSandbox.Sha256(content)), (item.Entry!.IsVerified, item.Entry.ReceivedSha256));
        }

        // Fichier effacé dans l'Explorateur, puis changé sur le serveur.
        File.Delete(item.Path);
        served.Content = _iso;
        item = await RunAsync(library, library.Add(address, allowInsecure: true));
        Assert.Equal(_iso, await File.ReadAllBytesAsync(item.Path));
        Assert.Single(library.List());
    }

    [Fact]
    public async Task Descriptions_written_before_the_computed_checksum_had_its_own_place_are_understood()
    {
        var library = Library;
        Serve("/latest.iso", _iso);
        var entry = library.Add(_server.Address + "/latest.iso", allowInsecure: true);
        library.Save(entry with { Size = 5, Sha256 = new string('1', 64) });
        entry = library.Find("latest")!;
        Assert.Equal((null, null, 5L, new string('1', 64)), (entry.Size, entry.Sha256, entry.ReceivedSize, entry.ReceivedSha256));
        Assert.Equal(LibraryState.Ready, (await RunAsync(library, library.Add(_server.Address + "/latest.iso", allowInsecure: true))).State);
    }

    [Fact]
    public async Task Replaced_image_stays_until_the_new_one_is_complete_and_accepted()
    {
        var library = Library;
        var served = Serve("/latest.iso", _iso);
        var item = await RunAsync(library, library.Add(_server.Address + "/latest.iso", allowInsecure: true));
        var replace = Options() with { Replace = true };

        served.Failures.Enqueue(404);
        await Assert.ThrowsAsync<DownloadException>(() => RunAsync(library, item.Entry!, replace));
        (served.Content, served.ETag) = (DownloadSandbox.RandomBytes(100_000), "\"v2\"");
        Assert.Equal(DownloadErrorKind.NotAnImage, (await Assert.ThrowsAsync<DownloadException>(() => RunAsync(library, item.Entry!, replace))).Kind);

        Assert.Equal(_iso, await File.ReadAllBytesAsync(item.Path));
        Assert.Equal(LibraryState.Ready, Assert.Single(library.List()).State);
        Assert.Equal(["latest.image.json", "latest.iso"], FileNames());
    }

    [Fact]
    public async Task Replaced_setup_media_stays_until_the_new_one_is_prepared()
    {
        var library = Library;
        var entry = library.Add(Esd());
        var item = await RunAsync(library, entry);
        var witness = Path.Combine(item.Path, "ancien.txt");
        await File.WriteAllTextAsync(witness, "x");

        // Reçu sans droits : l'ancien support attend, le nouveau reste à préparer.
        _blocker = "non";
        Assert.Equal(LibraryState.ToPrepare, (await RunAsync(library, library.Find(entry.Name)!, Options() with { Replace = true })).State);
        Assert.True(File.Exists(witness));
        _blocker = null;
        item = await RunAsync(library, library.Find(entry.Name)!);
        Assert.Equal((LibraryState.Ready, library.MediaPath(entry)), (item.State, item.Path));
        Assert.False(File.Exists(witness));
        Assert.Equal([entry.Name, entry.Name + ".image.json"], FileNames());
    }

    [Fact]
    public async Task Same_image_is_not_prepared_twice_at_once()
    {
        var library = Library;
        _blocker = "non";
        var entry = library.Add(Esd());
        await RunAsync(library, entry);
        _blocker = null;
        DownloadException? second = null;
        _dism.Before = _ =>
        {
            if (second is null)
            {
                second = Assert.Throws<DownloadException>(() => RunAsync(library, library.Find(entry.Name)!).GetAwaiter().GetResult());
            }
        };
        Assert.Equal(LibraryState.Ready, (await RunAsync(library, library.Find(entry.Name)!)).State);
        Assert.Equal(DownloadErrorKind.InUse, second!.Kind);
    }

    // ----- Nature du fichier reçu -----

    [Theory]
    [InlineData("/s/abc/dl", null, 0, ".wim")]
    [InlineData("/s/abc/dl", "attachment; filename=\"install.esd\"", 0, ".esd")]
    [InlineData("/s/abc/dl", null, 0x80000, ".esd")]
    [InlineData("/s/abc/dl", null, 0x8, ".swm")]
    [InlineData("/dl.iso", null, 0, ".wim")]
    [InlineData("/dl.esd", null, 0, ".esd")]
    public async Task Extension_follows_the_content(string path, string? disposition, int flags, string extension)
    {
        var content = DownloadSandbox.Wim();
        BitConverter.TryWriteBytes(content.AsSpan(16), flags);
        Serve(path, content).Disposition = disposition;
        _blocker = "non";
        var library = Library;
        var address = _server.Address + path;
        var item = await RunAsync(library, library.Add(address, allowInsecure: true));
        Assert.Equal((LibraryState.Ready, library.Folder + Path.DirectorySeparatorChar + "dl" + extension), (item.State, item.Path));

        // La même adresse retrouve cette image.
        Assert.Equal((item.Entry!.Name, extension), (library.Add(address, allowInsecure: true).Name, library.Find("dl")!.Extension));
        Assert.Equal(new[] { "dl" + extension, "dl.image.json" }.Order(StringComparer.Ordinal), FileNames());
    }

    [Fact]
    public async Task Iso_and_virtual_disk_are_recognized_under_another_extension()
    {
        var disk = DownloadSandbox.RandomBytes(100_000);
        "vhdxfile"u8.CopyTo(disk);
        Serve("/a.wim", _iso);
        Serve("/b", disk);
        var library = Library;
        Assert.Equal("a.iso", Path.GetFileName((await RunAsync(library, library.Add(_server.Address + "/a.wim", allowInsecure: true))).Path));
        Assert.Equal("b.vhdx", Path.GetFileName((await RunAsync(library, library.Add(_server.Address + "/b", allowInsecure: true))).Path));
        Assert.Equal(2, library.List().Count);
    }

    [Fact]
    public async Task New_extension_never_replaces_a_file_copied_by_hand()
    {
        Serve("/dl", DownloadSandbox.Wim());
        var library = Library;
        var entry = library.Add(_server.Address + "/dl", allowInsecure: true);
        await File.WriteAllTextAsync(Path.Combine(library.Folder, "dl.wim"), "x");
        var item = await RunAsync(library, entry);
        Assert.Equal("dl_2.wim", Path.GetFileName(item.Path));
        Assert.Equal(["dl.wim", "dl_2.image.json", "dl_2.wim"], FileNames());
    }

    // ----- Lien renouvelé -----

    [Theory]
    [InlineData("/Win11.iso?t=2", "\"v1\"", true)]
    [InlineData("/Win11.iso?t=2", "\"v2\"", false)]
    [InlineData("/Win11.iso?t=2", null, false)]
    [InlineData("/autre/Win11.iso?t=2", "\"v1\"", false)]
    public async Task Renewed_link_resumes_only_the_same_file(string path, string? tag, bool isSame)
    {
        await CutAsync("/Win11.iso?t=1");
        var library = Library;
        Serve(path, _iso).ETag = tag;
        var downloader = Downloader();
        await downloader.RenewAsync(library, _server.Address + path, null, allowInsecure: true);
        var entry = library.Add(_server.Address + path, allowInsecure: true);
        var item = await RunAsync(library, entry);

        Assert.Equal(isSame ? "Win11" : "Win11_2", entry.Name);
        Assert.Equal(_iso, await File.ReadAllBytesAsync(item.Path));
        Assert.Equal(isSame ? "bytes=200000-" : null, _server.Requests[^1].Header("Range"));
        Assert.Equal(isSame ? 1 : 2, library.List().Count);
    }

    [Fact]
    public async Task File_named_by_the_query_is_another_file()
    {
        await CutAsync("/download?id=1");
        var library = Library;
        Serve("/download?id=2", _iso);
        await Downloader().RenewAsync(library, _server.Address + "/download?id=2", null, allowInsecure: true);
        Assert.Equal("download_2", library.Add(_server.Address + "/download?id=2", allowInsecure: true).Name);
        Assert.Equal(200_000, FileDownloader.ReceivedBytes(library.FilePath(library.Find("download")!)));
    }

    [Fact]
    public async Task Entries_added_at_the_same_time_keep_their_own_name()
    {
        var folder = Library.Folder;
        var names = await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(() => new ImageLibrary(folder).Add($"https://serveur/{i}/image.iso").Name)));
        Assert.Equal(40, names.Distinct().Count());
        Assert.All(names, n => Assert.EndsWith("/image.iso", Library.Find(n)!.Address, StringComparison.Ordinal));
        Assert.Equal(40, Library.List().Select(i => i.Entry!.Address).Distinct().Count());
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

    private ServedFile Serve(string path, byte[] content) => _server.Files[path] = new ServedFile { Content = content };

    /// <summary>Téléchargement arrêté après 200 000 octets : le lien ne répond plus.</summary>
    private async Task CutAsync(string path)
    {
        var library = Library;
        var file = Serve(path, _iso);
        file.Cuts.Enqueue(200_000);
        var progress = new CallbackProgress(p => file.Failures.Enqueue(403));
        var entry = library.Add(_server.Address + path, allowInsecure: true);
        await Assert.ThrowsAsync<DownloadException>(() => Downloader().RunAsync(library, entry, Options(), progress));
        Assert.Equal(200_000, FileDownloader.ReceivedBytes(library.FilePath(entry)));
    }

    private string[] FileNames() => [.. Directory.EnumerateFileSystemEntries(Library.Folder).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal)];

    private sealed class CallbackProgress(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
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

    private ImageDownloader Downloader() =>
        new(new FileDownloader(_client, new FileDownloaderOptions { RetryDelays = [TimeSpan.Zero], FreeSpace = _ => null }), new MediaPreparer(_dism));

    private Task<LibraryItem> RunAsync(ImageLibrary library, LibraryEntry entry, ImageDownloaderOptions? options = null, CancellationToken cancellationToken = default) =>
        Downloader().RunAsync(library, entry, options ?? Options(), _progress, cancellationToken);
}
