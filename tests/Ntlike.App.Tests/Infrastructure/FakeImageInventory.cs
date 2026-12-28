using System.Collections.Concurrent;
using Ntlike.Core.Inventory;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>
/// Inventaire simulé d'une image montée : listes programmables, appels enregistrés (<see cref="Calls"/>), erreurs injectables
/// (<see cref="FailNext"/>). À enregistrer dans <see cref="TestHost"/> :
/// <c>new TestHost(s =&gt; s.AddSingleton&lt;IImageInventory&gt;(inventory))</c>.
/// </summary>
public sealed class FakeImageInventory : IImageInventory
{
    private readonly SortedDictionary<string, ImageFileInfo> _entries = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, OfflineRegistryKey> _keys = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, FakeImageInventory> _others = new(StringComparer.OrdinalIgnoreCase);

    public List<ImageServiceInfo> Services { get; } = new();

    public List<ImageTaskInfo> Tasks { get; } = new();

    public List<ImageSystemAppInfo> SystemApps { get; } = new();

    public List<ImageCbsPackageInfo> Packages { get; } = new();

    public List<ImageDriverInfo> Drivers { get; } = new();

    /// <summary>Base des pilotes de l'image ; null = aucune.</summary>
    public Core.Drivers.DriverDatabase? DriverDatabase { get; set; }

    /// <summary>Liens entre les éléments ; les services sont ceux de <see cref="Services"/>.</summary>
    public ImageDependencyFacts Dependencies { get; set; } = new();

    /// <summary>Appels reçus, sous la forme « Méthode racine argument ».</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>Exception levée par le prochain appel (puis remise à null).</summary>
    public Exception? FailNext { get; set; }

    /// <summary>Délai simulé de chaque appel (tests d'annulation et d'état occupé).</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>Ajoute un fichier de l'image et ses dossiers parents (chemin relatif à la racine).</summary>
    public FakeImageInventory AddFile(string relativePath, long size = 0)
    {
        AddParents(relativePath);
        _entries[relativePath] = new ImageFileInfo(relativePath) { SizeBytes = size, ModifiedAt = SampleDate };
        return this;
    }

    public FakeImageInventory AddFolder(string relativePath, bool isLink = false)
    {
        AddParents(relativePath);
        _entries[relativePath] = new ImageFileInfo(relativePath) { IsDirectory = true, IsLink = isLink, ModifiedAt = SampleDate };
        return this;
    }

    /// <summary>Ajoute une clé de registre « en ligne » (ex. <c>HKLM\SOFTWARE\Microsoft</c>) et l'inscrit dans ses clés parentes.</summary>
    public FakeImageInventory AddKey(string key, params OfflineRegistryValue[] values)
    {
        var existing = _keys.GetValueOrDefault(key);
        _keys[key] = new OfflineRegistryKey(key, existing?.SubKeys ?? [], [.. existing?.Values ?? [], .. values]);
        for (var child = key; child.LastIndexOf('\\') is > 0 and var separator; child = child[..separator])
        {
            var parent = child[..separator];
            var name = child[(separator + 1)..];
            var current = _keys.GetValueOrDefault(parent) ?? new OfflineRegistryKey(parent, [], []);
            if (!current.SubKeys.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                current = current with { SubKeys = [.. current.SubKeys.Append(name).Order(StringComparer.OrdinalIgnoreCase)] };
            }

            _keys[parent] = current;
        }

        return this;
    }

    /// <summary>Contenu d'un autre dossier que l'image (support d'installation…).</summary>
    public FakeImageInventory Under(string root)
    {
        if (!_others.TryGetValue(root, out var other))
        {
            _others.Add(root, other = new FakeImageInventory());
        }

        return other;
    }

    public Task<Core.Drivers.DriverDatabase?> ReadDriverDatabaseAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Run($"ReadDriverDatabase {imageRoot}", cancellationToken, () => DriverDatabase);

    public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Run($"GetServices {imageRoot}", cancellationToken, () => (IReadOnlyList<ImageServiceInfo>)Services.ToList());

    public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Run($"GetTasks {imageRoot}", cancellationToken, () => (IReadOnlyList<ImageTaskInfo>)Tasks.ToList());

    public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Run($"GetSystemApps {imageRoot}", cancellationToken, () => (IReadOnlyList<ImageSystemAppInfo>)SystemApps.ToList());

    public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Run($"GetPackages {imageRoot}", cancellationToken, () => (IReadOnlyList<ImageCbsPackageInfo>)Packages.ToList());

    public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Run($"GetDrivers {imageRoot}", cancellationToken, () => (IReadOnlyList<ImageDriverInfo>)Drivers.ToList());

    public Task<ImageDependencyFacts> ReadDependenciesAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Run($"ReadDependencies {imageRoot}", cancellationToken, () => Dependencies with { Services = Services.ToList() });

    public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) =>
        _others.TryGetValue(imageRoot, out var other) ? other.ListFolderAsync(imageRoot, relativePath, cancellationToken) : Run($"ListFolder {imageRoot} {relativePath}", cancellationToken, () =>
        {
            var folder = relativePath.Trim('\\');
            if (folder.Length > 0 && !(_entries.TryGetValue(folder, out var entry) && entry.IsDirectory))
            {
                throw new DirectoryNotFoundException($"Dossier introuvable : {folder}");
            }

            return (IReadOnlyList<ImageFileInfo>)_entries.Values
                .Where(e => string.Equals(WinPath.GetDirectoryName(e.RelativePath) ?? string.Empty, folder, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(e => e.IsDirectory)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        });

    public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) =>
        Run($"Measure {imageRoot} {relativePath}", cancellationToken, () =>
        {
            var path = relativePath.Trim('\\');
            return _entries.Values
                .Where(e => path.Length == 0 || string.Equals(e.RelativePath, path, StringComparison.OrdinalIgnoreCase)
                    || e.RelativePath.StartsWith(path + @"\", StringComparison.OrdinalIgnoreCase))
                .Sum(e => e.SizeBytes ?? 0);
        });

    public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default) =>
        Run($"ReadRegistryKey {imageRoot} {key}", cancellationToken, () => _keys.GetValueOrDefault(key.TrimEnd('\\')));

    private static DateTimeOffset SampleDate { get; } = new(2024, 9, 6, 5, 12, 0, TimeSpan.Zero);

    private void AddParents(string relativePath)
    {
        for (var folder = WinPath.GetDirectoryName(relativePath); !string.IsNullOrEmpty(folder); folder = WinPath.GetDirectoryName(folder))
        {
            _entries.TryAdd(folder, new ImageFileInfo(folder) { IsDirectory = true, ModifiedAt = SampleDate });
        }
    }

    private async Task<T> Run<T>(string call, CancellationToken cancellationToken, Func<T> result)
    {
        Calls.Enqueue(call);
        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (FailNext is { } failure)
        {
            FailNext = null;
            throw failure;
        }

        return result();
    }
}
