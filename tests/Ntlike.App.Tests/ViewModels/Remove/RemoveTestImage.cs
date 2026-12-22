using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Remove;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;

namespace Ntlike.App.Tests.ViewModels.Remove;

/// <summary>Application avec une image montée simulée et les ensembles de démonstration.</summary>
internal sealed class RemoveTestImage : IDisposable
{
    public const string MountDirectory = @"C:\NTLike\Mount\Browse";

    public RemoveTestImage(bool mounted = true, Action<IServiceCollection>? configure = null)
    {
        Host = new TestHost(services =>
        {
            services.AddSingleton<IDismService>(Dism);
            services.AddSingleton<IImageInventory>(Inventory);
            configure?.Invoke(services);
        });
        Host.Get<RemovalCatalogs>().Bundles = SampleBundles.Create();
        if (mounted)
        {
            Mount();
        }
    }

    public TestHost Host { get; }

    public FakeDismService Dism { get; } = new();

    public FakeImageInventory Inventory { get; } = new();

    public ProjectSession Session => Host.Session;

    public void Mount() => Session.Mounted = new MountedImageState(
        @"C:\Media\install.wim", 6, MountDirectory, ReadOnly: true, new WimImageInfo { Index = 6, Name = "Windows 11 Professionnel", Build = 26100 });

    public void Dispose() => Host.Dispose();

    public static AppxPackageInfo Appx(string name) => new() { DisplayName = name, Version = "1.0.0.0", PackageName = $"{name}_1.0.0.0_neutral_~_8wekyb3d8bbwe" };

    public static CapabilityInfo Capability(string name, InstallState state = InstallState.Installed) => new() { Name = name, State = state };

    public static FeatureInfo Feature(string name, FeatureState state = FeatureState.Enabled) => new() { Name = name, State = state };
}
