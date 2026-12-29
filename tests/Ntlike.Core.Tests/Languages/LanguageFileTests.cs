using System.IO.Compression;
using System.Security.Cryptography.X509Certificates;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Downloads;
using Ntlike.Core.Tests.Drivers;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Tests.Updates;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Languages;

/// <summary>Téléchargement des supports de Microsoft : faux serveur, fichiers signés par un certificat d'essai.</summary>
public sealed class LanguageFileTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("ntlike-langues-").FullName;
    private readonly TestHttpServer _server = new();
    private readonly X509Certificate2 _microsoft = TestCatalog.Certificate("Microsoft Corporation");

    private static LanguageMedia Media => LanguageCatalog.MediaFor(26200, false, ImageArchitecture.Amd64).First(m => m.Content.Contains(LanguageMediaContent.Languages));

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        _microsoft.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private static string Folder(string file) => "LanguagesAndOptionalFeatures/" + file;

    private void Serve(TestIso iso) => _server.Files[TestHttpServer.PathOf(Media.Address)] = new ServedFile { Content = iso.ToArray() };

    private Task<IReadOnlyList<ValidationIssue>> Resolve(OnlineUpdateMode mode = OnlineUpdateMode.Download, bool download = true)
    {
        var preset = new Preset { Name = "Test" };
        preset.Languages.Add = ["de-DE"];
        preset.Languages.Features = [];
        preset.Languages.Download = download;
        var request = new BuildRequest { SourcePath = Path.Combine(_root, "win.iso"), WorkspaceRoot = _root, KnownImages = [TestContexts.Windows11Pro(1)] };
        var store = new LanguageFileStore(new FileDownloader(_server.CreateMirror(followRedirects: true)), new ProcessRunner()) { ChecksAuthority = false };
        return new LanguageFileResolver(store).ResolveAsync(preset, request, PhysicalPlanInputs.Instance, mode);
    }

    private string Expected => LanguageFileStore.PathOf(LanguageFileStore.DefaultRoot(_root), Media);

    [Fact]
    public async Task ASignedIso_IsKeptOnce()
    {
        Serve(new TestIso("LOF").File(Folder(LanguageFiles.Pack("de-DE")), LanguageFiles.SignedCab(_microsoft)));

        Assert.Empty(await Resolve());
        Assert.True(File.Exists(Expected));
        Assert.Empty(await Resolve());
        Assert.Equal(1, _server.Hits(Media.Address));
        Assert.Equal([Path.GetFileName(Expected)], Directory.GetFiles(Path.GetDirectoryName(Expected)!).Select(Path.GetFileName));
    }

    /// <summary>
    /// Un Windows démarré prend ses langues dans Windows Update : le support n'est téléchargé que s'il est éteint. L'absence d'image source n'arrête
    /// rien.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnInstalledWindows_DownloadsTheMedia_OnlyWithoutWindowsUpdate(bool online)
    {
        Serve(new TestIso("LOF").File(Folder(LanguageFiles.Pack("de-DE")), LanguageFiles.SignedCab(_microsoft)));
        var preset = new Preset { Name = "Test" };
        preset.Languages.Add = ["de-DE"];
        preset.Languages.Download = true;
        preset.Languages.Features = [];
        preset.Features.AddCapabilities = ["OpenSSH.Server~~~~0.0.1.0"];
        var windows = Ntlike.Core.Tests.Installed.InstalledPlanTests.Pc with { Online = online };
        var request = new BuildRequest { WorkspaceRoot = _root, Indexes = [1], KnownImages = [windows.ToImageInfo()], Installed = new Ntlike.Core.Installed.InstalledRequest { Windows = windows } };
        var store = new LanguageFileStore(new FileDownloader(_server.CreateMirror(followRedirects: true)), new ProcessRunner()) { ChecksAuthority = false };

        Assert.Empty(await new LanguageFileResolver(store).ResolveAsync(preset, request, PhysicalPlanInputs.Instance, OnlineUpdateMode.Download));
        Assert.Equal(online ? 0 : 1, _server.Hits(Media.Address));
        Assert.Equal(online ? 0 : 1, Ntlike.Core.Languages.Planning.LanguageNeeds.Of(preset, request, PhysicalPlanInputs.Instance).Sources.Count);

        // Déjà téléchargé, il passe avant Windows Update.
        if (!online)
        {
            request.Installed = new Ntlike.Core.Installed.InstalledRequest { Windows = windows with { Online = true } };
            Assert.Single(Ntlike.Core.Languages.Planning.LanguageNeeds.Of(preset, request, PhysicalPlanInputs.Instance).Sources);
        }
    }

    [Theory]
    [InlineData(OnlineUpdateMode.Offline, true)]
    [InlineData(OnlineUpdateMode.Search, true)]
    [InlineData(OnlineUpdateMode.Resume, true)]
    [InlineData(OnlineUpdateMode.Download, false)]
    public async Task NothingIsRead_WithoutABuildAndTheOption(OnlineUpdateMode mode, bool download)
    {
        Assert.Empty(await Resolve(mode, download));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task AFileOfAnotherPublisher_OrChanged_RefusesTheIso()
    {
        using var other = TestCatalog.Certificate("Contoso");
        var changed = LanguageFiles.SignedCab(_microsoft);
        changed[100] ^= 1;
        foreach (var (content, reason) in new[] { (LanguageFiles.SignedCab(other), "Contoso"), (changed, "modifié") })
        {
            Serve(new TestIso("LOF").File(Folder(LanguageFiles.Pack("fr-FR")), LanguageFiles.SignedCab(_microsoft)).File(Folder(LanguageFiles.Pack("de-DE")), content));

            var issue = Assert.Single(await Resolve());
            Assert.Equal((IssueSeverity.Error, LanguageIssueCodes.DownloadFailed), (issue.Severity, issue.Code));
            Assert.Contains(reason, issue.Detail, StringComparison.Ordinal);
            Assert.Contains(Media.Address, issue.Detail, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(Expected)!));
        }
    }

    [Theory]
    [InlineData("page web")]
    [InlineData("")]
    public async Task AnythingButAnIso_IsRefused(string content)
    {
        _server.Files[TestHttpServer.PathOf(Media.Address)] = new ServedFile { Content = System.Text.Encoding.UTF8.GetBytes(content) };

        Assert.Equal(LanguageIssueCodes.DownloadFailed, Assert.Single(await Resolve()).Code);
        Assert.False(File.Exists(Expected));
    }

    [Fact]
    public async Task ARemovedFile_IsSaid()
    {
        var issue = Assert.Single(await Resolve());

        Assert.Equal(LanguageIssueCodes.DownloadFailed, issue.Code);
        Assert.Contains("https://learn.microsoft.com/", issue.Detail, StringComparison.Ordinal);
    }

    /// <summary>Paquets sans signature propre : leur catalogue répond, et doit couvrir leur manifeste.</summary>
    [CabinetFact]
    public async Task UnsignedCabinets_AreCheckedByTheirCatalog()
    {
        var manifest = "<assembly/>"u8.ToArray();
        TestIso With(byte[] catalog, byte[] mum) => new TestIso("LOF").File(Folder(LanguageFiles.Pack("de-DE")), RealFiles.Cabinet(("update.mum", mum), ("update.cat", catalog)));

        Serve(With(TestCatalog.Build(_microsoft, [manifest]), "<autre/>"u8.ToArray()));
        Assert.Contains("manifeste", Assert.Single(await Resolve()).Detail, StringComparison.Ordinal);

        Serve(With(TestCatalog.Build(null, [manifest]), manifest));
        Assert.Contains("signature", Assert.Single(await Resolve()).Detail, StringComparison.Ordinal);

        Serve(With(TestCatalog.Build(_microsoft, [manifest]), manifest));
        Assert.Empty(await Resolve());
        Assert.True(File.Exists(Expected));
    }

    [Fact]
    public async Task InterfaceApps_CarryTheirSignature()
    {
        static byte[] App(byte[] signature)
        {
            using var memory = new MemoryStream();
            using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var entry = archive.CreateEntry("AppxSignature.p7x").Open();
                entry.Write([.. "PKCX"u8, .. signature]);
            }

            return memory.ToArray();
        }

        using var other = TestCatalog.Certificate("Contoso");
        byte[] content = [0x30, 0x03, 0x02, 0x01, 0x05];
        async Task Check(X509Certificate2 certificate)
        {
            var path = new TestIso("LXP").File("LocalExperiencePack/ca-es/LanguageExperiencePack.ca-ES.Neutral.appx", App(TestCatalog.Sign(certificate, content, "1.3.6.1.4.1.311.2.1.4"))).Save(Path.Combine(_root, "lxp.iso"));
            await new LanguageFileCheck(new ProcessRunner(), DefaultToolLocator.Instance) { ChecksAuthority = false }.RunAsync(path, null, CancellationToken.None);
        }

        await Check(_microsoft);
        Assert.Contains("Contoso", (await Assert.ThrowsAsync<DownloadException>(() => Check(other))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Sources_AreRemembered()
    {
        var file = Path.Combine(_root, "profil", "sources.json");
        var memory = new LanguageSourceMemory(file);
        Assert.Empty(memory.Read());
        var (first, second) = (Directory.CreateDirectory(Path.Combine(_root, "a")).FullName, Directory.CreateDirectory(Path.Combine(_root, "b")).FullName);
        memory.Remember(first);
        memory.Remember(second);
        memory.Remember(first);

        Assert.Equal([first, second], new LanguageSourceMemory(file).Read());
        Directory.Delete(first);
        Assert.Equal([second], memory.Read());
        Assert.True(memory.Forget(second));
        Assert.False(memory.Forget(second));
        File.WriteAllText(file, "{");
        Assert.Empty(memory.Read());
    }
}
