using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Deployment.Network;

/// <summary>Noyau et initrd de l'installeur Debian prévus pour le réseau, absents de ses ISO.</summary>
public static class LinuxNetworkBootFiles
{
    private static readonly string[] Names = ["linux", "initrd.gz"];

    /// <summary>Adresse des fichiers chez la distribution, avec leur liste d'empreintes et leur nom dans cette liste ; null si l'image ne dit pas laquelle.</summary>
    public static (string Folder, string Sums, string Prefix)? Published(LinuxImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image is not { Codename: { Length: > 0 } codename, Architecture: { Length: > 0 } architecture })
        {
            return null;
        }

        var isUbuntu = image.Distribution == "ubuntu";

        // Depuis 20.04, Ubuntu range l'installeur Debian à part.
        var images = isUbuntu
            ? $"http://archive.ubuntu.com/ubuntu/dists/{codename}/main/installer-{architecture}/current/{(codename == "focal" ? "legacy-images" : "images")}"
            : $"https://deb.debian.org/debian/dists/{codename}/main/installer-{architecture}/current/images";
        var prefix = $"netboot/{(isUbuntu ? "ubuntu" : "debian")}-installer/{architecture}";
        return ($"{images}/{prefix}", images + "/SHA256SUMS", prefix);
    }

    /// <summary>Fichiers prêts sur l'ordinateur ; null si l'image a les siens.</summary>
    /// <param name="media">Image.</param>
    /// <param name="source">Dossier ou adresse du preset ; null = la distribution.</param>
    /// <param name="work">Dossier de travail.</param>
    /// <param name="context">Contexte de l'opération.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static async Task<(string Kernel, string Initrd)?> GetAsync(LinuxNetworkMedia media, string? source, string work, IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(context);
        source = string.IsNullOrWhiteSpace(source) ? null : source.Trim().TrimEnd('/');
        if (media.Image.Kind != LinuxImageKind.DebianInstaller || (source is null && !media.NeedsBootFiles))
        {
            return null;
        }

        if (source is not null && !source.Contains("://", StringComparison.Ordinal))
        {
            var folder = LocalPathFileSystem.PathForThisComputer(source);
            var kernel = new[] { "linux", "vmlinuz" }.Select(n => Path.Combine(folder, n)).FirstOrDefault(File.Exists);
            var initrd = Path.Combine(folder, "initrd.gz");
            return kernel is not null && File.Exists(initrd) ? (kernel, initrd) : throw new FileNotFoundException($"linux et initrd.gz attendus dans {folder}.");
        }

        var published = Published(media.Image);
        var address = source ?? published?.Folder ?? throw new InvalidDataException("Version de Debian inconnue : indiquez deployment.pxe.linux.bootFiles.");
        Directory.CreateDirectory(work);
        using var client = context.GetService<FileDownloader>() is null ? DownloadHttp.CreateClient() : null;
        var downloader = context.GetService<FileDownloader>() ?? new FileDownloader(client!);
        IReadOnlyDictionary<string, string> sums = new Dictionary<string, string>();
        if (source is null)
        {
            var list = Path.Combine(work, "SHA256SUMS");
            File.Delete(list);
            await downloader.DownloadAsync(new DownloadRequest { Address = published!.Value.Sums, Destination = list, AllowInsecure = true }, null, cancellationToken).ConfigureAwait(false);
            sums = ReadSums(await File.ReadAllTextAsync(list, cancellationToken).ConfigureAwait(false));
        }

        foreach (var name in Names)
        {
            var destination = Path.Combine(work, name);
            File.Delete(destination);
            await downloader.DownloadAsync(
                new DownloadRequest { Address = $"{address}/{name}", Destination = destination, Sha256 = sums.GetValueOrDefault($"{published?.Prefix}/{name}"), AllowInsecure = true }, null, cancellationToken).ConfigureAwait(false);
            context.Report($"{name} : {FrenchFormat.Size(new FileInfo(destination).Length)}, {new Uri(address).Host}");
        }

        return (Path.Combine(work, Names[0]), Path.Combine(work, Names[1]));
    }

    /// <summary>Empreintes par chemin : le même nom de fichier revient dans plusieurs dossiers.</summary>
    internal static IReadOnlyDictionary<string, string> ReadSums(string text) => text.Split('\n')
        .Select(l => l.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        .Where(p => p.Length == 2 && p[0].Length == 64)
        .GroupBy(p => p[1].TrimStart('*').TrimStart('.').TrimStart('/'), StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.First()[0].ToLowerInvariant(), StringComparer.Ordinal);
}
