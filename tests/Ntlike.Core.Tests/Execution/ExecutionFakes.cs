using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Processus simulés : chaque demande est enregistrée et reçoit la réponse du premier gestionnaire correspondant.</summary>
public sealed class FakeProcessRunner : IProcessRunner
{
    private readonly List<(Func<ProcessRequest, bool> Match, Func<ProcessRequest, Action<string>?, CancellationToken, Task<ProcessResult>> Respond)> _handlers = new();
    private readonly object _gate = new();

    public List<ProcessRequest> Requests { get; } = new();

    /// <summary>Lignes de commande reçues (<c>programme arguments</c>).</summary>
    public IReadOnlyList<string> CommandLines
    {
        get
        {
            lock (_gate)
            {
                return Requests.Select(r => (r.FileName + " " + r.Arguments).TrimEnd()).ToList();
            }
        }
    }

    /// <summary>Réponse par défaut : code 0, sans sortie.</summary>
    public Func<ProcessRequest, ProcessResult> Default { get; set; } = _ => Ok();

    public static ProcessResult Ok(string output = "") => new(0, output, string.Empty, TimeSpan.FromMilliseconds(5));

    public static ProcessResult Exit(int code, string output = "", string error = "") => new(code, output, error, TimeSpan.FromMilliseconds(5));

    /// <summary>Répond aux demandes dont la ligne de commande contient <paramref name="fragment"/> (insensible à la casse).</summary>
    public FakeProcessRunner On(string fragment, params ProcessResult[] results) =>
        On(r => (r.FileName + " " + r.Arguments).Contains(fragment, StringComparison.OrdinalIgnoreCase), results);

    /// <summary>Réponses successives (la dernière est répétée) ; les lignes de sortie sont transmises au rappel.</summary>
    public FakeProcessRunner On(Func<ProcessRequest, bool> match, params ProcessResult[] results)
    {
        var queue = new Queue<ProcessResult>(results);
        var last = results.Length > 0 ? results[^1] : Ok();
        return OnAsync(match, (_, output, _) =>
        {
            var result = queue.Count > 0 ? queue.Dequeue() : last;
            foreach (var line in ActionLines(result.StandardOutput).Concat(ActionLines(result.StandardError)))
            {
                output?.Invoke(line);
            }

            return Task.FromResult(result);
        });
    }

    public FakeProcessRunner OnAsync(Func<ProcessRequest, bool> match, Func<ProcessRequest, Action<string>?, CancellationToken, Task<ProcessResult>> respond)
    {
        _handlers.Add((match, respond));
        return this;
    }

    public Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            Requests.Add(request);
        }

        foreach (var (match, respond) in _handlers)
        {
            if (match(request))
            {
                return respond(request, outputLine, cancellationToken);
            }
        }

        var fallback = Default(request);
        foreach (var line in ActionLines(fallback.StandardOutput))
        {
            outputLine?.Invoke(line);
        }

        return Task.FromResult(fallback);
    }

    private static IEnumerable<string> ActionLines(string text) =>
        string.IsNullOrEmpty(text) ? [] : text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
}

/// <summary>Fichier du système de fichiers en mémoire : texte et encodage demandés.</summary>
public sealed record MemoryFile(string Content, TextFileEncoding Encoding);

/// <summary>Système de fichiers en mémoire, chemins Windows insensibles à la casse.</summary>
public sealed class InMemoryFileSystem : IFileSystem
{
    private readonly Dictionary<string, MemoryFile> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Journal des opérations (<c>write C:\x</c>, <c>delete C:\y</c>…), dans l'ordre.</summary>
    public List<string> Operations { get; } = new();

    public IReadOnlyDictionary<string, MemoryFile> Files => _files;

    public IReadOnlyCollection<string> Directories => _directories;

    public InMemoryFileSystem AddFile(string path, string content = "", TextFileEncoding encoding = TextFileEncoding.Utf8)
    {
        var key = Key(path);
        _files[key] = new MemoryFile(content, encoding);
        AddParents(key);
        return this;
    }

    public InMemoryFileSystem AddDirectory(string path)
    {
        var key = Key(path);
        _directories.Add(key);
        AddParents(key);
        return this;
    }

    /// <summary>Place libre de C: ; null = inconnue.</summary>
    public long? FreeBytes { get; init; }

    public VolumeSpace? GetVolumeSpace(string path) =>
        FreeBytes is { } free && path.StartsWith("C:", StringComparison.OrdinalIgnoreCase) ? new VolumeSpace(@"C:\", free) : null;

    public bool FileExists(string path) => _files.ContainsKey(Key(path));

    public bool DirectoryExists(string path) => _directories.Contains(Key(path));

    public void CreateDirectory(string path)
    {
        Operations.Add("mkdir " + Key(path));
        AddDirectory(path);
    }

    public void WriteDurable(string path, string content)
    {
        AddDirectory(WinPath.GetDirectoryName(path)!);
        WriteAllText(path, content, TextFileEncoding.Utf8);
    }

    public void WriteAllText(string path, string content, TextFileEncoding encoding)
    {
        var key = Key(path);
        if (WinPath.GetDirectoryName(key) is { } parent && !_directories.Contains(parent))
        {
            throw new DirectoryNotFoundException($"Dossier absent : {parent}");
        }

        TextFileEncodings.GetBytes(content, encoding, path);
        Operations.Add("write " + key);
        _files[key] = new MemoryFile(content, encoding);
    }

    public string ReadAllText(string path) =>
        _files.TryGetValue(Key(path), out var file) ? file.Content : throw new FileNotFoundException(path);

    public void Copy(string source, string destination, bool recurse, bool overwrite)
    {
        Operations.Add($"copy {Key(source)} -> {Key(destination)}");
        var src = Key(source);
        var dst = Key(destination);
        if (_files.TryGetValue(src, out var file))
        {
            if (!overwrite && _files.ContainsKey(dst))
            {
                return;
            }

            AddParents(dst);
            _files[dst] = file;
            return;
        }

        if (!_directories.Contains(src))
        {
            throw new FileNotFoundException(source);
        }

        AddDirectory(dst);
        foreach (var (path, content) in _files.Where(f => IsChild(f.Key, src, recurse)).ToList())
        {
            var target = dst + path[src.Length..];
            if (overwrite || !_files.ContainsKey(target))
            {
                AddParents(target);
                _files[target] = content;
            }
        }

        foreach (var directory in _directories.Where(d => IsChild(d, src, recurse)).ToList())
        {
            _directories.Add(dst + directory[src.Length..]);
        }
    }

    public void Delete(string path, bool recurse)
    {
        var key = Key(path);
        Operations.Add("delete " + key);
        if (_files.Remove(key))
        {
            return;
        }

        if (!_directories.Contains(key))
        {
            return;
        }

        var children = _files.Keys.Where(f => IsChild(f, key, true)).Concat(_directories.Where(d => IsChild(d, key, true))).ToList();
        if (children.Count > 0 && !recurse)
        {
            throw new IOException($"Dossier non vide : {path}");
        }

        foreach (var child in children)
        {
            _files.Remove(child);
            _directories.Remove(child);
        }

        _directories.Remove(key);
    }

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern, bool recurse)
    {
        var key = Key(directory);
        return _files.Keys
            .Where(f => IsChild(f, key, recurse) && Wildcard.IsMatch(WinPath.GetFileName(f), searchPattern is "" or "*.*" ? "*" : searchPattern))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string Key(string path) => WinPath.TrimTrailingSeparator(WinPath.Normalize(path));

    private static bool IsChild(string path, string directory, bool recurse)
    {
        if (!path.StartsWith(directory + "\\", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return recurse || !path[(directory.Length + 1)..].Contains('\\', StringComparison.Ordinal);
    }

    private void AddParents(string key)
    {
        var parent = WinPath.GetDirectoryName(key);
        while (!string.IsNullOrEmpty(parent) && _directories.Add(WinPath.TrimTrailingSeparator(parent)))
        {
            parent = WinPath.GetDirectoryName(parent);
        }
    }
}

/// <summary>Service DISM simulé : listes configurables, chaque appel est enregistré.</summary>
public sealed class FakeDismService : IDismService
{
    public List<AppxPackageInfo> Appx { get; } = new();

    public List<CapabilityInfo> Capabilities { get; } = new();

    public List<FeatureInfo> Features { get; } = new();

    public List<PackageInfo> Packages { get; } = new();

    public List<DriverInfo> Drivers { get; } = new();

    /// <summary>Appels reçus (<c>appx C:\Mount</c>…).</summary>
    public List<string> Calls { get; } = new();

    /// <summary>Exception levée par toutes les listes (simulation d'une image illisible).</summary>
    public Exception? Failure { get; set; }

    public Task<IReadOnlyList<AppxPackageInfo>> GetProvisionedAppxAsync(DismImageRef image, CancellationToken cancellationToken = default) => List("appx", image, Appx);

    public Task<IReadOnlyList<CapabilityInfo>> GetCapabilitiesAsync(DismImageRef image, CancellationToken cancellationToken = default) => List("capabilities", image, Capabilities);

    public Task<IReadOnlyList<FeatureInfo>> GetFeaturesAsync(DismImageRef image, CancellationToken cancellationToken = default) => List("features", image, Features);

    public Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(DismImageRef image, CancellationToken cancellationToken = default) => List("packages", image, Packages);

    public Task<IReadOnlyList<DriverInfo>> GetDriversAsync(DismImageRef image, bool includeInbox = false, CancellationToken cancellationToken = default) =>
        List(includeInbox ? "drivers+inbox" : "drivers", image, Drivers);

    public Task<IReadOnlyList<WimImageInfo>> GetImageInfoAsync(string imageFile, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<WimImageInfo> GetImageInfoAsync(string imageFile, int index, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task<IReadOnlyList<MountedImageInfo>> GetMountedImagesAsync(CancellationToken cancellationToken = default) => throw Unexpected();

    public Task MountAsync(string imageFile, int index, string mountDirectory, bool readOnly, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task UnmountAsync(string mountDirectory, bool commit, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task CommitAsync(string mountDirectory, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task RemountAsync(string mountDirectory, CancellationToken cancellationToken = default) => throw Unexpected();

    public Task CleanupMountpointsAsync(CancellationToken cancellationToken = default) => throw Unexpected();

    /// <summary>Réponse aux commandes libres ; aucune par défaut.</summary>
    public Func<string, DismRunResult>? Run { get; set; }

    public Task<DismRunResult> RunAsync(string arguments, IProgress<double>? progress = null, IProgress<string>? output = null, CancellationToken cancellationToken = default) =>
        Run is { } run ? Task.FromResult(run(arguments)) : throw Unexpected();

    private Task<IReadOnlyList<T>> List<T>(string kind, DismImageRef image, List<T> items)
    {
        Calls.Add($"{kind} {image.Path}");
        if (Failure is not null)
        {
            throw Failure;
        }

        return Task.FromResult<IReadOnlyList<T>>(items.ToList());
    }

    private static NotSupportedException Unexpected() => new("Appel DISM inattendu dans ce test.");
}

/// <summary>Observateur enregistrant tous les événements sous forme de texte.</summary>
public sealed class RecordingObserver : IExecutionObserver
{
    private readonly object _gate = new();

    public List<string> Events { get; } = new();

    public List<string> Outputs { get; } = new();

    public List<string> Warnings { get; } = new();

    public List<double> ProgressValues { get; } = new();

    public List<StepResult> Completed { get; } = new();

    public void StepStarted(PlanStep step, int stepNumber, int stepCount) => Add($"start {step.Id} {stepNumber}/{stepCount}");

    public void ActionStarted(PlanStep step, PlanAction action) => Add($"action {step.Id} {action.GetType().Name}");

    public void Output(string line)
    {
        lock (_gate)
        {
            Outputs.Add(line);
        }
    }

    public void Progress(double percent)
    {
        lock (_gate)
        {
            ProgressValues.Add(percent);
        }
    }

    public void Warning(string message)
    {
        lock (_gate)
        {
            Warnings.Add(message);
        }
    }

    public void StepCompleted(PlanStep step, StepResult result)
    {
        lock (_gate)
        {
            Completed.Add(result);
        }

        Add($"done {step.Id} {result.Outcome}");
    }

    private void Add(string text)
    {
        lock (_gate)
        {
            Events.Add(text);
        }
    }
}

/// <summary>Construction rapide de plans de test.</summary>
public static class TestPlans
{
    public static WorkspaceLayout Layout { get; } = new(@"C:\NTLike");

    public static BuildPlan Plan(params PlanStep[] steps) => new()
    {
        Title = "Plan de test",
        PresetName = "Test",
        CreatedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
        Layout = Layout,
        Steps = steps.ToList(),
    };

    public static PlanStep Step(string id, params PlanAction[] actions) => new()
    {
        Id = id,
        Title = "Étape " + id,
        Actions = actions.ToList(),
    };

    public static RunProcessAction Run(string arguments, string program = "tool.exe") => new(program, arguments);

    /// <summary>Étape qui ouvre une portée (« montage ») avec un retour arrière.</summary>
    public static PlanStep Open(string id, string scope, PlanAction[] actions, params PlanAction[] rollback) => new()
    {
        Id = id,
        Title = "Ouvrir " + scope,
        Actions = actions.ToList(),
        OpensScope = new ScopeOpen(scope, rollback),
    };

    public static PlanStep Close(string id, string scope, params PlanAction[] actions) => new()
    {
        Id = id,
        Title = "Fermer " + scope,
        Actions = actions.ToList(),
        ClosesScope = new ScopeClose(scope),
    };
}
