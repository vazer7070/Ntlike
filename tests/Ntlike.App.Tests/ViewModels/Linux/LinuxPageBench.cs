using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>Application avec une image Linux en mémoire, des fichiers en mémoire et un chiffrement simulé.</summary>
internal sealed class LinuxPageBench : IDisposable
{
    public LinuxPageBench(Preset? preset = null, bool withImage = true, ILinuxRootReader? reader = null, bool canProtect = true)
    {
        Reader = reader ?? new FakeLinuxRootReader(_ => LinuxSystemSample.Create());
        Host = new TestHost(services =>
        {
            services.AddSingleton<IPlanInputs>(Inputs);
            services.AddSingleton(Reader);
            services.AddSingleton<ISecretProtector>(new Protector(canProtect));
        });
        Session.LoadPreset(preset ?? LinuxSystemSample.Preset(), @"C:\Presets\essai.ntlike.json");
        if (withImage)
        {
            Session.SourcePath = @"D:\ISO\ubuntu.iso";
            Session.LinuxImage = LinuxSystemSample.Image;
        }

        Session.IsDirty = false;
    }

    public TestHost Host { get; }

    public ILinuxRootReader Reader { get; }

    public InMemoryPlanInputs Inputs { get; } = new();

    public ProjectSession Session => Host.Session;

    public LinuxOptions Linux => Session.Preset.Linux;

    public async Task<T> OpenAsync<T>()
        where T : PageViewModel
    {
        var page = Host.Get<T>();
        if (page is AdditionPageViewModel additions)
        {
            additions.EditDelay = TimeSpan.Zero;
        }

        await page.OnActivatedAsync();
        return page;
    }

    /// <summary>Vrai si le preset a été modifié depuis le dernier appel.</summary>
    public bool TakeDirty()
    {
        var dirty = Session.IsDirty;
        Session.IsDirty = false;
        return dirty;
    }

    public void Dispose() => Host.Dispose();

    private sealed class Protector(bool isAvailable) : ISecretProtector
    {
        public string Id => "test";

        public bool IsAvailable => isAvailable;

        public string Protect(string plainText) => new(plainText.Reverse().ToArray());

        public string Unprotect(string payload) => new(payload.Reverse().ToArray());
    }
}
