using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;

namespace Ntlike.App.Tests.ViewModels.Integrate;

/// <summary>
/// Exécute un test comme le ferait le fil de l'interface : les suites des opérations asynchrones y reviennent une par une, dans
/// l'ordre (sans contexte, elles s'exécuteraient en parallèle du test).
/// </summary>
internal static class UiThread
{
    public static void Run(Func<Task> test)
    {
        var previous = SynchronizationContext.Current;
        using var context = new QueueContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var task = test();
            task.ContinueWith(_ => context.Complete(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            context.Pump();
            if (task.Exception is { } failure)
            {
                ExceptionDispatchInfo.Capture(failure.InnerException ?? failure).Throw();
            }

            Assert.True(task.IsCompletedSuccessfully);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private sealed class QueueContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                _queue.Add((d, state));
            }
            catch (InvalidOperationException)
            {
                // Suite d'une analyse abandonnée, arrivée après la fin du test.
            }
        }

        public void Complete() => _queue.CompleteAdding();

        public void Pump()
        {
            foreach (var (callback, state) in _queue.GetConsumingEnumerable())
            {
                callback(state);
            }
        }

        public void Dispose() => _queue.Dispose();
    }
}

/// <summary>Hôte de test des pages « Intégrer » : fichiers en mémoire, DISM simulé, analyses sans délai.</summary>
internal sealed class IntegrateHost : IDisposable
{
    public const string PresetPath = @"D:\Presets\postes.ntlike.json";

    public const string MountDirectory = @"C:\NTLike\Mount\Browse";

    public const string MediaRoot = @"C:\NTLike\Media\Win11";

    public IntegrateHost(IPlanInputs? inputs = null, Action<IServiceCollection>? configure = null)
    {
        Inputs = inputs as InMemoryPlanInputs ?? new InMemoryPlanInputs();
        Host = new TestHost(services =>
        {
            services.AddSingleton<IDismService>(Dism);
            services.AddSingleton<IImageInventory>(Inventory);
            services.AddSingleton<IHostEnvironment>(Machine);
            services.AddSingleton<IFileSystem>(Files);
            services.AddSingleton(inputs ?? new DriveRootPlanInputs(Inputs));
            configure?.Invoke(services);
        });
    }

    public TestHost Host { get; }

    public FakeDismService Dism { get; } = new();

    /// <summary>Contenu de l'image lu sans DISM (pilotes fournis avec Windows).</summary>
    public FakeImageInventory Inventory { get; } = new();

    public FakeMachine Machine { get; } = new();

    public FakeFileSystem Files { get; } = new();

    public InMemoryPlanInputs Inputs { get; }

    public ProjectSession Session => Host.Session;

    public FakeDialogService Dialogs => Host.Dialogs;

    /// <summary>Ajoute des fichiers vides aux entrées.</summary>
    public IntegrateHost WithFiles(params string[] paths)
    {
        foreach (var path in paths)
        {
            Inputs.AddFile(path, 500L << 20);
        }

        return this;
    }

    /// <summary>Choisit une source et une édition, comme la page « Source ».</summary>
    public IntegrateHost WithEdition(ImageArchitecture architecture = ImageArchitecture.Amd64, int build = 26100)
    {
        var edition = new WimImageInfo { Index = 6, Name = "Windows 11 Professionnel", Architecture = architecture, Build = build, EditionId = "Professional" };
        Session.SourcePath = MediaRoot;
        Session.MediaRoot = MediaRoot;
        Session.InstallImagePath = MediaRoot + @"\sources\install.wim";
        Session.Editions.Add(edition);
        Session.SelectedEdition = edition;
        return this;
    }

    /// <summary>Monte l'édition choisie : les pages lisent alors le contenu de <see cref="Dism"/>.</summary>
    public IntegrateHost WithMountedImage()
    {
        if (Session.SelectedEdition is null)
        {
            WithEdition();
        }

        Session.Mounted = new MountedImageState(Session.InstallImagePath!, 6, MountDirectory, ReadOnly: true, Session.SelectedEdition);
        return this;
    }

    public T Page<T>()
        where T : PageViewModel => Host.Main.Pages.OfType<T>().Single();

    public void Dispose() => Host.Dispose();
}

/// <summary>Machine simulée : système et droits d'administrateur au choix.</summary>
internal sealed class FakeMachine : IHostEnvironment
{
    public bool IsWindows { get; set; } = true;

    public bool IsElevated { get; set; } = true;

    public string OsDescription => "Microsoft Windows 10.0.26100";

    public Architecture OsArchitecture => Architecture.X64;
}

/// <summary>
/// Entrées en mémoire où la racine d'un lecteur (<c>E:\</c>, une image ISO montée) est un dossier, comme sur un vrai disque :
/// <see cref="InMemoryPlanInputs"/> ne la reconnaît que sans son séparateur final.
/// </summary>
internal sealed class DriveRootPlanInputs(InMemoryPlanInputs files) : IPlanInputs
{
    public IReadOnlyList<Ntlike.Core.Languages.Sources.DiscFile>? ListImage(string path) => files.ListImage(path);

    public bool IsAvailable => files.IsAvailable;

    public bool FileExists(string path) => files.FileExists(path);

    public bool DirectoryExists(string path) => files.DirectoryExists(WithoutSeparator(path));

    public string? TryReadText(string path) => files.TryReadText(path);

    public byte[]? TryReadBytes(string path) => files.TryReadBytes(path);

    public long? GetFileSize(string path) => files.GetFileSize(path);

    public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse) =>
        files.EnumerateFiles(WithoutSeparator(directory), searchPattern, recurse);

    private static string WithoutSeparator(string path) => path is [_, ':', '\\'] ? path[..2] : path;
}

/// <summary>Entrées dont la lecture échoue ou se bloque (dossier réseau coupé…).</summary>
internal sealed class FaultyPlanInputs : IPlanInputs
{
    /// <summary>Appelé à chaque accès, avant de répondre.</summary>
    public Action? OnAccess { get; set; }

    public bool IsAvailable => true;

    public bool FileExists(string path)
    {
        OnAccess?.Invoke();
        return false;
    }

    public bool DirectoryExists(string path)
    {
        OnAccess?.Invoke();
        return true;
    }

    public string? TryReadText(string path) => null;

    public byte[]? TryReadBytes(string path) => null;

    public long? GetFileSize(string path) => null;

    public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse)
    {
        OnAccess?.Invoke();
        return [];
    }
}
