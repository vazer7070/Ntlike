using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.PostSetup;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.PostSetup;

/// <summary>Hôte de test des pages « Logiciels », « Post-installation » et « Commandes » : tout est en mémoire, sans délai.</summary>
internal sealed class PostSetupHost : IDisposable
{
    public const string PresetPath = @"D:\Presets\postes.ntlike.json";

    public PostSetupHost(Preset? preset = null, bool isWindows = true)
    {
        Host = new TestHost(services =>
        {
            services.AddSingleton<IPlanInputs>(Inputs);
            services.AddSingleton<ILocalFiles>(new InputFiles(Inputs, () => ReadFailure));
            services.AddSingleton<IProcessRunner>(Processes);
            services.AddSingleton<IFileSystem>(Files);
            services.AddSingleton<IDismService>(new FakeDismService());
            services.AddSingleton<IHostEnvironment>(new Environment(isWindows));
            services.AddSingleton<IShellService>(Shell);
        });
        Host.Session.LoadPreset(preset ?? new Preset(), PresetPath);
        Host.Session.Settings.WorkspaceRoot = @"C:\NTLike";
    }

    public TestHost Host { get; }

    public InMemoryPlanInputs Inputs { get; } = new();

    public FakeProcessRunner Processes { get; } = new();

    public FakeFileSystem Files { get; } = new();

    public RecordingShell Shell { get; } = new();

    /// <summary>Erreur levée par la prochaine lecture d'installateur.</summary>
    public Exception? ReadFailure { get; set; }

    public ProjectSession Session => Host.Session;

    public Preset Preset => Host.Session.Preset;

    public FakeDialogService Dialogs => Host.Dialogs;

    public T Page<T>()
        where T : PostSetupPageViewModel
    {
        var page = Host.Main.Pages.OfType<T>().Single();
        page.EditDelay = TimeSpan.Zero;
        return page;
    }

    /// <summary>Page affichée, contrôles terminés.</summary>
    public async Task<T> OpenAsync<T>()
        where T : PostSetupPageViewModel
    {
        var page = Page<T>();
        await page.OnActivatedAsync();
        await page.Check;
        return page;
    }

    public void Mount(string imageFile = @"C:\NTLike\Media\sources\install.wim", int index = 1) =>
        Session.Mounted = new MountedImageState(imageFile, index, @"C:\NTLike\Mount\Browse", ReadOnly: false, new WimImageInfo { Index = index, Build = 26100 });

    public void Dispose() => Host.Dispose();

    private sealed class InputFiles(InMemoryPlanInputs inputs, Func<Exception?> failure) : ILocalFiles
    {
        public Stream OpenRead(string path) => failure() is { } error
            ? throw error
            : new MemoryStream(inputs.TryReadBytes(path) ?? throw new FileNotFoundException("Fichier introuvable.", path));
    }

    private sealed class Environment(bool isWindows) : IHostEnvironment
    {
        public bool IsWindows => isWindows;

        public bool IsElevated => true;

        public string OsDescription => "Test";

        public Architecture OsArchitecture => Architecture.X64;
    }
}

internal sealed class RecordingShell : IShellService
{
    public List<string> Urls { get; } = new();

    public void OpenFolder(string path)
    {
    }

    public void ShowInFolder(string filePath)
    {
    }

    public void OpenFile(string path)
    {
    }

    public void OpenUrl(string url) => Urls.Add(url);
}
