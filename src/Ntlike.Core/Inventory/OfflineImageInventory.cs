using Ntlike.Core.Execution;

namespace Ntlike.Core.Inventory;

/// <summary>Inventaire d'une image montée.</summary>
public sealed class OfflineImageInventory(IFileSystem files) : IImageInventory
{
    private readonly IFileSystem _files = files ?? throw new ArgumentNullException(nameof(files));

    public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) => Empty<ImageServiceInfo>();

    public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) => Empty<ImageTaskInfo>();

    public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) => Empty<ImageSystemAppInfo>();

    public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default) => Empty<ImageCbsPackageInfo>();

    public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) => Empty<ImageDriverInfo>();

    public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => Empty<ImageFileInfo>();

    public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => Task.FromResult(0L);

    public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default) => Task.FromResult<OfflineRegistryKey?>(null);

    private Task<IReadOnlyList<T>> Empty<T>()
    {
        _ = _files;
        return Task.FromResult<IReadOnlyList<T>>([]);
    }
}
