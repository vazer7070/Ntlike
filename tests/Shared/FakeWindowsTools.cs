using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Compose;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Linux.Images.FileSystems;
using Ntlike.Core.SecureBoot.Sources;
using Ntlike.Core.Utilities;

namespace Ntlike.Tests.Shared;

/// <summary>
/// DISM et les scripts d'une construction Windows, joués sur de vrais fichiers : les images WIM et ISO s'ouvrent, se modifient et se relisent. Une
/// mise à jour est un fichier qui contient l'identité de son paquet ; la ruche SOFTWARE d'une image est la liste de ceux qu'elle a.
/// </summary>
internal sealed partial class FakeWindowsTools : IProcessRunner, IDismService, IImageInventory
{
    internal const string Hive = "Windows/System32/config/SOFTWARE", WinRe = "Windows/System32/Recovery/Winre.wim";

    private readonly Dictionary<string, (string Image, int Index)> _mounts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Commandes et premiers mots des scripts, dans l'ordre.</summary>
    public List<string> Commands { get; } = [];

    /// <summary>Rend le code de sortie d'une commande qui doit échouer.</summary>
    public Func<string, int?>? Fails { get; set; }

    /// <summary>Appelé avant chaque commande.</summary>
    public Action<string>? Before { get; set; }

    /// <summary>Lignes qu'écrit une commande : celles qu'un script donne au rapport.</summary>
    public Func<string, IEnumerable<string>>? Says { get; set; }

    /// <summary>Identité du paquet d'une mise à jour cumulative.</summary>
    public static string Cumulative(string build) => $"Package_for_RollupFix~31bf3856ad364e35~amd64~~{build}.1.5";

    /// <summary>Contenu du fichier d'une mise à jour cumulative : sa pile de maintenance, puis elle-même.</summary>
    public static byte[] CumulativeFile(string build) =>
        Encoding.UTF8.GetBytes($"Package_for_ServicingStack_{build.Split('.')[1]}~31bf3856ad364e35~amd64~~{build}.1.1\n{Cumulative(build)}\n");

    /// <summary>Fichiers d'une édition qui a ces paquets.</summary>
    public static Dictionary<string, byte[]> Edition(params string[] packages) => new()
    {
        [Hive] = Encoding.UTF8.GetBytes(string.Join('\n', packages)),
        ["Windows/System32/notepad.exe"] = "MZ"u8.ToArray(),
        [WinRe] = new TestWim().Image("WindowsPE", "26100.1", "fr-FR", new Dictionary<string, byte[]> { [Hive] = [], ["Windows/System32/winpeshl.ini"] = "x"u8.ToArray() }).ToArray(),
    };

    /// <summary>
    /// Build et révision qu'écrit le fichier d'une image : celui de la base de maintenance, comme sur les supports de Microsoft (26100 pour
    /// un support 25H2, 19041 pour un support 22H2 de Windows 10).
    /// </summary>
    public static string Written(string build) => string.Create(CultureInfo.InvariantCulture, $"{DismCompatibility.ServicingBaseBuild(int.Parse(build.Split('.')[0], CultureInfo.InvariantCulture))}.{build.Split('.')[1]}");

    /// <summary>install.wim de ces éditions.</summary>
    public static TestWim Install(string build, string language, params string[] editions) =>
        editions.Aggregate(new TestWim(), (wim, edition) => wim.Image(edition, Written(build), language, Edition()));

    /// <summary>boot.wim : Windows PE et le programme d'installation.</summary>
    public static TestWim Boot(string build, string language = "fr-FR") => new TestWim()
        .Image("WindowsPE", Written(build), language, new Dictionary<string, byte[]> { [Hive] = [], ["Windows/System32/a.txt"] = "x"u8.ToArray() })
        .Image("WindowsPE", Written(build), language, new Dictionary<string, byte[]> { [Hive] = [], ["sources/setup.exe"] = Encoding.UTF8.GetBytes("setup " + build) });

    /// <summary>Support complet, dans un dossier.</summary>
    public static string Media(string folder, string build, params string[] editions)
    {
        Install(build, "fr-FR", editions).Save(Path.Combine(folder, "sources", "install.wim"));
        Boot(build).Save(Path.Combine(folder, "sources", "boot.wim"));
        File.WriteAllText(Path.Combine(folder, "setup.exe"), "setup");
        return folder;
    }

    /// <summary>ESD de Microsoft : le support, Windows PE, le programme d'installation, puis les éditions.</summary>
    public static byte[] Esd(string build, string language, params string[] editions)
    {
        var wim = new TestWim()
            .Image("Windows Setup Media", Written(build), language, new Dictionary<string, byte[]> { ["setup.exe"] = "setup"u8.ToArray(), ["sources/lang.ini"] = "x"u8.ToArray() })
            .Image("WindowsPE", Written(build), language, new Dictionary<string, byte[]> { [Hive] = [] })
            .Image("WindowsPE", Written(build), language, new Dictionary<string, byte[]> { [Hive] = [], ["sources/setup.exe"] = "setup"u8.ToArray() });
        return editions.Aggregate(wim, (w, e) => w.Image(e, Written(build), language, Edition())).ToArray();
    }

    public async Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        var script = ScriptFile().Match(request.Arguments) is { Success: true } match ? await File.ReadAllTextAsync(Local(match.Groups[1].Value), CancellationToken.None) : null;
        var text = script is null ? request.Arguments : "script " + (Regex.Match(script, @"# NTLike\s*:\s*(.+)$", RegexOptions.Multiline) is { Success: true } title ? title.Groups[1].Value.Trim() : script.Split('\n')[1].Trim());
        Commands.Add(text);
        Before?.Invoke(text);
        foreach (var line in Says?.Invoke(text) ?? [])
        {
            outputLine?.Invoke(line);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var code = Fails?.Invoke(text) ?? 0;
        if (code == 0)
        {
            code = script is null ? Dism(request.Arguments) : Script(Variables(script), script);
        }

        return new ProcessResult(code, string.Empty, code == 0 ? string.Empty : "Échec simulé", TimeSpan.Zero);
    }

    public Task<IReadOnlyList<WimImageInfo>> GetImageInfoAsync(string imageFile, CancellationToken cancellationToken = default) =>
        Task.FromResult(WindowsImageReader.ReadEditions(Local(imageFile)));

    public async Task<WimImageInfo> GetImageInfoAsync(string imageFile, int index, CancellationToken cancellationToken = default) =>
        (await GetImageInfoAsync(imageFile, cancellationToken)).Single(i => i.Index == index);

    public async Task<DismRunResult> RunAsync(string arguments, IProgress<double>? progress = null, IProgress<string>? output = null, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(new ProcessRequest("dism.exe", arguments), null, cancellationToken);
        progress?.Report(100);
        return result.ExitCode == 0 ? new DismRunResult(0, string.Empty) : throw new DismException("Échec simulé", result.ExitCode, null, string.Empty);
    }

    public Task<IReadOnlyList<MountedImageInfo>> GetMountedImagesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<MountedImageInfo>>([.. _mounts.Select(m => new MountedImageInfo { MountDir = m.Key, ImageFile = m.Value.Image, Index = m.Value.Index, Status = "Ok" })]);

    public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default)
    {
        var hive = Path.Combine(Local(imageRoot), Hive);
        return Task.FromResult<IReadOnlyList<ImageCbsPackageInfo>>(!File.Exists(hive) ? throw new FileNotFoundException("Ruche absente.", hive)
            : [.. File.ReadAllLines(hive).Where(l => l.Length > 0).Select(l => new ImageCbsPackageInfo(l) { State = ImageCbsPackageInfo.InstalledState })]);
    }

    private int Dism(string arguments)
    {
        var mount = Option(arguments, "MountDir") ?? Option(arguments, "Image");
        if (arguments.StartsWith("/Mount-Image", StringComparison.Ordinal))
        {
            var (image, index) = (Local(Option(arguments, "ImageFile")!), int.Parse(Option(arguments, "Index")!, CultureInfo.InvariantCulture));
            var folder = Local(mount!);
            if (Directory.EnumerateFileSystemEntries(folder).Any())
            {
                return unchecked((int)0xC1420127);
            }

            foreach (var (path, content) in Read(image)[index - 1].Files)
            {
                Write(Path.Combine(folder, path), content);
            }

            _mounts[mount!] = (image, index);
        }
        else if (arguments.StartsWith("/Unmount-Image", StringComparison.Ordinal))
        {
            if (!_mounts.Remove(mount!, out var mounted))
            {
                // Le vrai DISM répond « The request is not supported ».
                return 50;
            }

            if (arguments.Contains("/Commit", StringComparison.Ordinal))
            {
                Commit(Local(mount!), mounted.Image, mounted.Index);
            }

            Directory.Delete(Local(mount!), recursive: true);
            Directory.CreateDirectory(Local(mount!));
        }
        else if (arguments.StartsWith("/Commit-Image", StringComparison.Ordinal))
        {
            Commit(Local(mount!), _mounts[mount!].Image, _mounts[mount!].Index);
        }
        else if (arguments.StartsWith("/Export-Image", StringComparison.Ordinal))
        {
            Export(Local(Option(arguments, "SourceImageFile")!), int.Parse(Option(arguments, "SourceIndex")!, CultureInfo.InvariantCulture), Local(Option(arguments, "DestinationImageFile")!));
        }
        else if (arguments.StartsWith("/Apply-Image", StringComparison.Ordinal))
        {
            foreach (var (path, content) in Read(Local(Option(arguments, "ImageFile")!))[int.Parse(Option(arguments, "Index")!, CultureInfo.InvariantCulture) - 1].Files)
            {
                Write(Path.Combine(Local(Option(arguments, "ApplyDir")!), path), content);
            }
        }
        else if (arguments.Contains("/Add-Package", StringComparison.Ordinal))
        {
            var hive = Path.Combine(Local(mount!), Hive);
            var packages = File.ReadAllLines(hive).ToHashSet(StringComparer.Ordinal);
            packages.UnionWith(Files(Local(Option(arguments, "PackagePath")!)).SelectMany(File.ReadAllLines));
            File.WriteAllLines(hive, packages.Where(p => p.Length > 0));
        }

        return 0;

        static IEnumerable<string> Files(string path) => Directory.Exists(path) ? Directory.EnumerateFiles(path) : [path];
    }

    private static int Script(Dictionary<string, string> values, string script)
    {
        string Value(string name) => Local(values[name]);
        if (values.ContainsKey("NtlSource") && values.ContainsKey("NtlWorkFile"))
        {
            // Conversion de l'image de départ : toutes ses éditions, dans un autre fichier.
            Write(Value("NtlDestination"), File.ReadAllBytes(Value("NtlSource")));
        }
        else if (values.ContainsKey("NtlSource"))
        {
            CopyFolder(Value("NtlSource"), Value("NtlMedia"));
        }
        else if (values.ContainsKey("NtlStagingIso"))
        {
            using var disc = DiscImage.Open(Value("NtlIsoPath"));
            foreach (var file in disc.Files)
            {
                using var content = disc.OpenRead(file.Path)!;
                using var copy = new MemoryStream();
                content.CopyTo(copy);
                Write(Path.Combine(Value("NtlMedia"), Local(file.Path)), copy.ToArray());
            }
        }
        else if (values.TryGetValue("destination", out var destination) && script.Contains("$copy", StringComparison.Ordinal))
        {
            Directory.CreateDirectory(Local(destination));
            foreach (var file in Quoted().Matches(script).Select(m => Local(m.Groups[1].Value)).Where(File.Exists))
            {
                File.Copy(file, Path.Combine(Local(destination), Path.GetFileName(file)), overwrite: true);
            }
        }
        else if (values.ContainsKey("NtlWorkCopy"))
        {
            Write(Value("NtlWorkCopy"), File.ReadAllBytes(Value("NtlWinRe")));
        }
        else if (values.ContainsKey("NtlExport"))
        {
            File.Copy(Value("NtlExport"), Value("NtlWinRe"), overwrite: true);
        }
        else if (values.ContainsKey("NtlDestination"))
        {
            File.Move(Value("NtlWorkFile"), Value("NtlDestination"), overwrite: true);
        }
        else if (values.TryGetValue("NtlIsoPath", out var iso))
        {
            var disc = new TestIso(values["NtlLabel"]) { IsJoliet = true };
            var media = Value("NtlMedia");
            foreach (var file in Directory.EnumerateFiles(media, "*", SearchOption.AllDirectories))
            {
                disc.File(Path.GetRelativePath(media, file).Replace('\\', '/'), File.ReadAllBytes(file));
            }

            disc.Save(Local(iso));
        }

        return 0;
    }

    private static void Commit(string folder, string image, int index)
    {
        var images = Read(image);
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(folder, f).Replace('\\', '/'), File.ReadAllBytes);

        // Comme DISM : la révision de l'édition est celle de la mise à jour cumulative ajoutée.
        var version = Encoding.UTF8.GetString(files.GetValueOrDefault(Hive) ?? []).Split('\n').Where(p => p.Contains("RollupFix", StringComparison.Ordinal)).Select(p => string.Join('.', p.Split('~')[^1].Split('.')[..2])).LastOrDefault();
        images[index - 1] = images[index - 1] with { Version = version is null ? images[index - 1].Version : Written(version), Files = files };
        Save(image, images);
    }

    private static void Export(string source, int index, string destination) =>
        Save(destination, [.. File.Exists(destination) ? Read(destination) : [], Read(source)[index - 1]]);

    private sealed record Content(string Edition, string Version, string Language, Dictionary<string, byte[]> Files);

    private static List<Content> Read(string path)
    {
        var infos = WindowsImageReader.ReadEditions(path);
        using var image = new WimImage(new FileSource(path));
        return [.. infos.Select(i => new Content(i.EditionId!, $"{i.Build}.{i.ServicePackBuild}", i.DefaultLanguage!, image.Files(i.Index).ToDictionary(f => f.Path, f =>
        {
            using var content = image.Open(f);
            return content.Read(0, (int)content.Length);
        })))];
    }

    private static void Save(string path, List<Content> images) => images.Aggregate(new TestWim(), (wim, i) => wim.Image(i.Edition, i.Version, i.Language, i.Files)).Save(path);

    private static void Write(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    private static void CopyFolder(string source, string destination)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            Write(Path.Combine(destination, Path.GetRelativePath(source, file)), File.ReadAllBytes(file));
        }
    }

    private static string Local(string path) => LocalPathFileSystem.PathForThisComputer(path);

    private static string? Option(string arguments, string name) =>
        CommandLine.Split(arguments).FirstOrDefault(p => p.StartsWith($"/{name}:", StringComparison.OrdinalIgnoreCase))?[(name.Length + 2)..].Trim('"');

    private static Dictionary<string, string> Variables(string script) =>
        Assignment().Matches(script).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.First().Groups[2].Value.Replace("''", "'"));

    [GeneratedRegex("-File \"?([^\"]+\\.ps1)")]
    private static partial Regex ScriptFile();

    [GeneratedRegex(@"^\$(\w+) = '((?:[^']|'')*)'", RegexOptions.Multiline)]
    private static partial Regex Assignment();

    [GeneratedRegex("'([^'\n]+)'")]
    private static partial Regex Quoted();

    public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) => Empty<ImageServiceInfo>();

    public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) => Empty<ImageTaskInfo>();

    public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) => Empty<ImageSystemAppInfo>();

    public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) => Empty<ImageDriverInfo>();

    public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => Empty<ImageFileInfo>();

    public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => Task.FromResult(0L);

    public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default) => Task.FromResult<OfflineRegistryKey?>(null);

    public Task<IReadOnlyList<AppxPackageInfo>> GetProvisionedAppxAsync(DismImageRef image, CancellationToken cancellationToken = default) => Empty<AppxPackageInfo>();

    public Task<IReadOnlyList<CapabilityInfo>> GetCapabilitiesAsync(DismImageRef image, CancellationToken cancellationToken = default) => Empty<CapabilityInfo>();

    public Task<IReadOnlyList<FeatureInfo>> GetFeaturesAsync(DismImageRef image, CancellationToken cancellationToken = default) => Empty<FeatureInfo>();

    public Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(DismImageRef image, CancellationToken cancellationToken = default) => Empty<PackageInfo>();

    public Task<IReadOnlyList<DriverInfo>> GetDriversAsync(DismImageRef image, bool includeInbox = false, CancellationToken cancellationToken = default) => Empty<DriverInfo>();

    public Task MountAsync(string imageFile, int index, string mountDirectory, bool readOnly, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task UnmountAsync(string mountDirectory, bool commit, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        RunAsync($"/Unmount-Image /MountDir:\"{mountDirectory}\" {(commit ? "/Commit" : "/Discard")}", progress, null, cancellationToken);

    public Task CommitAsync(string mountDirectory, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task RemountAsync(string mountDirectory, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task CleanupMountpointsAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    private static Task<IReadOnlyList<T>> Empty<T>() => Task.FromResult<IReadOnlyList<T>>([]);
}
