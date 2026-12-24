using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.ViewModels.Desktop;

/// <summary>Application avec des fichiers en mémoire, un chiffrement simulé et, au choix, un support ouvert.</summary>
internal sealed class DesktopBench : IDisposable
{
    public const string MediaRoot = @"D:\Media";
    public const string Mount = @"D:\Mount";

    /// <summary>Dossier du preset.</summary>
    public const string Folder = @"C:\Presets";

    public DesktopBench(Preset? preset = null, bool canProtect = true)
    {
        Host = new TestHost(services =>
        {
            services.AddSingleton<IPlanInputs>(Inputs);
            services.AddSingleton<IImageInventory>(Inventory);
            services.AddSingleton<ISecretProtector>(new ReversingProtector(canProtect));
            services.AddSingleton<ILocalNetwork>(Computer);
        });
        Session.LoadPreset(preset ?? new Preset(), Folder + @"\essai.ntlike.json");
        Session.IsDirty = false;
    }

    public TestHost Host { get; }

    public InMemoryPlanInputs Inputs { get; } = new();

    public FakeImageInventory Inventory { get; } = new();

    /// <summary>Réglages réseau de l'ordinateur qui exécute NTLike.</summary>
    public FakeLocalNetwork Computer { get; } = new();

    public ProjectSession Session => Host.Session;

    public Preset Preset => Session.Preset;

    public Queue<string?> Files => Host.Dialogs.FilesToOpen;

    public Queue<string?> Folders => Host.Dialogs.FoldersToOpen;

    /// <summary>Affiche une page et attend ses examens.</summary>
    public async Task<T> OpenAsync<T>()
        where T : AdditionPageViewModel
    {
        var page = Host.Get<T>();
        page.EditDelay = TimeSpan.Zero;
        await page.OnActivatedAsync();
        await page.Inspection;
        return page;
    }

    public void OpenMedia()
    {
        Session.SourcePath = MediaRoot;
        Session.MediaRoot = MediaRoot;
    }

    public void MountImage() => Session.Mounted = new MountedImageState(
        MediaRoot + @"\sources\install.wim", 1, Mount, ReadOnly: true, new WimImageInfo { Index = 1, Name = "Windows 11 Pro", EditionId = "Professional", Build = 26100, Architecture = ImageArchitecture.Amd64 });

    /// <summary>Vrai si le preset a été modifié depuis le dernier appel.</summary>
    public bool TakeDirty()
    {
        var dirty = Session.IsDirty;
        Session.IsDirty = false;
        return dirty;
    }

    public void Dispose() => Host.Dispose();

    /// <summary>Réglages réseau choisis par le test.</summary>
    internal sealed class FakeLocalNetwork : ILocalNetwork
    {
        public List<NetworkAdapterAddition> Cards { get; } = [];

        public ProxyAddition? Proxy { get; set; }

        public List<NetworkDriveAddition> Drives { get; } = [];

        public IReadOnlyList<NetworkAdapterAddition> ReadCards() => Cards;

        public ProxyAddition? ReadProxy() => Proxy;

        public IReadOnlyList<NetworkDriveAddition> ReadDrives() => Drives;
    }

    /// <summary>« Chiffrement » lisible par les tests : le texte à l'envers.</summary>
    private sealed class ReversingProtector(bool isAvailable) : ISecretProtector
    {
        public string Id => "test";

        public bool IsAvailable => isAvailable;

        public string Protect(string plainText) => new(plainText.Reverse().ToArray());

        public string Unprotect(string payload) => new(payload.Reverse().ToArray());
    }
}
