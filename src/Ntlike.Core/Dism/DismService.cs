using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Dism;

/// <summary>
/// Implémentation de <see cref="IDismService"/> via dism.exe (<c>/English</c>) et analyse de sa sortie.
/// MODULE : Image (DISM). Stub du squelette : à implémenter.
/// </summary>
public sealed class DismService : IDismService
{
    private readonly IProcessRunner _runner;
    private readonly string _dismPath;

    public DismService(IProcessRunner runner, string dismPath = "dism.exe")
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _dismPath = dismPath;
    }

    public Task<IReadOnlyList<WimImageInfo>> GetImageInfoAsync(string imageFile, CancellationToken cancellationToken = default) => throw new NotImplementedException();

    public Task<WimImageInfo> GetImageInfoAsync(string imageFile, int index, CancellationToken cancellationToken = default) => throw new NotImplementedException();

    public Task<IReadOnlyList<MountedImageInfo>> GetMountedImagesAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();

    public Task MountAsync(string imageFile, int index, string mountDirectory, bool readOnly, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();

    public Task UnmountAsync(string mountDirectory, bool commit, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();

    public Task CommitAsync(string mountDirectory, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();

    public Task RemountAsync(string mountDirectory, CancellationToken cancellationToken = default) => throw new NotImplementedException();

    public Task CleanupMountpointsAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();

    public Task<IReadOnlyList<AppxPackageInfo>> GetProvisionedAppxAsync(DismImageRef image, CancellationToken cancellationToken = default) => throw new NotImplementedException();

    public Task<IReadOnlyList<CapabilityInfo>> GetCapabilitiesAsync(DismImageRef image, CancellationToken cancellationToken = default) => throw new NotImplementedException();

    public Task<IReadOnlyList<FeatureInfo>> GetFeaturesAsync(DismImageRef image, CancellationToken cancellationToken = default) => throw new NotImplementedException();

    public Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(DismImageRef image, CancellationToken cancellationToken = default) => throw new NotImplementedException();

    public Task<IReadOnlyList<DriverInfo>> GetDriversAsync(DismImageRef image, bool includeInbox = false, CancellationToken cancellationToken = default) => throw new NotImplementedException();

    public Task<DismRunResult> RunAsync(string arguments, IProgress<double>? progress = null, IProgress<string>? output = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
}
