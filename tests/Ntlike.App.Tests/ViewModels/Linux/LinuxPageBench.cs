using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.Core.Security;
using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>Page d'une image Linux dans l'application, avec l'image d'exemple ou sans.</summary>
internal sealed class LinuxPageBench<TPage> : IDisposable
    where TPage : AdditionPageViewModel
{
    private readonly TestHost _host;

    public LinuxPageBench(Func<LinuxTarget, ILinuxRoot?>? root = null)
    {
        Reader = new FakeLinuxRootReader(root ?? (_ => LinuxRootSamples.System()));
        _host = new TestHost(s =>
        {
            s.AddSingleton<ILinuxRootReader>(Reader);
            s.AddSingleton<ISecretProtector>(new ReversingProtector());
        });
        Load(_ => { });
        Page = _host.Get<TPage>();
        Page.EditDelay = TimeSpan.Zero;
    }

    public FakeLinuxRootReader Reader { get; }

    public TPage Page { get; }

    public ProjectSession Session => _host.Session;

    public Preset Preset => Session.Preset;

    public LinuxContents Contents => _host.Get<LinuxContents>();

    /// <summary>Ouvre un autre preset, comme le ferait l'utilisateur.</summary>
    public void Load(Action<Preset> configure)
    {
        var preset = new Preset { Name = "Postes", System = PresetSystem.Linux };
        configure(preset);
        Session.LoadPreset(preset, null);
    }

    public async Task OpenImageAsync(LinuxImageInfo? image = null)
    {
        Session.SourcePath = "/images/ubuntu.iso";
        Session.LinuxImage = image ?? LinuxSamples.UbuntuServer();
        await Page.OnActivatedAsync();
        await SettleAsync();
    }

    /// <summary>Attend les contrôles et les lectures en cours, puis ceux qu'ils ont lancés.</summary>
    public async Task SettleAsync()
    {
        for (var i = 0; i < 3; i++)
        {
            await Page.Inspection.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>La modification est écrite et le preset est à enregistrer.</summary>
    public void AssertWritten(Action edit)
    {
        Session.IsDirty = false;
        edit();
        Assert.True(Session.IsDirty);
    }

    public void Dispose() => _host.Dispose();

    private sealed class ReversingProtector : ISecretProtector
    {
        public string Id => "test";

        public bool IsAvailable => true;

        public string Protect(string plainText) => new(plainText.Reverse().ToArray());

        public string Unprotect(string payload) => Protect(payload);
    }
}
