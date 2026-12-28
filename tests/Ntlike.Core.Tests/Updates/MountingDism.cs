using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Tests.Updates;

/// <summary>Compte les programmes lancés, vraiment exécutés.</summary>
internal sealed class Counter : IProcessRunner
{
    private readonly ProcessRunner _runner = new();
    private int _count;

    public int Count => _count;

    public Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _count);
        return _runner.RunAsync(request, outputLine, cancellationToken);
    }
}

/// <summary>DISM simulé qui ne sait que monter et démonter ; une édition montée contient un <c>Winre.wim</c>.</summary>
internal sealed class MountingDism : IDismService
{
    public List<string> Mounted { get; } = [];

    public int Unmounted { get; private set; }

    /// <summary>Fichier dont le montage échoue.</summary>
    public string? FailsOn { get; init; }

    public Task MountAsync(string imageFile, int index, string mountDirectory, bool readOnly, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var name = Path.GetFileName(imageFile);
        if (name == FailsOn)
        {
            throw new IOException("Montage refusé.");
        }

        Mounted.Add($"{name} #{index}{(readOnly ? " ro" : string.Empty)}");
        if (name == "install.wim")
        {
            RealFiles.Write(mountDirectory, @"Windows\System32\Recovery\Winre.wim", []);
        }

        return Task.CompletedTask;
    }

    public Task UnmountAsync(string mountDirectory, bool commit, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        Assert.False(commit);
        Unmounted++;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<WimImageInfo>> GetImageInfoAsync(string imageFile, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<WimImageInfo> GetImageInfoAsync(string imageFile, int index, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<IReadOnlyList<MountedImageInfo>> GetMountedImagesAsync(CancellationToken cancellationToken = default) => throw Unexpected();

    public Task CommitAsync(string mountDirectory, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task RemountAsync(string mountDirectory, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task CleanupMountpointsAsync(CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<IReadOnlyList<AppxPackageInfo>> GetProvisionedAppxAsync(DismImageRef image, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<IReadOnlyList<CapabilityInfo>> GetCapabilitiesAsync(DismImageRef image, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<IReadOnlyList<FeatureInfo>> GetFeaturesAsync(DismImageRef image, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(DismImageRef image, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<IReadOnlyList<DriverInfo>> GetDriversAsync(DismImageRef image, bool includeInbox = false, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<DismRunResult> RunAsync(string arguments, IProgress<double>? progress = null, IProgress<string>? output = null, CancellationToken cancellationToken = default) => throw Unexpected();

    private static NotSupportedException Unexpected() => new("Appel DISM inattendu dans ce test.");
}
