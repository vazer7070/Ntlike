using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;

namespace Ntlike.App.Services.Integrate;

/// <summary>
/// Entrées d'une analyse lancée depuis l'interface : chaque accès au disque vérifie l'annulation, et les recherches de
/// fichiers sont mémorisées (le même dossier est consulté pour chaque image ciblée).
/// </summary>
internal sealed class AnalysisInputs(IPlanInputs inner, CancellationToken cancellationToken) : IPlanInputs
{
    private readonly Dictionary<string, bool> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<string>> _listings = new(StringComparer.OrdinalIgnoreCase);

    public bool IsAvailable => inner.IsAvailable;

    public bool FileExists(string path) => Remember(_files, path, () => inner.FileExists(path));

    public bool DirectoryExists(string path) => Remember(_directories, path, () => inner.DirectoryExists(path));

    public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse) =>
        Remember(_listings, $"{directory}|{searchPattern}|{recurse}", () => inner.EnumerateFiles(directory, searchPattern, recurse));

    public string? TryReadText(string path)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return inner.TryReadText(path);
    }

    public byte[]? TryReadBytes(string path)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return inner.TryReadBytes(path);
    }

    public long? GetFileSize(string path)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return inner.GetFileSize(path);
    }

    public FileStamp? GetStamp(string path)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return inner.GetStamp(path);
    }

    public IReadOnlyList<DiscFile>? ListImage(string path)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return inner.ListImage(path);
    }

    public bool? WaitsForKey(string path)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return inner.WaitsForKey(path);
    }

    public MsiPackage? ReadMsi(string path)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return inner.ReadMsi(path);
    }

    public string? ReadAppName(string path)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return inner.ReadAppName(path);
    }

    public Guid? ReadImageId(string path)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return inner.ReadImageId(path);
    }

    public IReadOnlyList<WimImageInfo>? ReadEditions(string path)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return inner.ReadEditions(path);
    }

    public VolumeSpace? GetVolumeSpace(string path) => inner.GetVolumeSpace(path);

    private T Remember<T>(Dictionary<string, T> cache, string key, Func<T> read)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!cache.TryGetValue(key, out var value))
        {
            value = read();
            cache[key] = value;
        }

        return value;
    }
}
