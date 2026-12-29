using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Platform.Windows;

namespace Ntlike.Cli.Tests.TestSupport;

/// <summary>Hôte simulé : système, élévation, variables d'environnement et horloge choisis par le test.</summary>
internal sealed class FakeHostEnvironment : IHostEnvironment
{
    public static readonly DateTimeOffset DefaultNow = new(2026, 12, 22, 9, 30, 0, TimeSpan.Zero);

    public bool IsWindows { get; set; }

    public bool IsElevated { get; set; }

    public bool CanElevate { get; set; } = true;

    public ElevationStatus Elevation => new(IsWindows, IsWindows && IsElevated, IsWindows && !IsElevated && CanElevate);

    public DateTimeOffset Now { get; set; } = DefaultNow;

    public Dictionary<string, string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? GetEnvironmentVariable(string name) => Variables.GetValueOrDefault(name);

    /// <summary>
    /// Seuls les fichiers temporaires des tests existent vraiment : les chemins fictifs (<c>D:\ISO</c>…) sont inaccessibles sur
    /// tous les systèmes, y compris sous Windows où ils seraient sinon cherchés sur le disque.
    /// </summary>
    public string? ToLocalPath(string path) =>
        HostPaths.IsWindowsAbsolute(path) && !WinPath.IsUnder(path, TemporaryDirectory.Root) ? null : HostPaths.ToLocal(path);
}

/// <summary>Exécution de processus simulée : chaque appel est mémorisé ; sans réponse prévue, le test échoue.</summary>
internal sealed class FakeProcessRunner : IProcessRunner
{
    public List<ProcessRequest> Requests { get; } = [];

    /// <summary>Réponse aux appels ; null = appel inattendu.</summary>
    public Func<ProcessRequest, ProcessResult?>? Handler { get; set; }

    public static ProcessResult Ok(string output = "", int exitCode = 0) => new(exitCode, output, string.Empty, TimeSpan.FromMilliseconds(5));

    public Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);
        var result = Handler?.Invoke(request)
                     ?? throw new InvalidOperationException($"Processus inattendu dans un test : {request.FileName} {request.Arguments}");
        foreach (var line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            outputLine?.Invoke(line.TrimEnd('\r'));
        }

        return Task.FromResult(result);
    }
}

/// <summary>Service DISM simulé : éditions et images montées fournies par le test, appels mémorisés.</summary>
internal sealed class FakeDismService : IDismService, IDismServiceFactory
{
    public List<string> Calls { get; } = [];

    /// <summary>Options demandées par les commandes qui exécutent un plan.</summary>
    public List<DismServiceOptions> CreatedWith { get; } = [];

    /// <summary>Éditions détaillées renvoyées pour tout fichier image.</summary>
    public List<WimImageInfo> Images { get; set; } = [];

    public List<MountedImageInfo> Mounted { get; set; } = [];

    public List<AppxPackageInfo> Apps { get; } = [];

    public List<FeatureInfo> Features { get; } = [];

    /// <summary>Effet d'une commande libre (fichiers écrits, échec).</summary>
    public Action<string>? OnRun { get; set; }

    /// <summary>Appelé à chaque lecture des éditions d'un fichier.</summary>
    public Action? OnRead { get; set; }

    /// <summary>Exception levée par les opérations (DISM en échec).</summary>
    public Exception? Failure { get; set; }

    public Task<IReadOnlyList<WimImageInfo>> GetImageInfoAsync(string imageFile, CancellationToken cancellationToken = default)
    {
        Record($"GetImageInfo {imageFile}");
        OnRead?.Invoke();

        // Comme DISM : le résumé ne contient ni l'architecture ni la version.
        return Task.FromResult<IReadOnlyList<WimImageInfo>>(Images
            .Select(i => new WimImageInfo { Index = i.Index, Name = i.Name, Description = i.Description, SizeBytes = i.SizeBytes })
            .ToList());
    }

    public Task<WimImageInfo> GetImageInfoAsync(string imageFile, int index, CancellationToken cancellationToken = default)
    {
        Record($"GetImageInfo {imageFile} #{index}");
        var image = Images.FirstOrDefault(i => i.Index == index)
                    ?? throw new DismException($"L'index {index} n'existe pas.", 87, "0x80070057", string.Empty);
        image.HasDetails = true;
        return Task.FromResult(image);
    }

    public Task<IReadOnlyList<MountedImageInfo>> GetMountedImagesAsync(CancellationToken cancellationToken = default)
    {
        Record("GetMountedImages");
        return Task.FromResult<IReadOnlyList<MountedImageInfo>>(Mounted);
    }

    public Task MountAsync(string imageFile, int index, string mountDirectory, bool readOnly, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        Record($"Mount {imageFile} #{index} -> {mountDirectory}" + (readOnly ? " (lecture seule)" : string.Empty));
        progress?.Report(100);
        return Task.CompletedTask;
    }

    public Task UnmountAsync(string mountDirectory, bool commit, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        Record($"Unmount {mountDirectory} " + (commit ? "commit" : "discard"));
        progress?.Report(100);
        return Task.CompletedTask;
    }

    public Task CommitAsync(string mountDirectory, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        Record($"Commit {mountDirectory}");
        return Task.CompletedTask;
    }

    public Task RemountAsync(string mountDirectory, CancellationToken cancellationToken = default)
    {
        Record($"Remount {mountDirectory}");
        return Task.CompletedTask;
    }

    public Task CleanupMountpointsAsync(CancellationToken cancellationToken = default)
    {
        Record("Cleanup");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AppxPackageInfo>> GetProvisionedAppxAsync(DismImageRef image, CancellationToken cancellationToken = default) =>
        Listed($"Appx {image}", Apps);

    public Task<IReadOnlyList<CapabilityInfo>> GetCapabilitiesAsync(DismImageRef image, CancellationToken cancellationToken = default) =>
        Empty<CapabilityInfo>($"Capabilities {image}");

    public Task<IReadOnlyList<FeatureInfo>> GetFeaturesAsync(DismImageRef image, CancellationToken cancellationToken = default) =>
        Listed($"Features {image}", Features);

    public Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(DismImageRef image, CancellationToken cancellationToken = default) =>
        Empty<PackageInfo>($"Packages {image}");

    public Task<IReadOnlyList<DriverInfo>> GetDriversAsync(DismImageRef image, bool includeInbox = false, CancellationToken cancellationToken = default) =>
        Empty<DriverInfo>($"Drivers {image}");

    public Task<DismRunResult> RunAsync(string arguments, IProgress<double>? progress = null, IProgress<string>? output = null, CancellationToken cancellationToken = default)
    {
        Record($"Run {arguments}");
        OnRun?.Invoke(arguments);
        return Task.FromResult(new DismRunResult(0, string.Empty));
    }

    IDismService IDismServiceFactory.Create(DismServiceOptions options)
    {
        CreatedWith.Add(options);
        return this;
    }

    private Task<IReadOnlyList<T>> Listed<T>(string call, List<T> items)
    {
        Record(call);
        return Task.FromResult<IReadOnlyList<T>>(items);
    }

    private Task<IReadOnlyList<T>> Empty<T>(string call)
    {
        Record(call);
        return Task.FromResult<IReadOnlyList<T>>([]);
    }

    private void Record(string call)
    {
        Calls.Add(call);
        if (Failure is not null)
        {
            throw Failure;
        }
    }
}

/// <summary>Entrée standard simulée.</summary>
internal sealed class FakeStandardInput : IStandardInput
{
    public string Text { get; set; } = string.Empty;

    public bool IsRedirected { get; set; } = true;

    public string ReadToEnd(CancellationToken cancellationToken) => Text;
}

/// <summary>Protecteur simulé (transformation réversible triviale), à la place de DPAPI.</summary>
internal sealed class FakeSecretProtector : ISecretProtector
{
    public string Id { get; init; } = "dpapi-user";

    public bool IsAvailable { get; set; } = true;

    public string Protect(string plainText) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(new string(plainText.Reverse().ToArray())));

    public string Unprotect(string payload) => new(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(payload)).Reverse().ToArray());
}
