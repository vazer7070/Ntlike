using Ntlike.Core.Drivers;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory.Hives;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Updates;

namespace Ntlike.Core.Inventory;

/// <summary>
/// Inventaire d'une image montée. Chaque appel ouvre les ruches et les fichiers dont il a besoin et les referme avant de rendre
/// son résultat : rien ne retient l'image au démontage.
/// </summary>
public sealed class OfflineImageInventory(IFileSystem files, ILiveHives? live = null) : IImageInventory
{
    private const string PackageManifests = @"Windows\servicing\Packages\";
    private const int KernelDriver = 0x1;
    private const int FileSystemDriver = 0x2;
    private const int RecognizerDriver = 0x8;
    private const int UserService = 0x40;

    private readonly IFileSystem _files = files ?? throw new ArgumentNullException(nameof(files));

    /// <exception cref="FileNotFoundException">L'image n'a pas de ruche SYSTEM.</exception>
    public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Run<IReadOnlyList<ImageServiceInfo>>(imageRoot, cancellationToken, image =>
        {
            image.Hives.Open(OfflineHiveKind.System);
            var services = new List<ImageServiceInfo>();
            foreach (var key in image.Hives.OpenControlSetKey("Services")?.EnumerateSubKeys() ?? [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ReadService(key, image.Texts) is { } service)
                {
                    services.Add(service);
                }
            }

            return [.. services.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)];
        });

    public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Run(imageRoot, cancellationToken, image => new ScheduledTaskReader(image.Files, image.Hives, image.Texts).Read(cancellationToken));

    public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Run(imageRoot, cancellationToken, image => new SystemAppReader(image.Files, image.Hives).Read(cancellationToken));

    /// <exception cref="FileNotFoundException">L'image n'a pas de ruche SOFTWARE.</exception>
    public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Run<IReadOnlyList<ImageCbsPackageInfo>>(imageRoot, cancellationToken, image =>
        {
            var packages = new List<ImageCbsPackageInfo>();
            foreach (var key in image.Hives.Open(OfflineHiveKind.Software).OpenKey(CbsPackages.RelativeKey)?.EnumerateSubKeys() ?? [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                packages.Add(new ImageCbsPackageInfo(key.Name)
                {
                    State = (int?)key.GetNumber("CurrentState"),
                    IsHidden = key.GetNumber(CbsPackages.VisibilityValue) is not (null or 1),
                    IsPermanent = key.SubKeyCount > 0 && key.OpenSubKey(CbsPackages.OwnersKey) is not null,
                    InstalledAt = ReadInstallTime(key),
                    Kb = ReadKb(image.Files, key.Name),
                });
            }

            return [.. packages.OrderBy(p => p.Identity, StringComparer.OrdinalIgnoreCase)];
        });

    public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Run(imageRoot, cancellationToken, image => new DriverStoreReader(image.Files, image.Hives).Read(cancellationToken));

    public Task<DriverDatabase?> ReadDriverDatabaseAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Run(imageRoot, cancellationToken, image => new DriverStoreReader(image.Files, image.Hives).ReadDatabase(cancellationToken));

    /// <inheritdoc />
    /// <remarks>Le contenu d'un lien n'est pas lu : la liste est vide.</remarks>
    /// <exception cref="DirectoryNotFoundException">Le dossier n'existe pas.</exception>
    /// <exception cref="ArgumentException">Le chemin sort de l'image.</exception>
    public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) =>
        Run<IReadOnlyList<ImageFileInfo>>(imageRoot, cancellationToken, image =>
        {
            var path = ImageFileTree.Normalize(relativePath);
            var folder = image.Files.FindDirectory(path) ?? throw new DirectoryNotFoundException($"Dossier introuvable : {path}");
            var entries = new List<ImageFileInfo>();
            foreach (var entry in image.Files.Enumerate(folder))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var isLink = ImageFileTree.IsLink(entry);
                entries.Add(new ImageFileInfo(path.Length == 0 ? entry.Name : path + "\\" + entry.Name)
                {
                    IsDirectory = (entry.Attributes & FileAttributes.Directory) != 0,
                    IsLink = isLink,
                    IsHidden = (entry.Attributes & FileAttributes.Hidden) != 0,
                    IsSystem = (entry.Attributes & FileAttributes.System) != 0,
                    SizeBytes = entry is FileInfo file && !isLink ? file.Length : null,
                    ModifiedAt = new DateTimeOffset(entry.LastWriteTimeUtc),
                });
            }

            return [.. entries.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)];
        });

    /// <inheritdoc />
    /// <remarks>Un fichier à plusieurs noms (liens physiques, nombreux dans <c>WinSxS</c>) compte pour chacun.</remarks>
    /// <exception cref="FileNotFoundException">Le chemin n'existe pas.</exception>
    /// <exception cref="ArgumentException">Le chemin sort de l'image.</exception>
    public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) =>
        Run(imageRoot, cancellationToken, image =>
        {
            var path = ImageFileTree.Normalize(relativePath);
            return image.Files.Measure(image.Files.Find(path) ?? throw new FileNotFoundException($"Fichier ou dossier introuvable : {path}"), cancellationToken);
        });

    /// <inheritdoc />
    /// <remarks>
    /// Racines : <c>HKLM</c> (SOFTWARE, SYSTEM, SAM, SECURITY, COMPONENTS, DRIVERS), <c>HKCR</c>, <c>HKU\.DEFAULT</c> et <c>HKCU</c>
    /// (utilisateur par défaut). <c>HKLM\SYSTEM\CurrentControlSet</c> désigne le jeu de contrôle démarré par l'image. Les données
    /// suivent la convention de <see cref="RegistryOperation.Data"/>.
    /// </remarks>
    public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default) =>
        Run(imageRoot, cancellationToken, image => image.Hives.Read(key));

    public Task<string?> ResolveTextAsync(string imageRoot, string text, CancellationToken cancellationToken = default) =>
        Run(imageRoot, cancellationToken, image => image.Texts.Resolve(text));

    public Task<IReadOnlyList<ImageHiveInfo>> GetHivesAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Run<IReadOnlyList<ImageHiveInfo>>(imageRoot, cancellationToken, image =>
        {
            var hives = new List<ImageHiveInfo>();
            foreach (var kind in Enum.GetValues<OfflineHiveKind>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = OfflineHives.RelativeHivePath(kind);
                if (image.Files.FindFile(path) is not { } file)
                {
                    continue;
                }

                var info = new ImageHiveInfo(kind, path) { SizeBytes = file.Length };
                try
                {
                    hives.Add(info with { State = image.Hives.Open(kind).State });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    hives.Add(info with { Error = ex.Message });
                }
            }

            return hives;
        });

    /// <inheritdoc />
    /// <remarks>Une ruche ou un manifeste illisible n'empêche pas la lecture du reste.</remarks>
    public async Task<ImageDependencyFacts> ReadDependenciesAsync(string imageRoot, CancellationToken cancellationToken = default)
    {
        var services = await TryAsync(GetServicesAsync(imageRoot, cancellationToken)).ConfigureAwait(false);
        var tasks = await TryAsync(GetTasksAsync(imageRoot, cancellationToken)).ConfigureAwait(false);
        return await Run(imageRoot, cancellationToken, image => new DependencyFactsReader(image.Files, image.Hives).Read(services, tasks, cancellationToken)).ConfigureAwait(false);

        static async Task<IReadOnlyList<T>> TryAsync<T>(Task<IReadOnlyList<T>> reading)
        {
            try
            {
                return await reading.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return [];
            }
        }
    }

    private static ImageServiceInfo? ReadService(RegistryHiveKey key, IndirectStringResolver texts)
    {
        // Une clé sans type (compteurs de performance de .NET, paramètres orphelins) n'est pas un service.
        if (key.GetNumber("Type") is not { } type)
        {
            return null;
        }

        var start = key.GetNumber("Start");
        var isDriver = (type & (KernelDriver | FileSystemDriver | RecognizerDriver)) != 0;
        return new ImageServiceInfo(key.Name)
        {
            DisplayName = texts.Resolve(key.GetString("DisplayName")),
            Description = texts.Resolve(key.GetString("Description")),
            StartMode = start switch
            {
                2 when !isDriver && key.GetNumber("DelayedAutostart") is > 0 => ServiceStartMode.AutomaticDelayed,
                <= 4 => (ServiceStartMode)start,
                _ => null,
            },
            Type = (int)type,
            IsDriver = isDriver,
            IsPerUser = !isDriver && (type & UserService) != 0,
            ImagePath = key.GetString("ImagePath"),
            ServiceDll = key.OpenSubKey("Parameters")?.GetString("ServiceDll") ?? key.GetString("ServiceDll"),
            Account = key.GetString("ObjectName"),
            Group = key.GetString("Group") is { Length: > 0 } group ? group : null,
            Dependencies = key.GetValue("DependOnService")?.AsStrings() ?? [],
            GroupDependencies = key.GetValue("DependOnGroup")?.AsStrings() ?? [],
            Owners = key.GetValue("Owners")?.AsStrings() ?? [],
            HasTriggers = key.OpenSubKey("TriggerInfo") is { SubKeyCount: > 0 },
        };
    }

    /// <summary>
    /// Article d'une mise à jour. Une mise à jour cumulative, .NET ou une pile de maintenance ne le porte pas dans son nom : seul son manifeste
    /// le donne. Les autres paquets, plusieurs milliers, ne sont pas ouverts.
    /// </summary>
    private static int? ReadKb(ImageFileTree files, string identity)
    {
        if (CbsIdentity.TryParse(identity) is not { IsUpdate: true } package)
        {
            return null;
        }

        try
        {
            if (files.FindFile(PackageManifests + identity + ".mum") is { } file)
            {
                using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (CbsManifest.TryRead(stream) is { } manifest)
                {
                    return manifest.Kb;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sans manifeste, il reste le numéro du nom.
        }

        return package.Kb;
    }

    private static DateTimeOffset? ReadInstallTime(RegistryHiveKey package)
    {
        if (package.GetNumber("InstallTimeHigh") is not { } high || package.GetNumber("InstallTimeLow") is not { } low)
        {
            return null;
        }

        var time = (long)((high << 32) | (low & uint.MaxValue));
        return time > 0 && time <= DateTimeOffset.MaxValue.ToFileTime() ? DateTimeOffset.FromFileTime(time).ToUniversalTime() : null;
    }

    private Task<T> Run<T>(string imageRoot, CancellationToken cancellationToken, Func<Image, T> read)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageRoot);
        return Task.Run(
            () =>
            {
                if (!_files.DirectoryExists(imageRoot))
                {
                    throw new DirectoryNotFoundException($"Dossier de montage introuvable : {imageRoot}");
                }

                using var image = new Image(imageRoot, live, cancellationToken);
                return read(image);
            },
            cancellationToken);
    }

    /// <summary>Ce qu'un appel ouvre dans l'image.</summary>
    private sealed class Image : IDisposable
    {
        private readonly Lazy<IndirectStringResolver> _texts;

        public Image(string root, ILiveHives? live, CancellationToken cancellationToken)
        {
            Files = new ImageFileTree(root);
            Hives = new ImageHives(Files, live is null ? null : path => live.Find(root, path), () => ImageTurn.Take(root, cancellationToken));
            _texts = new Lazy<IndirectStringResolver>(() => new IndirectStringResolver(Files, IndirectStringResolver.ReadLanguages(Hives)));
        }

        public ImageFileTree Files { get; }

        public ImageHives Hives { get; }

        public IndirectStringResolver Texts => _texts.Value;

        public void Dispose()
        {
            if (_texts.IsValueCreated)
            {
                _texts.Value.Dispose();
            }

            Hives.Dispose();
        }
    }
}
