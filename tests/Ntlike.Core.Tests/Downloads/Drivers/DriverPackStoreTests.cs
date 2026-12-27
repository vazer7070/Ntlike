using System.IO.Compression;
using System.Text;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;

namespace Ntlike.Core.Tests.Downloads.Drivers;

public sealed class DriverPackStoreTests : IAsyncLifetime
{
    private readonly DriverPackSite _site = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _site.DisposeAsync();

    [Theory]
    [InlineData(DriverPackSite.DellPack, "Dell", "Latitude 5450", "Windows 11", "/s /e=")]
    [InlineData(DriverPackSite.HpPack, "HP", "HP EliteBook 840 14 inch G11 Notebook PC", "Windows 11 24H2", "/s /e /f ")]
    [InlineData(DriverPackSite.LenovoPack, "Lenovo", "ThinkPad T14 Gen 5 Type 21ML 21MM", "Windows 11 23H2", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=")]
    public async Task Program_IsCheckedThenExtracted(string address, string manufacturer, string model, string os, string arguments)
    {
        var pack = await _site.PackAsync(address);
        var folder = await _site.Store.GetAsync(_site.Root, pack);

        Assert.Equal(Path.Combine(_site.Root, manufacturer, model, os), folder);
        Assert.True(File.Exists(Path.Combine(folder, "network", "e1d.inf")));
        var requests = _site.Runner.Requests.TakeLast(2).ToList();
        Assert.Contains("Get-AuthenticodeSignature -LiteralPath '" + DriverPackStore.ArchivePath(_site.Root, pack) + "'", requests[0].Arguments);
        Assert.Equal(DriverPackStore.ArchivePath(_site.Root, pack), requests[1].FileName);
        Assert.StartsWith(arguments, requests[1].Arguments, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromMinutes(30), requests[1].Timeout);

        // Restent les pilotes et leur note, ni archive ni dossier temporaire.
        Assert.Equal([manufacturer], Directory.GetFileSystemEntries(_site.Root).Select(Path.GetFileName));
        Assert.Equal([os, os + ".json"], Directory.GetFileSystemEntries(Path.GetDirectoryName(folder)!).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task Pack_IsDownloadedOnce_EvenForAnotherModel()
    {
        var packs = (await _site.Catalog.LoadAsync()).Packs.Where(p => p.Address == DriverPackSite.HpPack).ToList();
        Assert.Equal(2, packs.Count);
        var first = await _site.Store.GetAsync(_site.Root, packs[0]);
        Assert.Equal(first, await _site.Store.GetAsync(_site.Root, packs[0]));
        Assert.Equal(first, await _site.Store.GetAsync(_site.Root, packs[1]));
        Assert.Equal(1, _site.Server.Hits(DriverPackSite.HpPack));
        Assert.Equal(packs.Select(p => p.Model).Order(), DriverPackStore.Read(_site.Root).Select(s => s.Pack.Model).Order());

        Directory.Delete(first, recursive: true);
        Assert.Empty(DriverPackStore.Read(_site.Root));
        Assert.Null(DriverPackStore.Find(_site.Root, packs[1]));
    }

    [Theory]
    [InlineData("HashMismatch", null, "Signature du programme refusée (HashMismatch) : il n'est pas lancé.")]
    [InlineData("NotSigned", null, "Signature du programme refusée (NotSigned) : il n'est pas lancé.")]
    [InlineData("Valid", "Exemple SARL", "Programme signé par « Exemple SARL » et non par Dell : il n'est pas lancé.")]
    [InlineData("Valid", "HP Inc.", "Programme signé par « HP Inc. » et non par Dell : il n'est pas lancé.")]
    public async Task RefusedSignature_IsNeverRun(string status, string? signer, string message)
    {
        _site.Runner.SignatureStatus = status;
        _site.Runner.Signer = signer;
        var error = await Fails(await _site.PackAsync(DriverPackSite.DellPack));
        Assert.Equal(message, error.Message);
        Assert.Empty(_site.Runner.Programs);
    }

    [Fact]
    public async Task Legacy_catalog_checksum_is_verified_before_replacing_the_archive()
    {
        var pack = await _site.PackAsync(DriverPackSite.LenovoPack);
        var path = _site.Sandbox.At("previous.exe");
        File.WriteAllText(path, "original");
        _site.Serve(pack.Address, DownloadSandbox.RandomBytes(2000, 9));

        var error = await Assert.ThrowsAsync<DownloadException>(() => _site.Store.DownloadArchiveAsync(path, pack));

        Assert.Equal(DownloadErrorKind.ChecksumMismatch, error.Kind);
        Assert.Equal("original", File.ReadAllText(path));
        Assert.False(File.Exists(FileDownloader.PartialPath(path)));
        Assert.Empty(_site.Runner.Programs);

        _site.Serve(pack.Address, DriverPackSite.LenovoBytes);
        await _site.Store.DownloadArchiveAsync(path, pack);
        Assert.Equal(DriverPackSite.LenovoBytes, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Archive_of_unexpected_size_never_replaces_the_destination(bool cached)
    {
        var pack = await _site.PackAsync(DriverPackSite.DellPack);
        var path = _site.Sandbox.At("previous.exe");
        var original = cached ? DriverPackSite.DellBytes : DownloadSandbox.RandomBytes(44);
        File.WriteAllBytes(path, original);

        var error = await Assert.ThrowsAsync<DownloadException>(() =>
            _site.Store.DownloadArchiveAsync(path, pack with { Size = DriverPackSite.DellBytes.Length + 1 }));

        Assert.Equal(DownloadErrorKind.SizeMismatch, error.Kind);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(_site.Runner.Programs);
    }

    [Fact]
    public async Task Legacy_checksum_alone_does_not_authorize_an_http_download()
    {
        var pack = await _site.PackAsync(DriverPackSite.LenovoPack);
        var address = pack.Address.Replace("https://", "http://", StringComparison.Ordinal);
        var path = _site.Sandbox.At("current.exe");

        var error = await Assert.ThrowsAsync<DownloadException>(() =>
            _site.Store.DownloadArchiveAsync(path, pack with { Address = address }));

        Assert.Equal(DownloadErrorKind.InvalidAddress, error.Kind);
        Assert.False(File.Exists(path));
        Assert.Equal(0, _site.Server.Hits(address));
    }

    [Fact]
    public async Task A_stronger_published_checksum_still_takes_priority()
    {
        var pack = await _site.PackAsync(DriverPackSite.DellPack);
        var path = _site.Sandbox.At("current.exe");

        await _site.Store.DownloadArchiveAsync(path, pack with { Md5 = new string('1', 32) });
        await _site.Store.DownloadArchiveAsync(path, pack);

        Assert.Equal(DriverPackSite.DellBytes, File.ReadAllBytes(path));
        Assert.Equal(1, _site.Server.Hits(pack.Address));
    }

    [Fact]
    public async Task WrongHash_IsNeverRun()
    {
        _site.Serve(DriverPackSite.DellPack, DownloadSandbox.RandomBytes(4000, 9));
        _site.Serve(DriverPackSite.LenovoPack, DownloadSandbox.RandomBytes(2000, 9));
        foreach (var address in new[] { DriverPackSite.DellPack, DriverPackSite.LenovoPack })
        {
            var pack = await _site.PackAsync(address);
            Assert.Equal(DownloadErrorKind.ChecksumMismatch, (await Fails(pack)).Kind);
            Assert.False(File.Exists(DriverPackStore.ArchivePath(_site.Root, pack)));
        }

        Assert.Empty(_site.Runner.Programs);
    }

    [Theory]
    [InlineData(1, false, true, "Extraction du pack impossible (code 1).")]
    [InlineData(0, true, true, "Extraction du pack interrompue après 30 minutes.")]
    [InlineData(0, false, false, "Le pack ne contient aucun pilote (.inf).")]
    public async Task FailedExtraction_LeavesNoFolder(int code, bool timesOut, bool writesInf, string message)
    {
        (_site.Runner.ExitCode, _site.Runner.TimesOut, _site.Runner.WritesInf) = (code, timesOut, writesInf);
        var pack = await _site.PackAsync(DriverPackSite.DellPack);
        Assert.Equal(message, (await Fails(pack)).Message);
        Assert.False(Directory.Exists(DriverPackStore.FolderOf(_site.Root, pack)));
        Assert.DoesNotContain(Directory.GetDirectories(_site.Root), d => d.Contains('~', StringComparison.Ordinal));

        // L'archive vérifiée ressert.
        (_site.Runner.ExitCode, _site.Runner.TimesOut, _site.Runner.WritesInf) = (2, false, true);
        await _site.Store.GetAsync(_site.Root, pack);
        Assert.Equal(1, _site.Server.Hits(DriverPackSite.DellPack));
    }

    [Fact]
    public async Task Programs_NeedAKnownManufacturer_AHashAndWindows()
    {
        var pack = await _site.PackAsync(DriverPackSite.DellPack);
        Assert.Contains("constructeur inconnu", _site.Store.Check(pack with { Manufacturer = "Autre" }));
        Assert.Contains("sans empreinte", _site.Store.Check(pack with { Sha256 = null, Md5 = null }));
        Assert.Contains("attendue", _site.Store.Check(pack with { Address = "https://exemple.test/pilotes.msi" }));
        Assert.Contains("sous Windows", new DriverPackStore(new FileDownloader(new HttpClient()), _site.Runner) { RunsPrograms = false }.Check(pack));
        Assert.Null(_site.Store.Check(pack));
        await Fails(pack with { Manufacturer = "Autre" });
        Assert.Equal(0, _site.Server.Hits(DriverPackSite.DellPack));
    }

    [Fact]
    public async Task Cabinet_IsExtractedWithoutRunningIt()
    {
        var folder = await _site.Store.GetAsync(_site.Root, await _site.PackAsync(DriverPackSite.DellPE));
        Assert.Equal(Path.Combine(_site.Root, "Dell", "Tous les modèles", "Windows PE 11"), folder);
        Assert.Empty(_site.Runner.Programs);
        Assert.DoesNotContain(_site.Runner.Requests, r => r.Arguments.Contains("Authenticode", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Zip_AtAFreeAddress()
    {
        const string address = "https://exemple.test/pilotes/portable.zip?v=2";
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using var writer = new StreamWriter(zip.CreateEntry("son/audio.inf").Open(), Encoding.ASCII);
            await writer.WriteAsync("[Version]");
        }

        _site.Serve(address, memory.ToArray());
        var folder = await _site.Store.GetAsync(_site.Root, new DriverPack { Manufacturer = "Autre: marque", Model = "CON", Address = address });
        Assert.Equal(Path.Combine(_site.Root, "Autre- marque", "_CON", "Toutes versions"), folder);
        Assert.True(File.Exists(Path.Combine(folder, "son", "audio.inf")));

        _site.Serve(address, [1, 2, 3]);
        Directory.Delete(folder, recursive: true);
        Assert.Equal("Archive .zip illisible.", (await Fails(new DriverPack { Manufacturer = "x", Model = "y", Address = address })).Message);
    }

    [Fact]
    public async Task Notes_ThatLeaveTheRoot_AreIgnored()
    {
        var folder = await _site.Store.GetAsync(_site.Root, await _site.PackAsync(DriverPackSite.DellPE));
        var note = folder + ".json";
        File.WriteAllText(note, File.ReadAllText(note).Replace("Dell/Tous les modèles/Windows PE 11", "../../..", StringComparison.Ordinal));
        Assert.Empty(DriverPackStore.Read(_site.Root));
        File.WriteAllText(note, "{");
        Assert.Empty(DriverPackStore.Read(_site.Root));
    }

    private async Task<DownloadException> Fails(DriverPack pack) => await Assert.ThrowsAsync<DownloadException>(() => _site.Store.GetAsync(_site.Root, pack));
}
