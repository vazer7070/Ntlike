using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.ViewModels.Deploy;

/// <summary>Hôte de test des pages « WDS » et « Kit réseau » : tout est en mémoire.</summary>
internal sealed class WdsHost : IDisposable
{
    public const string PresetPath = @"D:\Presets\postes.ntlike.json";
    public const string Share = @"C:\NTLike\Output\NetworkKit\Share";
    public const string BuiltImage = @"C:\NTLike\Media\sources\install.wim";

    public WdsHost(Preset? preset = null, bool isWindows = true, bool canProtect = true)
    {
        Host = new TestHost(services =>
        {
            services.AddSingleton<IWdsServerClient>(Server);
            services.AddSingleton<IProcessRunner>(Processes);
            services.AddSingleton<IFileSystem>(Files);
            services.AddSingleton<IDismService>(Dism);
            services.AddSingleton<IHostEnvironment>(new HostEnvironment(isWindows));
            services.AddSingleton<IShellService>(Shell);
            services.AddSingleton<ISecretProtector>(new ReversingProtector(canProtect));
        });
        Host.Session.LoadPreset(preset ?? new Preset(), PresetPath);
        Host.Session.Settings.WorkspaceRoot = @"C:\NTLike";
    }

    public TestHost Host { get; }

    public FakeWdsServer Server { get; } = new();

    public FakeProcessRunner Processes { get; } = new();

    public FakeFileSystem Files { get; } = new();

    public FakeDismService Dism { get; } = new();

    public RecordingFolders Shell { get; } = new();

    public ProjectSession Session => Host.Session;

    public FakeDialogService Dialogs => Host.Dialogs;

    public WdsOptions Wds => Host.Session.Preset.Deployment.Wds;

    public NetworkDeployOptions Kit => Host.Session.Preset.Deployment.Network;

    public WdsNetworkKitPlans Plans => Host.Get<WdsNetworkKitPlans>();

    public WdsViewModel WdsPage => Host.Main.Pages.OfType<WdsViewModel>().Single();

    public NetworkKitViewModel KitPage => Host.Main.Pages.OfType<NetworkKitViewModel>().Single();

    /// <summary>Vérifie qu'une modification marque le projet comme modifié.</summary>
    public void AssertDirtyAfter(Action edit)
    {
        Session.LoadPreset(Session.Preset, PresetPath);
        Assert.False(Session.IsDirty);
        edit();
        Assert.True(Session.IsDirty);
    }

    public void Dispose() => Host.Dispose();

    private sealed class HostEnvironment(bool isWindows) : IHostEnvironment
    {
        public bool IsWindows => isWindows;

        public bool IsElevated => true;

        public string OsDescription => "Test";

        public Architecture OsArchitecture => Architecture.X64;
    }
}

/// <summary>Serveur WDS simulé.</summary>
internal sealed class FakeWdsServer : IWdsServerClient
{
    public WdsServerStatus Status { get; set; } = Ready();

    public Exception? Failure { get; set; }

    public string Output { get; set; } = string.Empty;

    public List<string?> Reads { get; } = [];

    public List<string> Commands { get; } = [];

    /// <summary>Retient la réponse jusqu'à l'annulation ou la fin de la tâche.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public static WdsServerStatus Ready() => new()
    {
        Computer = "SRV-WDS",
        System = "Windows Server 2022 Standard",
        Build = "20348.4529",
        Installed = true,
        Service = "Running",
        RootFolder = @"D:\RemoteInstall",
        ModuleAvailable = true,
        Groups = ["Postes", "Serveurs"],
        InstallImages = [new("Postes", "Windows 11", "install.wim", null, "10.0.26100.1", true)],
        BootImages = [new(null, "NTLike WinPE", "boot.wim", "x64", "10.0.26100.1", true)],
    };

    public async Task<WdsServerStatus> ReadStatusAsync(string? server, CancellationToken cancellationToken = default)
    {
        Reads.Add(server);
        await WaitAsync(cancellationToken);
        return Status;
    }

    public async Task<string> RunAsync(string? server, IReadOnlyList<string> commands, CancellationToken cancellationToken = default)
    {
        await WaitAsync(cancellationToken);
        Commands.AddRange(commands);
        return Output;
    }

    public async Task<bool> InstallRoleAsync(string? server, CancellationToken cancellationToken = default)
    {
        await WaitAsync(cancellationToken);
        Commands.Add("rôle");
        return true;
    }

    public async Task BlockHandsFreeAsync(string? server, CancellationToken cancellationToken = default)
    {
        await WaitAsync(cancellationToken);
        Commands.Add("bloquer");
    }

    public async Task ShareDhcpPortAsync(string? server, CancellationToken cancellationToken = default)
    {
        await WaitAsync(cancellationToken);
        Commands.Add("port DHCP");
    }

    private async Task WaitAsync(CancellationToken cancellationToken)
    {
        if (Gate is not null)
        {
            await Gate.Task.WaitAsync(cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (Failure is not null)
        {
            throw Failure;
        }
    }
}

internal sealed class ReversingProtector(bool isAvailable) : ISecretProtector
{
    public string Id => "test";

    public bool IsAvailable => isAvailable;

    public string Protect(string plainText) => new([.. plainText.Reverse()]);

    public string Unprotect(string payload) => Protect(payload);
}

internal sealed class RecordingFolders : IShellService
{
    public List<string> Folders { get; } = [];

    /// <summary>Échec de l'ouverture.</summary>
    public string? Failure { get; set; }

    public void OpenFolder(string path)
    {
        if (Failure is not null)
        {
            throw new InvalidOperationException(Failure);
        }

        Folders.Add(path);
    }

    public void ShowInFolder(string filePath)
    {
    }

    public void OpenFile(string path)
    {
    }

    public void OpenUrl(string url)
    {
    }
}
