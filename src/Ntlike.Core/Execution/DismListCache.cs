using Ntlike.Core.Imaging;

namespace Ntlike.Core.Execution;

/// <summary>
/// Listes de DISM déjà lues dans une image que rien n'a changée depuis : deux opérations qui se suivent (inventaire, fonctions protégées) ne les
/// demandent qu'une fois. Une lecture qui échoue n'est pas gardée.
/// </summary>
internal sealed class DismListCache
{
    private readonly Dictionary<(string List, string? Path), object> _lists = [];

    public void Clear() => _lists.Clear();

    /// <summary>Le même service, qui garde ses listes ici ; tout le reste passe tel quel.</summary>
    public IDismService Over(IDismService dism) => new Reader(this, dism);

    private async Task<IReadOnlyList<T>> ReadAsync<T>(string list, DismImageRef image, Func<Task<IReadOnlyList<T>>> read)
    {
        var key = (list, image.Path is { } path ? LocalPathFileSystem.PathForThisComputer(path) : null);
        if (_lists.TryGetValue(key, out var known))
        {
            return (IReadOnlyList<T>)known;
        }

        var found = await read().ConfigureAwait(false);
        _lists[key] = found;
        return found;
    }

    private sealed class Reader(DismListCache cache, IDismService dism) : IDismService
    {
        public Task<IReadOnlyList<AppxPackageInfo>> GetProvisionedAppxAsync(DismImageRef image, CancellationToken cancellationToken = default) =>
            cache.ReadAsync("applications", image, () => dism.GetProvisionedAppxAsync(image, cancellationToken));

        public Task<IReadOnlyList<CapabilityInfo>> GetCapabilitiesAsync(DismImageRef image, CancellationToken cancellationToken = default) =>
            cache.ReadAsync("capacités", image, () => dism.GetCapabilitiesAsync(image, cancellationToken));

        public Task<IReadOnlyList<FeatureInfo>> GetFeaturesAsync(DismImageRef image, CancellationToken cancellationToken = default) =>
            cache.ReadAsync("fonctionnalités", image, () => dism.GetFeaturesAsync(image, cancellationToken));

        public Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(DismImageRef image, CancellationToken cancellationToken = default) => dism.GetPackagesAsync(image, cancellationToken);

        public Task<IReadOnlyList<DriverInfo>> GetDriversAsync(DismImageRef image, bool includeInbox = false, CancellationToken cancellationToken = default) =>
            dism.GetDriversAsync(image, includeInbox, cancellationToken);

        public Task<IReadOnlyList<WimImageInfo>> GetImageInfoAsync(string imageFile, CancellationToken cancellationToken = default) => dism.GetImageInfoAsync(imageFile, cancellationToken);

        public Task<WimImageInfo> GetImageInfoAsync(string imageFile, int index, CancellationToken cancellationToken = default) => dism.GetImageInfoAsync(imageFile, index, cancellationToken);

        public Task<IReadOnlyList<MountedImageInfo>> GetMountedImagesAsync(CancellationToken cancellationToken = default) => dism.GetMountedImagesAsync(cancellationToken);

        public Task MountAsync(string imageFile, int index, string mountDirectory, bool readOnly, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
            dism.MountAsync(imageFile, index, mountDirectory, readOnly, progress, cancellationToken);

        public Task UnmountAsync(string mountDirectory, bool commit, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
            dism.UnmountAsync(mountDirectory, commit, progress, cancellationToken);

        public Task CommitAsync(string mountDirectory, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
            dism.CommitAsync(mountDirectory, progress, cancellationToken);

        public Task RemountAsync(string mountDirectory, CancellationToken cancellationToken = default) => dism.RemountAsync(mountDirectory, cancellationToken);

        public Task CleanupMountpointsAsync(CancellationToken cancellationToken = default) => dism.CleanupMountpointsAsync(cancellationToken);

        public Task<DismRunResult> RunAsync(string arguments, IProgress<double>? progress = null, IProgress<string>? output = null, CancellationToken cancellationToken = default) =>
            dism.RunAsync(arguments, progress, output, cancellationToken);
    }
}
