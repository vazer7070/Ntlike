using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Downloads;

/// <summary>DISM simulé qui crée les fichiers qu'une vraie préparation produirait.</summary>
internal sealed class MediaDism : IDismService
{
    public List<string> Commands { get; } = [];

    /// <summary>Images du fichier <c>.esd</c>.</summary>
    public List<WimImageInfo> Images { get; } =
    [
        new() { Index = 1, Name = "Windows Setup Media", SizeBytes = 300 },
        new() { Index = 2, Name = "Microsoft Windows PE (x64)", SizeBytes = 200 },
        new() { Index = 3, Name = "Microsoft Windows Setup (x64)", SizeBytes = 250 },
        new() { Index = 4, Name = "Windows 11 Home", SizeBytes = 1600 },
        new() { Index = 5, Name = "Windows 11 Pro", SizeBytes = 1650 },
    ];

    /// <summary>Appelé avant chaque commande (numéro à partir de 1).</summary>
    public Action<int>? Before { get; set; }

    public Task<IReadOnlyList<WimImageInfo>> GetImageInfoAsync(string imageFile, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<WimImageInfo>>(Images);

    public async Task<DismRunResult> RunAsync(string arguments, IProgress<double>? progress = null, IProgress<string>? output = null, CancellationToken cancellationToken = default)
    {
        Commands.Add(arguments);
        await Task.Yield();
        var parts = CommandLine.Split(arguments);
        if (Option(parts, "/ApplyDir:") is { } folder)
        {
            Directory.CreateDirectory(Path.Combine(folder, "sources"));
            var setup = Path.Combine(folder, "setup.exe");
            await File.WriteAllTextAsync(setup, "x", CancellationToken.None);
            File.SetAttributes(setup, FileAttributes.ReadOnly);
        }

        if (Option(parts, "/DestinationImageFile:") is { } file)
        {
            await File.AppendAllTextAsync(file, "x", CancellationToken.None);
        }

        progress?.Report(50);
        Before?.Invoke(Commands.Count);
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(100);
        return new DismRunResult(0, string.Empty);
    }

    public Task<WimImageInfo> GetImageInfoAsync(string imageFile, int index, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<IReadOnlyList<MountedImageInfo>> GetMountedImagesAsync(CancellationToken cancellationToken = default) => throw Unexpected();

    public Task MountAsync(string imageFile, int index, string mountDirectory, bool readOnly, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task UnmountAsync(string mountDirectory, bool commit, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task CommitAsync(string mountDirectory, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task RemountAsync(string mountDirectory, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task CleanupMountpointsAsync(CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<IReadOnlyList<AppxPackageInfo>> GetProvisionedAppxAsync(DismImageRef image, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<IReadOnlyList<CapabilityInfo>> GetCapabilitiesAsync(DismImageRef image, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<IReadOnlyList<FeatureInfo>> GetFeaturesAsync(DismImageRef image, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(DismImageRef image, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<IReadOnlyList<DriverInfo>> GetDriversAsync(DismImageRef image, bool includeInbox = false, CancellationToken cancellationToken = default) => throw Unexpected();

    private static string? Option(IEnumerable<string> parts, string name) =>
        parts.FirstOrDefault(p => p.StartsWith(name, StringComparison.Ordinal))?[name.Length..].Trim('"');

    private static NotSupportedException Unexpected() => new("Appel DISM inattendu dans ce test.");
}
