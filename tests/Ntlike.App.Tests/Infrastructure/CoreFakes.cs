using System.Collections.Concurrent;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>
/// DISM simulé pour les tests de l'interface : résultats programmables par fichier image ou image montée,
/// appels enregistrés (<see cref="Calls"/>), erreurs injectables (<see cref="FailNext"/>).
/// À enregistrer dans <see cref="TestHost"/> : <c>new TestHost(s =&gt; s.AddSingleton&lt;IDismService&gt;(dism))</c>.
/// </summary>
public sealed class FakeDismService : IDismService
{
    /// <summary>Éditions par fichier image (clé insensible à la casse).</summary>
    public Dictionary<string, List<WimImageInfo>> Images { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<MountedImageInfo> Mounted { get; } = new();

    public List<AppxPackageInfo> Appx { get; } = new();

    public List<CapabilityInfo> Capabilities { get; } = new();

    public List<FeatureInfo> Features { get; } = new();

    public List<PackageInfo> Packages { get; } = new();

    public List<DriverInfo> Drivers { get; } = new();

    /// <summary>Effet des commandes de <see cref="RunAsync"/> (fichiers écrits).</summary>
    public Action<string>? OnRun { get; set; }

    /// <summary>Texte affiché par les commandes de <see cref="RunAsync"/>.</summary>
    public string RunOutput { get; set; } = string.Empty;

    /// <summary>Appels reçus, sous la forme « Méthode argument... ».</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>Exception levée par le prochain appel (puis remise à null).</summary>
    public Exception? FailNext { get; set; }

    /// <summary>Délai simulé de chaque appel (tests d'annulation et d'état occupé).</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>Retient chaque appel jusqu'à la fin de cette tâche.</summary>
    public Task? Hold { get; set; }

    public Task<IReadOnlyList<WimImageInfo>> GetImageInfoAsync(string imageFile, CancellationToken cancellationToken = default) =>
        Run($"GetImageInfo {imageFile}", cancellationToken, () =>
            (IReadOnlyList<WimImageInfo>)(Images.TryGetValue(imageFile, out var list)
                ? list.ToList()
                : throw new DismException($"Fichier image introuvable : {imageFile}", 2, "0x80070002", string.Empty)));

    public Task<WimImageInfo> GetImageInfoAsync(string imageFile, int index, CancellationToken cancellationToken = default) =>
        Run($"GetImageInfo {imageFile} {index}", cancellationToken, () =>
            Images.TryGetValue(imageFile, out var list) && list.FirstOrDefault(i => i.Index == index) is { } info
                ? info
                : throw new DismException($"Index {index} introuvable dans {imageFile}", 87, "87", string.Empty));

    public Task<IReadOnlyList<MountedImageInfo>> GetMountedImagesAsync(CancellationToken cancellationToken = default) =>
        Run("GetMountedImages", cancellationToken, () => (IReadOnlyList<MountedImageInfo>)Mounted.ToList());

    public Task MountAsync(string imageFile, int index, string mountDirectory, bool readOnly, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) =>
        Run($"Mount {imageFile} {index} {mountDirectory} readOnly={readOnly}", cancellationToken, () =>
        {
            progress?.Report(100);
            Mounted.Add(new MountedImageInfo { ImageFile = imageFile, Index = index, MountDir = mountDirectory, ReadWrite = !readOnly, Status = "Ok" });
            return true;
        });

    public Task UnmountAsync(string mountDirectory, bool commit, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        Run($"Unmount {mountDirectory} commit={commit}", cancellationToken, () =>
        {
            progress?.Report(100);
            Mounted.RemoveAll(m => string.Equals(m.MountDir, mountDirectory, StringComparison.OrdinalIgnoreCase));
            return true;
        });

    public Task CommitAsync(string mountDirectory, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        Run($"Commit {mountDirectory}", cancellationToken, () => true);

    public Task RemountAsync(string mountDirectory, CancellationToken cancellationToken = default) =>
        Run($"Remount {mountDirectory}", cancellationToken, () => true);

    public Task CleanupMountpointsAsync(CancellationToken cancellationToken = default) =>
        Run("CleanupMountpoints", cancellationToken, () => true);

    public Task<IReadOnlyList<AppxPackageInfo>> GetProvisionedAppxAsync(DismImageRef image, CancellationToken cancellationToken = default) =>
        Run($"GetProvisionedAppx {image.Path}", cancellationToken, () => (IReadOnlyList<AppxPackageInfo>)Appx.ToList());

    public Task<IReadOnlyList<CapabilityInfo>> GetCapabilitiesAsync(DismImageRef image, CancellationToken cancellationToken = default) =>
        Run($"GetCapabilities {image.Path}", cancellationToken, () => (IReadOnlyList<CapabilityInfo>)Capabilities.ToList());

    public Task<IReadOnlyList<FeatureInfo>> GetFeaturesAsync(DismImageRef image, CancellationToken cancellationToken = default) =>
        Run($"GetFeatures {image.Path}", cancellationToken, () => (IReadOnlyList<FeatureInfo>)Features.ToList());

    public Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(DismImageRef image, CancellationToken cancellationToken = default) =>
        Run($"GetPackages {image.Path}", cancellationToken, () => (IReadOnlyList<PackageInfo>)Packages.ToList());

    public Task<IReadOnlyList<DriverInfo>> GetDriversAsync(DismImageRef image, bool includeInbox = false, CancellationToken cancellationToken = default) =>
        Run($"GetDrivers {image.Path} inbox={includeInbox}", cancellationToken, () => (IReadOnlyList<DriverInfo>)Drivers.ToList());

    public Task<DismRunResult> RunAsync(string arguments, IProgress<double>? progress = null, IProgress<string>? output = null,
        CancellationToken cancellationToken = default) =>
        Run($"Run {arguments}", cancellationToken, () =>
        {
            OnRun?.Invoke(arguments);
            return new DismRunResult(0, RunOutput);
        });

    private async Task<T> Run<T>(string call, CancellationToken cancellationToken, Func<T> result)
    {
        Calls.Enqueue(call);
        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken).ConfigureAwait(false);
        }

        if (Hold is { } hold)
        {
            await hold.WaitAsync(cancellationToken).ConfigureAwait(false);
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

/// <summary>
/// Lanceur de processus simulé : réponses programmées par prédicat (première règle qui correspond), appels enregistrés.
/// Sans règle correspondante : code de sortie 0 et sortie vide.
/// </summary>
public sealed class FakeProcessRunner : IProcessRunner
{
    private readonly List<(Func<ProcessRequest, bool> Match, Func<ProcessRequest, ProcessResult> Result, IReadOnlyList<string> Lines)> _rules = new();

    public ConcurrentQueue<ProcessRequest> Requests { get; } = new();

    /// <summary>Ajoute une réponse pour les demandes qui correspondent (programme, arguments...).</summary>
    public FakeProcessRunner When(Func<ProcessRequest, bool> match, int exitCode = 0, string stdout = "", string stderr = "", params string[] lines)
    {
        _rules.Add((match, _ => new ProcessResult(exitCode, stdout, stderr, TimeSpan.FromMilliseconds(5)), lines));
        return this;
    }

    /// <summary>Ajoute une réponse calculée.</summary>
    public FakeProcessRunner When(Func<ProcessRequest, bool> match, Func<ProcessRequest, ProcessResult> result)
    {
        _rules.Add((match, result, []));
        return this;
    }

    /// <summary>Oublie les réponses préparées.</summary>
    public void Clear() => _rules.Clear();

    public Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Enqueue(request);
        foreach (var (match, result, lines) in _rules)
        {
            if (match(request))
            {
                foreach (var line in lines)
                {
                    outputLine?.Invoke(line);
                }

                return Task.FromResult(result(request));
            }
        }

        return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
    }
}

/// <summary>Système de fichiers en mémoire (chemins Windows, insensibles à la casse) pour les tests de l'interface.</summary>
public sealed class FakeFileSystem : IFileSystem
{
    public Dictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Directories { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Fichiers et dossiers qui sont des liens ; leur contenu est celui de leur cible.</summary>
    public HashSet<string> Links { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsLink(string path) => Links.Contains(Normalize(path));

    /// <summary>État des fichiers et dossiers dont un test a besoin ; les autres n'en ont pas.</summary>
    public Dictionary<string, FileStamp> Stamps { get; } = new(StringComparer.OrdinalIgnoreCase);

    public FileStamp? GetStamp(string path) => Stamps.TryGetValue(Normalize(path), out var stamp) ? stamp : null;

    public FakeFileSystem AddFile(string path, string content = "")
    {
        Files[Normalize(path)] = content;
        for (var dir = WinPath.GetDirectoryName(Normalize(path)); !string.IsNullOrEmpty(dir); dir = WinPath.GetDirectoryName(dir))
        {
            Directories.Add(dir);
        }

        return this;
    }

    public bool FileExists(string path) => Files.ContainsKey(Normalize(path));

    public bool DirectoryExists(string path) => Directories.Contains(Normalize(path));

    public void CreateDirectory(string path) => Directories.Add(Normalize(path));

    public void WriteAllText(string path, string content, TextFileEncoding encoding) => AddFile(path, content);

    public void WriteAllBytes(string path, byte[] content) => AddFile(path, Convert.ToHexString(content));

    public string ReadAllText(string path) =>
        Files.TryGetValue(Normalize(path), out var content) ? content : throw new FileNotFoundException(path);

    public void Copy(string source, string destination, bool recurse, bool overwrite)
    {
        if (Files.TryGetValue(Normalize(source), out var content))
        {
            if (!overwrite && FileExists(destination))
            {
                throw new IOException($"Le fichier existe déjà : {destination}");
            }

            AddFile(destination, content);
            return;
        }

        var prefix = Normalize(source) + "\\";
        foreach (var (file, text) in Files.Where(f => f.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            var relative = file[prefix.Length..];
            if (recurse || !relative.Contains('\\'))
            {
                AddFile(Normalize(destination) + "\\" + relative, text);
            }
        }

        Directories.Add(Normalize(destination));
    }

    public void Delete(string path, bool recurse)
    {
        var normalized = Normalize(path);
        Files.Remove(normalized);
        if (recurse)
        {
            foreach (var file in Files.Keys.Where(f => f.StartsWith(normalized + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                Files.Remove(file);
            }

            Directories.RemoveWhere(d => d.StartsWith(normalized + "\\", StringComparison.OrdinalIgnoreCase));
        }

        Directories.Remove(normalized);
    }

    /// <summary>Appelé avant chaque énumération (dossier, motif) : un test y retient une lecture.</summary>
    public Action<string, string>? OnEnumerate { get; set; }

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern, bool recurse)
    {
        OnEnumerate?.Invoke(directory, searchPattern);
        var prefix = Normalize(directory) + "\\";
        return Files.Keys
            .Where(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Where(f => recurse || !f[prefix.Length..].Contains('\\'))
            .Where(f => Wildcard.IsMatch(WinPath.GetFileName(f), searchPattern))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string Normalize(string path) => path.Replace('/', '\\').TrimEnd('\\');
}
