using System.Globalization;
using System.Text;
using Ntlike.Core.Compose;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Downloads;
using Ntlike.Core.Tests.Downloads.Updates;
using Ntlike.Core.Tests.Trials;
using Ntlike.Core.Trials;
using Ntlike.Core.Updates;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Compose;

/// <summary>
/// Microsoft et l'ordinateur d'une composition : catalogue des supports et catalogue Microsoft Update servis par de faux serveurs, DISM et scripts
/// joués sur de vrais fichiers, dans un vrai dossier.
/// </summary>
internal sealed class ComposeWorld : IAsyncDisposable, IServiceProvider
{
    public const string First = "26200.8000", Second = "26200.8037", Third = "26200.8117";

    private readonly DownloadSandbox _sandbox = new();
    private readonly HttpClient _client;

    public ComposeWorld()
    {
        _client = Server.CreateMirror(followRedirects: true);
        Workspace = _sandbox.At("travail");
        Directory.CreateDirectory(Workspace);
        PublishMedia(First);
        PublishCumulative(1, Second, 5100001, "11/10/2026");
    }

    public TestHttpServer Server { get; } = new();

    public CatalogSite Site { get; } = new();

    public FakeWindowsTools Tools { get; } = new();

    public FakeTrialHost Trials { get; } = new() { States = [TrialSamples.Over] };

    public FakeDiskReader Disk { get; } = new();

    public ManualTime Time { get; } = new();

    public string Workspace { get; }

    public string? Blocker { get; set; }

    public string At(string name) => _sandbox.At(name);

    public string Output(string name) => Path.Combine(Workspace, "Output", name);

    public string Kept => Output("Windows 11 Pro 25H2 fr-FR.iso");

    public static Composition Sample(Func<Composition, Composition>? change = null)
    {
        var composition = new Composition { Version = "25H2", Editions = ["Professional"], Languages = ["fr-FR"] };
        composition = change?.Invoke(composition) ?? composition;
        return composition.Name.Length > 0 ? composition : composition with { Name = composition.SuggestName() };
    }

    /// <summary>Microsoft publie un support de ce build.</summary>
    public void PublishMedia(string build, string language = "fr-fr", bool alone = true)
    {
        var content = FakeWindowsTools.Esd(build, language[..3] + language[3..].ToUpperInvariant(), "Core", "Professional");
        var name = $"{build}.261011-1601.25h2_ge_release_svc_refresh_CLIENTCONSUMER_RET_x64FRE_{language}.esd";
        if (alone)
        {
            _files.Clear();
        }

        _files.AddRange(new[] { "Core", "Professional" }.Select(e => SampleCatalogs.File(name, language, e, "x64", DownloadSandbox.Sha256(content), size: content.Length)));
        Server.Files["/win11.xml"] = new ServedFile { Content = Encoding.UTF8.GetBytes(SampleCatalogs.Wrap([.. _files])) };
        Server.Files[TestHttpServer.PathOf("http://dl.delivery.mp.microsoft.com/filestreamingservice/files/2752553b-abca-4e7e-8810-42593139dcfe/" + name)] = new ServedFile { Content = content };
        MediaAddress = "/dl.delivery.mp.microsoft.com/filestreamingservice/files/2752553b-abca-4e7e-8810-42593139dcfe/" + name;
    }

    private readonly List<string> _files = [];

    public string MediaAddress { get; private set; } = string.Empty;

    /// <summary>Microsoft publie une mise à jour cumulative.</summary>
    public void PublishCumulative(int id, string build, int kb, string date) => Site.Updates.Add(
        new SiteUpdate(CatalogSite.Id(id), $"2026-{date.Split('/')[0]} Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB{kb}) ({build})", date)
        {
            Size = 4000,
            Files = [(string.Create(CultureInfo.InvariantCulture, $"windows11.0-kb{kb}-x64_{id:d40}.msu"), FakeWindowsTools.CumulativeFile(build))],
        });

    public Composer CreateComposer(Func<ComposeServices, ComposeServices>? change = null)
    {
        var files = LocalPathFileSystem.ForThisComputer();
        var downloader = new FileDownloader(_client, new FileDownloaderOptions { RetryDelays = [] });
        var http = Site.CreateDownloader();
        var catalog = Site.CreateCatalog(_sandbox.At("cache"), Time);
        var trialTime = new ManualTime();
        var services = new ComposeServices
        {
            Catalogs = new DownloadCatalogService(_client, Tools, _sandbox.At("catalogues"),
                new DownloadSources { Catalogs = [new MediaCatalogSource { Id = "current", Family = WindowsFamily.Windows11, Address = Server.Address + "/win11.xml" }] }, time: Time)
            {
                IsTrustedHost = a => a.StartsWith(Server.Address, StringComparison.Ordinal) || new Uri(a).Host.EndsWith(".microsoft.com", StringComparison.Ordinal),
            },
            LinuxCatalogs = new LinuxDownloadService(_client, _sandbox.At("linux"), null, Time, TimeSpan.Zero),
            Downloader = new ImageDownloader(downloader, new MediaPreparer(Tools)),
            Updates = catalog,
            OnlineUpdates = new OnlineUpdateResolver(catalog, http, Time),
            DriverPacks = new DriverPackResolver(new NoPacks(), new DriverPackStore(http, Tools, DefaultToolLocator.Instance)),
            LanguageFiles = new LanguageFileResolver(new LanguageFileStore(downloader, Tools) { ChecksAuthority = false }),
            Packages = new LinuxPackageIndexStore(_sandbox.At("paquets")),
            LinuxRoots = new LinuxRootReader(),
            Files = files,
            Processes = Tools,
            Tools = DefaultToolLocator.Instance,
            Dism = _ => Tools,
            Inventory = Tools,
            Registry = new InMemoryRegistryEditor(),
            Provider = this,
            TrialHost = Trials,
            Trials = new TrialRunner(Trials, Disk, files, new TrialStore(files))
            {
                Time = trialTime,
                Delay = (span, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    trialTime.Advance(span);
                    return Task.CompletedTask;
                },
            },
            Blocker = _ => Blocker,
            FreeSpace = _ => 500L << 30,
            LockFile = _sandbox.At("construction.lock"),
            Time = Time,
            BuildsOnWindows = true,
            Inputs = _ => new LocalInputs(),
        };
        return new Composer(change?.Invoke(services) ?? services, Workspace);
    }

    /// <summary>Garde la composition, puis la construit.</summary>
    public Task<CompositionOutcome> BuildAsync(Composition composition, ComposeOptions? options = null, CancellationToken cancellationToken = default)
    {
        var composer = CreateComposer();
        composer.Store.Save(composition);
        return composer.BuildAsync(composition, SecretResolver.Basic, options, cancellationToken);
    }

    /// <summary>Identités des paquets de l'édition gardée.</summary>
    public async Task<IReadOnlyList<string>> PackagesAsync(string image, int index = 1)
    {
        var updates = await WindowsImageReader.ReadUpdatesAsync(image, index, _sandbox.At("relecture"), Tools);
        return [.. updates!.Edition.Updates.Select(u => u.Identity)];
    }

    public object? GetService(Type serviceType) => serviceType == typeof(IImageInventory) ? Tools : serviceType == typeof(IRegistryEditor) ? new InMemoryRegistryEditor() : null;

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        Site.Dispose();
        await Server.DisposeAsync();
        _sandbox.Dispose();
    }

    /// <summary>Un plan écrit « \tmp\… », même joué sous Linux.</summary>
    private sealed class LocalInputs : IPlanInputs
    {
        private static readonly PhysicalPlanInputs Inner = PhysicalPlanInputs.Instance;

        public bool IsAvailable => true;

        public bool FileExists(string path) => Inner.FileExists(Local(path));

        public bool DirectoryExists(string path) => Inner.DirectoryExists(Local(path));

        public string? TryReadText(string path) => Inner.TryReadText(Local(path));

        public byte[]? TryReadBytes(string path) => Inner.TryReadBytes(Local(path));

        public long? GetFileSize(string path) => Inner.GetFileSize(Local(path));

        public FileStamp? GetStamp(string path) => ((IPlanInputs)Inner).GetStamp(Local(path));

        public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => Inner.EnumerateFiles(Local(directory), searchPattern, recurse);

        public IReadOnlyList<Ntlike.Core.Languages.Sources.DiscFile>? ListImage(string path) => ((IPlanInputs)Inner).ListImage(Local(path));

        private static string Local(string path) => LocalPathFileSystem.PathForThisComputer(path);
    }

    private sealed class NoPacks : IDriverPackCatalog
    {
        public Task<DriverPackCatalog> LoadAsync(DriverPackRead read = DriverPackRead.Normal, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
