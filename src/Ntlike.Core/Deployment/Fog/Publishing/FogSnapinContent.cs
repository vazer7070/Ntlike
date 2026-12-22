using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Ntlike.Core.Deployment.Fog.Publishing;

/// <summary>
/// Contenu d'un paquet de snapin : celui de la construction, ou un paquet fait à partir des fichiers d'installation. Son nom sur
/// le serveur porte une empreinte des fichiers qu'il contient : un paquet reconstruit à l'identique n'est pas envoyé de nouveau.
/// </summary>
internal sealed class FogSnapinContent
{
    private static readonly DateTimeOffset EntryDate = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly string? _zipPath;
    private readonly IReadOnlyList<(string Name, Func<Stream> Open)> _files;

    private FogSnapinContent(FogSnapinPackage package, string? zipPath, IReadOnlyList<(string Name, Func<Stream> Open)> files, string fingerprint)
    {
        _zipPath = zipPath;
        _files = files;
        FileName = package.FolderName + "-" + fingerprint[..12] + ".zip";
    }

    /// <summary>Nom du fichier sur le serveur.</summary>
    public string FileName { get; }

    /// <summary>Contenu disponible sur cet ordinateur ; null si ni le paquet ni les fichiers d'installation n'y sont.</summary>
    public static FogSnapinContent? Find(FogSnapinPackage package, string? snapinsDirectory, CancellationToken cancellationToken)
    {
        if (snapinsDirectory is not null && Path.Combine(snapinsDirectory, package.ZipFileName) is var zip && File.Exists(zip))
        {
            using var archive = ZipFile.OpenRead(zip);
            var entries = archive.Entries
                .Where(e => !e.FullName.EndsWith('/') && !e.FullName.EndsWith('\\'))
                .Select(e => (Name: e.FullName.Replace('\\', '/'), Open: (Func<Stream>)e.Open))
                .ToList();
            return new FogSnapinContent(package, zip, [], Fingerprint(entries, cancellationToken));
        }

        var files = new List<(string Name, Func<Stream> Open)>();
        if (package.Source is { } source)
        {
            if (!File.Exists(source))
            {
                return null;
            }

            if (package.Software.CopyWholeFolder && Path.GetDirectoryName(Path.GetFullPath(source)) is { } folder)
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None };
                files.AddRange(Directory.EnumerateFiles(folder, "*", options)
                    .Select(f => (Path.GetRelativePath(folder, f).Replace('\\', '/'), (Func<Stream>)(() => File.OpenRead(f)))));
            }
            else
            {
                files.Add((package.FileName!, () => File.OpenRead(source)));
            }
        }

        files.RemoveAll(f => string.Equals(f.Name, FogSnapinPackage.WrapperFileName, StringComparison.OrdinalIgnoreCase));
        files.Add((FogSnapinPackage.WrapperFileName, () => new MemoryStream(Encoding.ASCII.GetBytes(package.Wrapper))));
        return new FogSnapinContent(package, null, files, Fingerprint(files, cancellationToken));
    }

    /// <summary>SHA-512 du paquet de la construction ; null s'il n'y en a pas.</summary>
    public async Task<string?> PackageHashAsync(CancellationToken cancellationToken)
    {
        if (_zipPath is null)
        {
            return null;
        }

        var stream = File.OpenRead(_zipPath);
        await using (stream.ConfigureAwait(false))
        {
            return await HashAsync(stream, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Ouvre le paquet, fait au besoin dans un fichier temporaire supprimé à la fermeture.</summary>
    public async Task<Stream> OpenPackageAsync(CancellationToken cancellationToken)
    {
        if (_zipPath is not null)
        {
            return File.OpenRead(_zipPath);
        }

        var stream = new FileStream(
            Path.Combine(Path.GetTempPath(), "ntlike-" + Guid.NewGuid().ToString("N") + ".zip"),
            new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Options = FileOptions.DeleteOnClose | FileOptions.Asynchronous });
        try
        {
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, open) in Sorted(_files))
                {
                    var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                    entry.LastWriteTime = EntryDate;
                    using var target = entry.Open();
                    using var source = open();
                    await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
                }
            }

            stream.Position = 0;
            return stream;
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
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

    private static IEnumerable<(string Name, Func<Stream> Open)> Sorted(IEnumerable<(string Name, Func<Stream> Open)> files) =>
        files.OrderBy(f => f.Name, StringComparer.Ordinal);

    private static string Fingerprint(IEnumerable<(string Name, Func<Stream> Open)> files, CancellationToken cancellationToken)
    {
        using var total = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var length = new byte[4];
        foreach (var (name, open) in Sorted(files))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = Encoding.UTF8.GetBytes(name);
            BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            total.AppendData(length);
            total.AppendData(bytes);
            using var stream = open();
            total.AppendData(SHA256.HashData(stream));
        }

        return Convert.ToHexStringLower(total.GetHashAndReset());
    }
}
