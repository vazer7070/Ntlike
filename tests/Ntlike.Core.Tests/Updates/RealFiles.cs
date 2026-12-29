using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Execution;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Execution;

namespace Ntlike.Core.Tests.Updates;

/// <summary>Fichiers de mises à jour écrits par les tests, que les vrais outils savent ouvrir.</summary>
internal static class RealFiles
{
    /// <summary>L'outil d'extraction est là : <c>expand.exe</c> sous Windows, <c>cabextract</c> ailleurs.</summary>
    public static bool CanExtract { get; } = OperatingSystem.IsWindows()
        || (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator).Any(d => File.Exists(Path.Combine(d, "cabextract")));

    /// <summary>CAB non compressé.</summary>
    public static byte[] Cabinet(params (string Name, byte[] Content)[] files)
    {
        var data = files.SelectMany(f => f.Content).ToArray();
        var blocks = data.Length == 0 ? [[]] : data.Chunk(32768).ToList();
        var names = files.Select(f => Encoding.ASCII.GetBytes(f.Name.Replace('/', '\\') + "\0")).ToList();
        const int FilesOffset = 44;
        var dataOffset = FilesOffset + names.Sum(n => 16 + n.Length);
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory);
        writer.Write("MSCF"u8);
        writer.Write(0);
        writer.Write(dataOffset + blocks.Sum(b => 8 + b.Length));
        writer.Write(0);
        writer.Write(FilesOffset);
        writer.Write(0);
        writer.Write((byte)3);
        writer.Write((byte)1);
        writer.Write((ushort)1);
        writer.Write((ushort)files.Length);
        writer.Write(0);
        writer.Write((ushort)0);
        writer.Write(dataOffset);
        writer.Write((ushort)blocks.Count);
        writer.Write((ushort)0);
        var offset = 0;
        foreach (var (file, name) in files.Zip(names))
        {
            writer.Write(file.Content.Length);
            writer.Write(offset);
            writer.Write((ushort)0);
            writer.Write((ushort)0x5C21);
            writer.Write((ushort)0);
            writer.Write((ushort)0x20);
            writer.Write(name);
            offset += file.Content.Length;
        }

        foreach (var block in blocks)
        {
            writer.Write(0);
            writer.Write((ushort)block.Length);
            writer.Write((ushort)block.Length);
            writer.Write(block);
        }

        return memory.ToArray();
    }

    /// <summary>Paquet : un cabinet dont le manifeste annonce l'identité.</summary>
    public static byte[] Package(string name, string version, string kb) =>
        Cabinet(("update.mum", Encoding.UTF8.GetBytes(InstalledUpdateTests.Manifest($"<package identifier=\"{kb}\"/>", string.Empty, version, name))), ("contenu.txt", "contenu"u8.ToArray()));

    /// <summary>Fichier qui se présente comme un programme de cette version.</summary>
    public static byte[] Program(string version, string text = "")
    {
        var parsed = Version.Parse(version);
        var bytes = new byte[256];
        "MZ"u8.CopyTo(bytes);
        Encoding.Unicode.GetBytes("VS_VERSION_INFO").CopyTo(bytes, 94);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(128), 0xFEEF04BD);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(132), 0x00010000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(136), (uint)((parsed.Major << 16) | parsed.Minor));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(140), (uint)((parsed.Build << 16) | parsed.Revision));
        return [.. bytes, .. Encoding.UTF8.GetBytes(text)];
    }

    public static string Write(string root, string relative, byte[] content)
    {
        var path = Path.Combine([root, .. relative.Split('\\', '/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }
}

/// <summary>
/// Programmes réels. Hors de Windows, <c>cabextract</c> se conduit comme <c>expand.exe</c>, qui donne le nom du cabinet au fichier d'un cabinet
/// qui n'en contient qu'un.
/// </summary>
internal sealed class ExpandRunner : IProcessRunner
{
    private readonly ProcessRunner _runner = new();

    public async Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
    {
        if (request.FileName != "cabextract")
        {
            return await _runner.RunAsync(request, outputLine, cancellationToken);
        }

        var paths = Regex.Matches(request.Arguments, "\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        var (output, cabinet) = (paths[0], paths[1]);
        if (!File.ReadAllBytes(cabinet).AsSpan().StartsWith("MSCF"u8))
        {
            var copy = Path.Combine(output, Path.GetFileName(cabinet));
            if (copy != cabinet)
            {
                File.Copy(cabinet, copy, overwrite: true);
            }

            return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        }

        using var apart = new TempDirectory();
        var result = await _runner.RunAsync(request with { Arguments = request.Arguments.Replace($"\"{output}\"", $"\"{apart.FullName}\"", StringComparison.Ordinal) }, outputLine, cancellationToken);
        var files = Directory.GetFiles(apart.FullName, "*", SearchOption.AllDirectories);
        foreach (var file in files)
        {
            var target = Path.Combine(output, files.Length == 1 ? Path.GetFileName(cabinet) : Path.GetRelativePath(apart.FullName, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(file, target, overwrite: true);
        }

        return result;
    }
}

/// <summary>Contexte d'une action : disque et programmes réels, services donnés.</summary>
internal sealed class RealContext(params object[] services) : IHostedActionContext
{
    public List<string> Messages { get; } = [];

    public List<string> Warnings { get; } = [];

    public List<ReportEntry> Entries { get; } = [];

    public IProcessRunner Processes { get; init; } = new ExpandRunner();

    public IFileSystem Files { get; } = new PhysicalFileSystem();

    public IToolLocator Tools => DefaultToolLocator.Instance;

    public T? GetService<T>()
        where T : class => services.OfType<T>().FirstOrDefault();

    public void Report(string message) => Messages.Add(message);

    public void ReportProgress(double percent)
    {
    }

    public void Warn(string message) => Warnings.Add(message);

    public void Contribute(ReportEntry entry) => Entries.Add(entry);
}

/// <summary>Image dont seuls les paquets sont connus.</summary>
internal sealed class PackagesOnly(params ImageCbsPackageInfo[] packages) : IImageInventory
{
    public Dictionary<string, ImageCbsPackageInfo[]> ByFolder { get; } = [];

    public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ImageCbsPackageInfo>>(ByFolder.GetValueOrDefault(Path.GetFileName(imageRoot)) ?? packages);

    public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) => Empty<ImageServiceInfo>();

    public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) => Empty<ImageTaskInfo>();

    public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) => Empty<ImageSystemAppInfo>();

    public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) => Empty<ImageDriverInfo>();

    public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => Empty<ImageFileInfo>();

    public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => Task.FromResult(0L);

    public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default) => Task.FromResult<OfflineRegistryKey?>(null);

    private static Task<IReadOnlyList<T>> Empty<T>() => Task.FromResult<IReadOnlyList<T>>([]);
}

/// <summary>Test qui extrait un vrai cabinet.</summary>
public sealed class CabinetFactAttribute : FactAttribute
{
    public CabinetFactAttribute()
    {
        if (!RealFiles.CanExtract)
        {
            Skip = "cabextract est introuvable.";
        }
    }
}

/// <inheritdoc cref="CabinetFactAttribute"/>
public sealed class CabinetTheoryAttribute : TheoryAttribute
{
    public CabinetTheoryAttribute()
    {
        if (!RealFiles.CanExtract)
        {
            Skip = "cabextract est introuvable.";
        }
    }
}
