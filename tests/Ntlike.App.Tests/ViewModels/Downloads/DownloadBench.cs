using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Source;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Downloads;

/// <summary>Fil d'interface simulé, avec les règles du répartiteur WPF : immédiat depuis ce fil, posté depuis un autre.</summary>
internal sealed class UiLoop : SynchronizationContext, IUiDispatcher
{
    private readonly BlockingCollection<Action> _work = new();
    private readonly int _thread = Environment.CurrentManagedThreadId;

    /// <summary>Exécute un test sur un fil d'interface.</summary>
    public static void Run(Func<UiLoop, Task> test)
    {
        var previous = Current;
        var loop = new UiLoop();
        SetSynchronizationContext(loop);
        try
        {
            var task = test(loop);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!task.IsCompleted)
            {
                Assert.True(DateTime.UtcNow < deadline, "Le test n'est pas terminé après 30 s.");
                if (loop._work.TryTake(out var action, 20))
                {
                    action();
                }
            }

            task.GetAwaiter().GetResult();
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }

    public static async Task UntilAsync(Func<bool> condition)
    {
        while (!condition())
        {
            await Task.Delay(5);
        }
    }

    public override void Post(SendOrPostCallback d, object? state) => _work.Add(() => d(state));

    public bool CheckAccess() => Environment.CurrentManagedThreadId == _thread;

    public void Post(Action action)
    {
        if (CheckAccess())
        {
            action();
        }
        else
        {
            _work.Add(action);
        }
    }

    public Task InvokeAsync(Action action)
    {
        if (CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Add(() =>
        {
            try
            {
                action();
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        return done.Task;
    }
}

/// <summary>Serveur simulé : fichiers en mémoire, avec reprise et retenue.</summary>
internal sealed class FakeFileServer : HttpMessageHandler
{
    public ConcurrentDictionary<string, byte[]> Files { get; } = new();

    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>Marque de version donnée aux fichiers.</summary>
    public string? Version { get; set; } = "\"v1\"";

    /// <summary>Coupe chaque fichier demandé en entier au milieu.</summary>
    public bool Cuts { get; set; }

    /// <summary>Retient les envois au milieu du fichier tant qu'il n'est pas relâché.</summary>
    public ManualResetEventSlim Gate { get; } = new(initialState: true);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var address = request.RequestUri!.AbsoluteUri;
        var from = (int)(request.Headers.Range?.Ranges.First().From ?? 0);
        Requests.Enqueue(from == 0 ? address : $"{address} @{from}");
        if (!Files.TryGetValue(address, out var content))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
        }

        var response = new HttpResponseMessage(from == 0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
        {
            RequestMessage = request,
            Content = Cuts && from == 0 ? new ByteArrayContent(content, 0, content.Length / 2) : new StreamContent(new GatedStream(content, from, Gate)),
        };
        response.Headers.ETag = Version is null ? null : new System.Net.Http.Headers.EntityTagHeaderValue(Version);
        response.Headers.AcceptRanges.Add("bytes");
        response.Content.Headers.ContentLength = content.Length - from;
        if (from > 0)
        {
            response.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(from, content.Length - 1, content.Length);
        }

        return Task.FromResult(response);
    }

    private sealed class GatedStream(byte[] content, int position, ManualResetEventSlim gate) : Stream
    {
        private int _position = position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_position >= content.Length / 2 && !gate.IsSet)
            {
                await Task.Delay(5, cancellationToken);
            }

            var end = _position < content.Length / 2 ? content.Length / 2 : content.Length;
            var count = Math.Min(buffer.Length, end - _position);
            content.AsSpan(_position, count).CopyTo(buffer.Span);
            _position += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>DISM simulé pour la préparation : crée les fichiers attendus, s'arrête au choix pendant une commande.</summary>
public class PreparationDism : DispatchProxy
{
    public List<string> Commands { get; } = [];

    /// <summary>Retient chaque commande jusqu'à son annulation.</summary>
    public bool Hangs { get; set; }

    internal static (IDismService Service, PreparationDism Control) Create()
    {
        var service = Create<IDismService, PreparationDism>();
        return (service, (PreparationDism)(object)service);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
    {
        "GetImageInfoAsync" when args!.Length == 2 => Task.FromResult<IReadOnlyList<WimImageInfo>>(
        [
            new() { Index = 1, Name = "Windows Setup Media", SizeBytes = 300 },
            new() { Index = 2, Name = "Microsoft Windows PE (x64)", SizeBytes = 200 },
            new() { Index = 3, Name = "Microsoft Windows Setup (x64)", SizeBytes = 250 },
            new() { Index = 4, Name = "Windows 11 Home", SizeBytes = 1600 },
        ]),
        "RunAsync" => RunAsync((string)args![0]!, (IProgress<double>?)args[1], (CancellationToken)args[3]!),
        _ => throw new NotSupportedException(targetMethod.Name),
    };

    private async Task<DismRunResult> RunAsync(string arguments, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        Commands.Add(arguments);
        progress?.Report(50);
        if (Hangs)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        foreach (var part in Ntlike.Core.Utilities.CommandLine.Split(arguments))
        {
            if (part.StartsWith("/ApplyDir:", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(Path.Combine(part["/ApplyDir:".Length..].Trim('"'), "sources"));
            }
            else if (part.StartsWith("/DestinationImageFile:", StringComparison.Ordinal))
            {
                await File.AppendAllTextAsync(part["/DestinationImageFile:".Length..].Trim('"'), "x", CancellationToken.None);
            }
        }

        return new DismRunResult(0, string.Empty);
    }
}

internal sealed class FakeSleepBlocker : ISleepBlocker, IDisposable
{
    public int Active { get; private set; }

    public int Count { get; private set; }

    public IDisposable Begin()
    {
        Active++;
        Count++;
        return this;
    }

    public void Dispose() => Active--;
}

/// <summary>Application complète, bibliothèque dans un dossier temporaire, serveur et DISM simulés.</summary>
internal sealed class DownloadBench : IDisposable
{
    private readonly bool _ownsFolder;
    private readonly HttpClient _client;

    public DownloadBench(UiLoop loop, string? folder = null, IReadOnlyList<TimeSpan>? retryDelays = null)
    {
        _ownsFolder = folder is null;
        Folder = folder ?? Directory.CreateTempSubdirectory("ntlike-dl-").FullName;
        _client = DownloadHttp.Configure(new HttpClient(Server, disposeHandler: false));
        var (dism, control) = PreparationDism.Create();
        Preparation = control;
        Source = new SourceTestBench(services =>
        {
            services.AddSingleton<IUiDispatcher>(loop);
            services.AddSingleton<ISleepBlocker>(Sleep);
            services.AddSingleton<IDownloadCatalogs>(Catalogs);
            services.AddSingleton<ILinuxCatalogs>(Linux);
            services.AddSingleton(new ImageDownloader(
                new FileDownloader(_client, new FileDownloaderOptions { RetryDelays = retryDelays ?? [], ProgressInterval = TimeSpan.Zero, FreeSpace = static _ => null }),
                new MediaPreparer(dism)));
        });
        Source.Host.Get<AppSettings>().ImagesFolder = Folder;
        Page.Choice.PreferredLanguage = "fr-FR";
    }

    public string Folder { get; }

    public SourceTestBench Source { get; }

    public FakeFileServer Server { get; } = new();

    public FakeDownloadCatalogs Catalogs { get; } = new();

    public FakeLinuxCatalogs Linux { get; } = new();

    public FakeSleepBlocker Sleep { get; } = new();

    public PreparationDism Preparation { get; }

    public DownloadQueue Queue => Source.Host.Get<DownloadQueue>();

    public DownloadViewModel Page => Source.Host.Get<DownloadViewModel>();

    public string LogText => Source.LogText;

    public string At(string name) => Path.Combine(Folder, name);

    public IReadOnlyList<string> FileNames => Directory.EnumerateFileSystemEntries(Folder).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal).ToList();

    /// <summary>Contenu portant la signature d'une image ISO.</summary>
    public static byte[] Iso(int seed = 1)
    {
        var bytes = new byte[200_000];
        new Random(seed).NextBytes(bytes);
        "\u0001CD001"u8.CopyTo(bytes.AsSpan(0x8000));
        return bytes;
    }

    /// <summary>Met une ISO sur le serveur et rend son adresse.</summary>
    public string Serve(string name, int seed = 1)
    {
        var address = "https://dl.example/" + name;
        Server.Files[address] = Iso(seed);
        return address;
    }

    /// <summary>Met un fichier de l'outil de création de support sur le serveur.</summary>
    public DownloadableImage ServeEsd()
    {
        var content = Iso();
        "MSWIM\0\0\0"u8.CopyTo(content);
        content.AsSpan(72, 24).Clear();
        var image = FakeDownloadCatalogs.Image("26H2", "26300.1234", "fr-FR", DownloadEditionFamily.Consumer) with
        {
            Size = content.Length,
            Sha1 = Convert.ToHexStringLower(SHA1.HashData(content)),
        };
        Server.Files[image.Address!] = content;
        Catalogs.Images.RemoveAll(i => i.Id == image.Id);
        Catalogs.Images.Insert(0, image);
        return image;
    }

    public void Dispose()
    {
        Source.Dispose();
        _client.Dispose();
        Server.Dispose();
        if (_ownsFolder)
        {
            TestFolder.Delete(Folder);
        }
    }
}
