using System.Reflection;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.ViewModels;
using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Gui.Tests.Journey;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests;

/// <summary>Le programme tel que <see cref="App"/> le compose, sans autre remplacement que ceux de <see cref="RealJourney"/>.</summary>
public class ProgramJourneyTests
{
    [Fact]
    public void The_program_builds_every_page()
    {
        using var bench = new ProgramBench();
        var pages = WpfHost.Run(() => bench.Services.GetServices<PageViewModel>().Select(p => p.GetType()).ToList());
        var known = typeof(PageViewModel).Assembly.GetTypes().Where(t => !t.IsAbstract && t.IsAssignableTo(typeof(PageViewModel))).ToList();
        Assert.Equal(known.OrderBy(t => t.Name, StringComparer.Ordinal), pages.OrderBy(t => t.Name, StringComparer.Ordinal));
    }

    /// <summary>La page « Télécharger » contre un serveur de cet ordinateur : liste, barre, préparation, image employée.</summary>
    [Fact]
    public void The_window_downloads_prepares_and_uses_an_image()
    {
        using var bench = new ProgramBench();
        var text = new StringWriter();
        var log = new JourneyLog(TextWriter.Synchronized(text));
        var window = WpfHost.Run(bench.Show);
        var user = new WindowUser(window.Dispatcher, () => window);
        log.Failed = _ => log.Evidence("page à cet instant", user.Texts().Take(40).Chunk(6).Select(c => string.Join(" / ", c)));
        using (var heart = new Heartbeat(window.Dispatcher, () => $"{user.Page}, {user.Action}", () => user.OwnTime))
        {
            var journey = new WindowJourney(user, log, new PlannedDialogs(log), heart, bench.Plan, new ImageFacts(), bench);
            new DownloadJourney(journey, user, log, bench.Publisher, bench.Plan.Window).Run(TimeSpan.FromMinutes(10));
        }

        Assert.True(log.Finish() == 0, text.ToString());
    }
}

/// <summary>Services du programme et fenêtre principale ; seul DISM est simulé.</summary>
internal sealed class ProgramBench : IJourneyMachine, IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ntlike-programme-").FullName;
    private readonly BindingErrorListener _bindings = WpfHost.Run(BindingErrorListener.Attach);

    public ProgramBench()
    {
        Plan = new UserPlan
        {
            Image = string.Empty,
            DriverFolder = string.Empty,
            File = string.Empty,
            Iso = string.Empty,
            StoppedIso = string.Empty,
            Preset = string.Empty,
            Workspace = Path.Combine(_folder, "espace"),
            FrozenAfter = Heartbeat.Stuck,
        };

        // Signature d'une image Windows, le reste au hasard.
        var content = new byte[3 << 20];
        new Random(1).NextBytes(content);
        "MSWIM\0\0\0"u8.CopyTo(content);
        content.AsSpan(72, 24).Clear();
        var esd = Path.Combine(_folder, "essai.esd");
        File.WriteAllBytes(esd, content);
        Publisher = new LocalPublisher(esd, bytesPerSecond: 1 << 20);
        Services = WpfHost.Run(() => App.CreateServices(services =>
        {
            RealJourney.Redirect(services, _folder, Plan, new PlannedDialogs(new JourneyLog(TextWriter.Null)), new RecordingShell(), Publisher);
            services.AddSingleton(MediaDism.Create());
        }));
    }

    public ServiceProvider Services { get; }

    public UserPlan Plan { get; }

    public LocalPublisher Publisher { get; }

    public IReadOnlyList<string> Opened => [];

    public Window Show()
    {
        var main = Services.GetRequiredService<MainViewModel>();
        var window = new MainWindow(Services.GetRequiredService<AppLifetime>()) { DataContext = main, ShowActivated = false };
        window.Show();
        _ = main.InitializeAsync();
        return window;
    }

    public bool FileExists(string path) => File.Exists(path);

    public string ReadText(string path) => File.ReadAllText(path);

    public IReadOnlyList<string> MountedImages() => [];

    public IReadOnlyList<string> LoadedHives() => [];

    public IReadOnlyList<string> RunningTools() => [];

    public IReadOnlyList<string> TakeErrors() => WpfHost.Run(_bindings.TakeErrors);

    public void Dispose()
    {
        WpfHost.Run(() =>
        {
            _bindings.Dispose();
            Services.Dispose();
        });
        TestFolder.Delete(_folder);
    }
}

/// <summary>DISM simulé : décrit l'image reçue et crée les fichiers que ses commandes laisseraient, sans hâte.</summary>
public class MediaDism : DispatchProxy
{
    internal static IDismService Create() => Create<IDismService, MediaDism>();

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
    {
        "GetImageInfoAsync" when args!.Length == 2 => Task.FromResult(Images((string)args[0]!)),
        "GetMountedImagesAsync" => Task.FromResult<IReadOnlyList<MountedImageInfo>>([]),
        "RunAsync" => RunAsync((string)args![0]!, (IProgress<double>?)args[1], (CancellationToken)args[3]!),
        _ => throw new NotSupportedException(targetMethod.Name),
    };

    private static IReadOnlyList<WimImageInfo> Images(string file)
    {
        return Path.GetExtension(file) == ".esd" && !Path.GetFileName(file).StartsWith("install", StringComparison.OrdinalIgnoreCase)
            ?
            [
                new() { Index = 1, Name = "Windows Setup Media", SizeBytes = 300 },
                new() { Index = 2, Name = "Microsoft Windows PE (x64)", SizeBytes = 200 },
                new() { Index = 3, Name = "Microsoft Windows Setup (x64)", SizeBytes = 250 },
                Home(4),
            ]
            : [Home(1)];
    }

    private static WimImageInfo Home(int index) =>
        new() { Index = index, Name = "Windows 11 Famille", EditionId = "Core", Architecture = ImageArchitecture.Amd64, Version = "10.0.26200.6584", SizeBytes = 1600 };

    private static async Task<DismRunResult> RunAsync(string arguments, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        for (var percent = 20; percent <= 100; percent += 20)
        {
            progress?.Report(percent);
            await Task.Delay(60, cancellationToken).ConfigureAwait(false);
        }

        foreach (var part in CommandLine.Split(arguments))
        {
            if (part.StartsWith("/ApplyDir:", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(Path.Combine(part["/ApplyDir:".Length..].Trim('"'), "sources"));
            }
            else if (part.StartsWith("/DestinationImageFile:", StringComparison.Ordinal))
            {
                await File.AppendAllTextAsync(part["/DestinationImageFile:".Length..].Trim('"'), "MSWIM\0\0\0", CancellationToken.None).ConfigureAwait(false);
            }
        }

        return new DismRunResult(0, string.Empty);
    }
}
