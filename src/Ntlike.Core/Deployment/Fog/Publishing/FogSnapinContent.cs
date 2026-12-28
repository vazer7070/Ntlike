using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.PostSetup;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Fog.Publishing;

/// <summary>
/// Contenu du paquet d'un snapin : les fichiers écrits par NTLike et l'installateur, pris dans son fichier d'origine, dans le
/// dossier où la construction l'a récupéré ou, à défaut, dans le paquet déjà fait. Le nom du paquet sur le serveur porte une
/// empreinte de son contenu : le même contenu n'est pas envoyé deux fois.
/// </summary>
/// <remarks>
/// Noms des entrées avec des <c>/</c> : l'agent FOG ne reconnaît un dossier qu'à ce signe final. Ordre et dates sont fixes : le même
/// contenu donne le même paquet.
/// </remarks>
internal sealed class FogSnapinContent : IDisposable
{
    private const string CommentPrefix = "ntlike:1:";
    private const int BufferSize = 1 << 20;

    private static readonly DateTimeOffset EntryDate = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly FogSnapinPackage _package;
    private readonly List<Entry> _entries;
    private readonly ZipArchive? _previous;
    private readonly string _fingerprint;
    private readonly string? _reusableZip;

    private FogSnapinContent(FogSnapinPackage package, List<Entry> entries, ZipArchive? previous, string? previousPath, bool isMissingInstaller, CancellationToken cancellationToken)
    {
        _package = package;
        _entries = entries;
        _previous = previous;
        IsMissingInstaller = isMissingInstaller;
        _fingerprint = Fingerprint(entries, cancellationToken);
        _reusableZip = previous is not null && previous.Comment == Comment ? previousPath : null;
    }

    /// <summary>Nom du fichier sur le serveur.</summary>
    public string FileName => _package.PackageName + "-" + _fingerprint[..12] + ".zip";

    /// <summary>L'installateur vient d'Internet et n'a pas été récupéré ici : le poste le téléchargera.</summary>
    public bool IsMissingInstaller { get; }

    private string Comment => CommentPrefix + _fingerprint + ":" + _package.Origin;

    /// <summary>Taille de l'installateur sur cet ordinateur, en octets ; 0 s'il n'y est pas.</summary>
    public static long InstallerSize(FogSnapinPackage package, FogSnapinSources sources)
    {
        using var previous = OpenPrevious(sources.PreviousPackage);
        return Installer(package, sources, previous)?.Sum(e => e.Length) ?? 0;
    }

    /// <summary>Contenu disponible sur cet ordinateur ; null si le fichier d'installation local est introuvable.</summary>
    /// <param name="package">Snapin.</param>
    /// <param name="secretArguments">Arguments secrets en clair, si le logiciel en a.</param>
    /// <param name="sources">Emplacements où chercher l'installateur.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="IOException">Fichier illisible.</exception>
    public static FogSnapinContent? Find(FogSnapinPackage package, string? secretArguments, FogSnapinSources sources, CancellationToken cancellationToken)
    {
        var previous = OpenPrevious(sources.PreviousPackage);
        try
        {
            var installer = Installer(package, sources, previous, cancellationToken);
            if (installer is null && package.Source is not null)
            {
                previous?.Dispose();
                return null;
            }

            var entries = package.GeneratedFiles(secretArguments).Select(f => new Entry(f.Name, f.Content.Length, () => new MemoryStream(f.Content, writable: false)))
                .Concat(installer ?? [])
                .OrderBy(e => e.Name, StringComparer.Ordinal)
                .ToList();
            return new FogSnapinContent(package, entries, previous, sources.PreviousPackage, installer is null, cancellationToken);
        }
        catch
        {
            previous?.Dispose();
            throw;
        }
    }

    public void Dispose() => _previous?.Dispose();

    /// <summary>SHA-512 du paquet déjà fait s'il a ce contenu ; null sinon.</summary>
    public async Task<string?> PackageHashAsync(CancellationToken cancellationToken)
    {
        if (_reusableZip is null)
        {
            return null;
        }

        var stream = OpenShared(_reusableZip);
        await using (stream.ConfigureAwait(false))
        {
            return await HashAsync(stream, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Ouvre le paquet, fait au besoin dans un fichier temporaire supprimé à la fermeture.</summary>
    public async Task<Stream> OpenPackageAsync(CancellationToken cancellationToken)
    {
        if (_reusableZip is not null)
        {
            return OpenShared(_reusableZip);
        }

        var stream = new FileStream(
            Path.Combine(Path.GetTempPath(), "ntlike-" + Guid.NewGuid().ToString("N") + ".zip"),
            FileOptionsFor(FileMode.CreateNew, FileOptions.DeleteOnClose | FileOptions.Asynchronous));
        try
        {
            await WriteAsync(stream, null, cancellationToken).ConfigureAwait(false);
            stream.Position = 0;
            return stream;
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Écrit le paquet ; un paquet du même nom n'est remplacé qu'une fois le nouveau complet.</summary>
    /// <param name="path">Fichier zip.</param>
    /// <param name="progress">Avancement, de 0 à 100.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task SaveAsync(string path, Action<double>? progress, CancellationToken cancellationToken)
    {
        if (_reusableZip == path)
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        try
        {
            var stream = new FileStream(temporary, FileOptionsFor(FileMode.Create, FileOptions.Asynchronous));
            await using (stream.ConfigureAwait(false))
            {
                await WriteAsync(stream, progress, cancellationToken).ConfigureAwait(false);
            }

            _previous?.Dispose();
            FileTree.Replace(temporary, path);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    /// <summary>SHA-512 en hexadécimal minuscule, forme de FOG ; le flux est replacé au début.</summary>
    public static async Task<string> HashAsync(Stream stream, CancellationToken cancellationToken)
    {
        var hash = await SHA512.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        stream.Position = 0;
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>Un paquet à secrets n'est lisible que de son auteur.</summary>
    private FileStreamOptions FileOptionsFor(FileMode mode, FileOptions options)
    {
        var result = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Options = options };
        if (_package.SecretPurpose is not null && !OperatingSystem.IsWindows())
        {
            result.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return result;
    }

    private async Task WriteAsync(Stream stream, Action<double>? progress, CancellationToken cancellationToken)
    {
        var total = Math.Max(1, _entries.Sum(e => e.Length));
        long done = 0;
        var buffer = new byte[BufferSize];
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true) { Comment = Comment };
        foreach (var file in _entries)
        {
            var entry = archive.CreateEntry(file.Name, CompressionLevel.Optimal);
            entry.LastWriteTime = EntryDate;
            if (file.Open is null)
            {
                continue;
            }

            using var source = file.Open();
            using var target = entry.Open();
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                done += read;
                progress?.Invoke(100.0 * Math.Min(done, total) / total);
            }
        }
    }

    /// <summary>Fichiers de l'installateur ; vide s'il n'y en a pas, null s'ils manquent.</summary>
    private static List<Entry>? Installer(FogSnapinPackage package, FogSnapinSources sources, ZipArchive? previous, CancellationToken cancellationToken = default)
    {
        if (package.Source is not null)
        {
            if (sources.Source is { } source && File.Exists(source))
            {
                return package.CopyFolder && Path.GetDirectoryName(Path.GetFullPath(source)) is { } folder
                    ? Folder(package, folder)
                    : [FileEntry(package, package.FileName, new FileInfo(source))];
            }
        }
        else if (package.Download is { } download)
        {
            if (sources.DownloadDirectory is { } directory
                && (sources.ChecksContent ? SoftwareDownloader.IsIntact(download, directory, cancellationToken) : SoftwareDownloader.IsComplete(download, directory)))
            {
                return package.CopiesDownloadFolder ? Folder(package, directory) : [FileEntry(package, package.FileName, new FileInfo(Path.Combine(directory, download.FileName!)))];
            }
        }
        else
        {
            return [];
        }

        return FromPrevious(package, previous);
    }

    private static List<Entry> Folder(FogSnapinPackage package, string folder)
    {
        var root = new DirectoryInfo(folder);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None, IgnoreInaccessible = false };
        var entries = root.EnumerateFiles("*", options).Select(f => FileEntry(package, Relative(f.FullName), f)).ToList();
        entries.AddRange(root.EnumerateDirectories("*", options)
            .Where(d => !d.EnumerateFileSystemInfos().Any())
            .Select(d => new Entry(package.FilesPrefix + Relative(d.FullName) + "/", 0, null)));
        return entries;

        string Relative(string path) => Path.GetRelativePath(root.FullName, path).Replace('\\', '/');
    }

    private static Entry FileEntry(FogSnapinPackage package, string name, FileInfo file) => new(package.FilesPrefix + name, file.Length, () => OpenShared(file.FullName));

    private static List<Entry>? FromPrevious(FogSnapinPackage package, ZipArchive? previous)
    {
        if (previous is null || !previous.Comment.StartsWith(CommentPrefix, StringComparison.Ordinal) || !previous.Comment.EndsWith(":" + package.Origin, StringComparison.Ordinal))
        {
            return null;
        }

        var entries = previous.Entries
            .Where(e => e.FullName.StartsWith(package.FilesPrefix, StringComparison.Ordinal))
            .Select(e => new Entry(e.FullName, e.Length, e.FullName.EndsWith('/') ? null : e.Open))
            .ToList();
        return entries.Count == 0 ? null : entries;
    }

    private static ZipArchive? OpenPrevious(string? path)
    {
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        var stream = OpenShared(path);
        try
        {
            return new ZipArchive(stream, ZipArchiveMode.Read);
        }
        catch (InvalidDataException)
        {
            // Paquet incomplet : il sera refait.
            stream.Dispose();
            return null;
        }
    }

    private static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);

    private static string Fingerprint(List<Entry> entries, CancellationToken cancellationToken)
    {
        using var total = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var length = new byte[4];
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Encoding.UTF8.GetBytes(entry.Name);
            BinaryPrimitives.WriteInt32LittleEndian(length, name.Length);
            total.AppendData(length);
            total.AppendData(name);
            if (entry.Open is not null)
            {
                using var stream = entry.Open();
                total.AppendData(SHA256.HashData(stream));
            }
        }

        return Convert.ToHexStringLower(total.GetHashAndReset());
    }

    /// <summary>Entrée du paquet ; <paramref name="Open"/> est null pour un dossier vide.</summary>
    private sealed record Entry(string Name, long Length, Func<Stream>? Open);
}

/// <summary>Emplacements, sur cet ordinateur, où trouver l'installateur d'un snapin.</summary>
/// <param name="Source">Fichier d'installation local.</param>
/// <param name="DownloadDirectory">Dossier où la construction récupère un installateur d'Internet.</param>
/// <param name="PreviousPackage">Paquet déjà fait.</param>
internal sealed record FogSnapinSources(string? Source, string? DownloadDirectory, string? PreviousPackage)
{
    /// <summary>Compare l'installateur récupéré à son empreinte ; faux pour un aperçu.</summary>
    public bool ChecksContent { get; init; }
}
