using System.Text.Json;
using System.Text.RegularExpressions;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Execution;

/// <summary>
/// Ordinateur simulé dont le programme peut disparaître à n'importe quelle écriture : fichiers, images WIM et montages. Une commande DISM
/// coupée laisse la moitié de son travail ; la même commande refaite deux fois se voit dans le résultat.
/// </summary>
internal sealed partial class InterruptedWorld : IFileSystem, IProcessRunner
{
    private readonly InMemoryFileSystem _files = new();
    private int _budget = int.MaxValue;

    public InMemoryFileSystem Files => _files;

    /// <summary>Montages : dossier, image, index, état.</summary>
    public Dictionary<string, MountedImageInfo> Mounts { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsDead { get; private set; }

    /// <summary>Écritures faites depuis <see cref="DieAt"/>.</summary>
    public int Writes { get; private set; }

    /// <summary>Commandes reçues.</summary>
    public List<string> Commands { get; } = [];

    /// <summary>Fichier ou dossier dont la date a changé, et elle seule.</summary>
    public string? Touched { get; set; }

    /// <summary>Commandes qui échouent toujours.</summary>
    public HashSet<string> Failing { get; } = [];

    /// <summary>Dossiers de montage dont un programme garde un fichier ouvert : un démontage s'y arrête à moitié, et plus rien ne peut y être enregistré.</summary>
    public HashSet<string> Held { get; } = new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _halfUnmounted = new(StringComparer.OrdinalIgnoreCase);

    public IDismService Dism => new WorldDism(this);

    /// <summary>Le programme disparaît à la <paramref name="write"/>-ième écriture (à partir de 1).</summary>
    public void DieAt(int write) => (_budget, Writes) = (write, 0);

    /// <summary>Nouveau programme sur le même ordinateur, après une fermeture brutale ou une coupure de courant.</summary>
    public void Revive(bool afterPowerCut = false)
    {
        (IsDead, _budget) = (false, int.MaxValue);
        if (afterPowerCut)
        {
            foreach (var mount in Mounts.Values.Where(m => m.IsOk))
            {
                mount.Status = "Needs Remount";
            }
        }
    }

    public bool FileExists(string path) => Alive(() => _files.FileExists(path));

    public bool DirectoryExists(string path) => Alive(() => _files.DirectoryExists(path));

    public void CreateDirectory(string path) => Write(() => _files.CreateDirectory(path));

    public void WriteAllText(string path, string content, TextFileEncoding encoding) => Write(
        () => _files.AddFile(path, content, encoding),
        () => _files.AddFile(path, content[..(content.Length / 2)], encoding));

    public string ReadAllText(string path) => Alive(() => _files.ReadAllText(path));

    public void Copy(string source, string destination, bool recurse, bool overwrite) => Write(
        () => _files.Copy(source, destination, recurse, overwrite),
        () =>
        {
            if (_files.FileExists(source))
            {
                _files.AddFile(destination, "moitié");
            }
        });

    public void Delete(string path, bool recurse) => Write(() =>
    {
        // L'image montée est supprimée avec son dossier : une vraie suppression la viderait de même.
        _files.Delete(path, recurse);
    });

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => Alive(() => _files.EnumerateFiles(directory, searchPattern, recurse));

    /// <summary>Tout ou rien, comme le vrai.</summary>
    public void WriteDurable(string path, string content) => Write(() => _files.AddFile(path, content));

    public FileStamp? GetStamp(string path) => Stamp(path) is { } stamp ? stamp with { Modified = stamp.Modified.AddSeconds(path.Equals(Touched, StringComparison.OrdinalIgnoreCase) ? 30 : 0) } : null;

    private FileStamp? Stamp(string path) => Alive(() => _files.FileExists(path) ? new FileStamp(_files.ReadAllText(path).Length, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(Math.Abs(_files.ReadAllText(path).Sum(c => c))))
        : _files.DirectoryExists(path) ? new FileStamp(_files.EnumerateFiles(path, "*", true).Sum(f => (long)_files.ReadAllText(f).Length), DateTimeOffset.UnixEpoch, _files.EnumerateFiles(path, "*", true).Count()) : null);

    public Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
    {
        Commands.Add(request.Arguments);
        if (Failing.Any(f => request.Arguments.Contains(f, StringComparison.Ordinal)))
        {
            return Result(5);
        }

        var code = 0;
        if (request.FileName == "outil.exe")
        {
            var words = CommandLine.Split(request.Arguments);
            if (words[0] == "vérifier")
            {
                return Result(_files.EnumerateFiles(words[1], "*", true).Any() ? 1 : 0);
            }

            Write(() => Tool(words), () => _files.AddFile(words[2], "moitié"));
        }
        else
        {
            code = RunDism(request.Arguments);
        }

        return Result(code);

        static Task<ProcessResult> Result(int code) => Task.FromResult(new ProcessResult(code, string.Empty, string.Empty, TimeSpan.Zero));
    }

    /// <summary><c>copier a b</c>, <c>assembler dossier fichier</c> (contenu du dossier dans un fichier).</summary>
    private void Tool(IReadOnlyList<string> words)
    {
        _files.AddFile(words[2], words[0] == "copier"
            ? _files.ReadAllText(words[1])
            : string.Join('\n', _files.EnumerateFiles(words[1], "*", true).Select(f => $"{f}={_files.ReadAllText(f)}")));
    }

    private int RunDism(string arguments)
    {
        var mount = Option(arguments, "MountDir") ?? Option(arguments, "Image");
        if (arguments.StartsWith("/Mount-Image", StringComparison.Ordinal))
        {
            var (image, index) = (Option(arguments, "ImageFile")!, int.Parse(Option(arguments, "Index")!, System.Globalization.CultureInfo.InvariantCulture));
            if (Mounts.ContainsKey(mount!) || _files.EnumerateFiles(mount!, "*", true).Any())
            {
                return 1;
            }

            Write(
                () =>
                {
                    Mounts[mount!] = new MountedImageInfo { MountDir = mount!, ImageFile = image, Index = index, Status = "Ok" };
                    foreach (var (path, content) in Read(image)[index])
                    {
                        _files.AddFile(WinPath.Combine(mount!, path), content);
                    }
                },
                () => Mounts[mount!] = new MountedImageInfo { MountDir = mount!, ImageFile = image, Index = index, Status = "Invalid" });
            return 0;
        }

        if (arguments.StartsWith("/Cleanup-Mountpoints", StringComparison.Ordinal))
        {
            Write(() =>
            {
                foreach (var lost in Mounts.Where(m => m.Value.Status == "Invalid").Select(m => m.Key).ToList())
                {
                    Empty(lost);
                }
            });
            return 0;
        }

        if (mount is null || !Mounts.TryGetValue(mount, out var mounted))
        {
            return arguments.StartsWith("/Unmount-Image", StringComparison.Ordinal) ? DismErrors.NothingMounted : 0x490;
        }

        if (arguments.StartsWith("/Remount-Image", StringComparison.Ordinal))
        {
            Write(() => mounted.Status = mounted.NeedsRemount ? "Ok" : mounted.Status);
            return 0;
        }

        var isDiscard = arguments.Contains("/Discard", StringComparison.Ordinal);
        if (mounted.NeedsRemount || (mounted.Status == "Invalid" && !isDiscard))
        {
            return 2;
        }

        if (arguments.Contains("/Commit", StringComparison.Ordinal) && _halfUnmounted.Contains(mount))
        {
            return unchecked((int)0xC142011D);
        }

        if (arguments.StartsWith("/Unmount-Image", StringComparison.Ordinal))
        {
            if (!isDiscard)
            {
                Write(() => Save(mounted));
            }

            if (Held.Contains(mount))
            {
                _halfUnmounted.Add(mount);
                return unchecked((int)0xC1420117);
            }

            Write(() => Empty(mount));
        }
        else if (arguments.StartsWith("/Commit-Image", StringComparison.Ordinal))
        {
            Write(() => Save(mounted));
        }
        else
        {
            // Paquet ou pilote ajouté : refait, il apparaît deux fois.
            var (file, name) = (WinPath.Combine(mount, "paquets.txt"), Option(arguments, "PackagePath")!);
            var before = _files.FileExists(file) ? _files.ReadAllText(file) : string.Empty;
            Write(() => _files.AddFile(file, before + name + "\n"), () => _files.AddFile(file, before + "moitié de " + name));
        }

        return 0;
    }

    private void Save(MountedImageInfo mounted)
    {
        var image = Read(mounted.ImageFile);
        image[mounted.Index] = _files.EnumerateFiles(mounted.MountDir, "*", true).ToDictionary(f => f[(mounted.MountDir.Length + 1)..], _files.ReadAllText);
        _files.AddFile(mounted.ImageFile, JsonSerializer.Serialize(image));
    }

    private void Empty(string mount)
    {
        Mounts.Remove(mount);
        _halfUnmounted.Remove(mount);
        _files.Delete(mount, recurse: true);
        _files.AddDirectory(mount);
    }

    internal Dictionary<int, Dictionary<string, string>> Read(string image)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<int, Dictionary<string, string>>>(_files.ReadAllText(image))!;
        }
        catch (JsonException ex)
        {
            throw new IOException("Image illisible : " + image, ex);
        }
    }

    private T Alive<T>(Func<T> read) => IsDead ? throw new KilledException() : read();

    private void Write(Action all, Action? half = null)
    {
        if (IsDead)
        {
            throw new KilledException();
        }

        if (++Writes == _budget)
        {
            half?.Invoke();
            IsDead = true;
            throw new KilledException();
        }

        all();
    }

    private static string? Option(string arguments, string name) =>
        Regex.Match(arguments, $"/{name}:(?:\"([^\"]+)\"|(\\S+))") is { Success: true } match ? match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value : null;

    /// <summary>Le programme n'existe plus : rien de ce qu'il tente encore n'a d'effet.</summary>
    internal sealed class KilledException() : IOException("arrêté");
}

/// <summary>Montages et fichiers image de <see cref="InterruptedWorld"/>.</summary>
internal sealed class WorldDism(InterruptedWorld world) : IDismService
{
    public Task<IReadOnlyList<WimImageInfo>> GetImageInfoAsync(string imageFile, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<WimImageInfo>>([.. world.Read(imageFile).Keys.Select(i => new WimImageInfo { Index = i })]);

    public Task<IReadOnlyList<MountedImageInfo>> GetMountedImagesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<MountedImageInfo>>([.. world.Mounts.Values]);

    public Task<WimImageInfo> GetImageInfoAsync(string imageFile, int index, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task MountAsync(string imageFile, int index, string mountDirectory, bool readOnly, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task UnmountAsync(string mountDirectory, bool commit, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task CommitAsync(string mountDirectory, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task RemountAsync(string mountDirectory, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task CleanupMountpointsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<AppxPackageInfo>> GetProvisionedAppxAsync(DismImageRef image, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AppxPackageInfo>>([]);

    public Task<IReadOnlyList<CapabilityInfo>> GetCapabilitiesAsync(DismImageRef image, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<CapabilityInfo>>([]);

    public Task<IReadOnlyList<FeatureInfo>> GetFeaturesAsync(DismImageRef image, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<FeatureInfo>>([]);

    public Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(DismImageRef image, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<PackageInfo>>([]);

    public Task<IReadOnlyList<DriverInfo>> GetDriversAsync(DismImageRef image, bool includeInbox = false, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DriverInfo>>([]);

    public Task<DismRunResult> RunAsync(string arguments, IProgress<double>? progress = null, IProgress<string>? output = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
