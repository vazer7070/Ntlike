using Ntlike.Core.Linux.Images.FileSystems;
using Ntlike.Core.Linux.Images.Probing;

namespace Ntlike.Core.Linux.Images;

/// <summary>
/// Reconnaît une image Linux d'après son contenu, sans montage, sans programme externe et sans droits : image ISO, dossier où elle a
/// été extraite, système racine seul (squashfs, erofs, archive, distribution WSL, dossier) ou disque. Rend null pour tout le reste :
/// une ISO de Windows, dont l'arborescence ISO 9660 ne montre qu'un README.TXT, suit son chemin habituel.
/// </summary>
public static class LinuxImageProbe
{
    /// <summary>Fin manquante tolérée : certains outils annoncent un remplissage qu'ils n'écrivent pas.</summary>
    private const long MissingEnd = 1024 * 1024;

    /// <summary>Extensions des fichiers qui peuvent être une image Linux.</summary>
    public static IReadOnlyList<string> Extensions { get; } =
    [
        ".iso", ".img", ".raw", ".qcow2", ".vhdx", ".vhd", ".vmdk", ".vdi", ".wsl", ".squashfs", ".sfs", ".erofs", ".tar", ".gz", ".tgz", ".xz", ".txz", ".zst", ".tzst",
    ];

    /// <summary>Image reconnue dans le fichier ou le dossier, ou null.</summary>
    /// <param name="path">Fichier ou dossier.</param>
    /// <exception cref="EndOfStreamException">Image Linux incomplète.</exception>
    /// <exception cref="IOException">Lecture impossible.</exception>
    public static LinuxImageInfo? Read(string path) => Read(path, null, default);

    /// <summary>Image reconnue dans le fichier ou le dossier, ou null. Seule une archive compressée demande plus d'un instant.</summary>
    /// <param name="path">Fichier ou dossier.</param>
    /// <param name="progress">Avancement, de 0 à 1.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static LinuxImageInfo? Read(string path, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Directory.Exists(path))
        {
            return ReadFolder(path);
        }

        using var source = new FileSource(path);
        if (Iso9660Image.IsIso(source))
        {
            return ReadIso(source);
        }

        if (source.Length < 1024)
        {
            return ArchiveProbe.Read(path, progress, cancellationToken);
        }

        if (SquashFsInfo.Read(source) is not null || Erofs.IsErofs(source))
        {
            return ReadRoot(source, path);
        }

        return DiskProbe.Read(source) ?? ArchiveProbe.Read(path, progress, cancellationToken);
    }

    private static LinuxImageInfo? ReadIso(FileSource source)
    {
        LinuxImageInfo? image;
        long missing;
        try
        {
            using var media = new IsoMedia(source);
            missing = media.VolumeSize - source.Length;
            image = MediaProbe.Read(media);
        }
        catch (EndOfStreamException) when (source.Length < 1024 * 1024)
        {
            return null;
        }

        return image is not null && (missing > MissingEnd || image.Layers.Any(l => l.Offset + l.Size > source.Length)) ? throw ImageSource.Truncated() : image;
    }

    private static LinuxImageInfo? ReadFolder(string path)
    {
        using var media = new FolderMedia(path);
        if (MediaProbe.Read(media) is { } image)
        {
            return image;
        }

        if (!media.HasFolder("etc") || !media.HasFolder("usr"))
        {
            return null;
        }

        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        using var root = new LinuxDirectoryRoot(path);
        return RootIdentity.Describe(
            new LinuxImageInfo { Kind = LinuxImageKind.RootFileSystem, Layers = [new LinuxLayer(name, 0, 0) { Path = string.Empty, Format = LinuxLayerFormat.Directory }] }, root);
    }

    private static LinuxImageInfo ReadRoot(FileSource source, string path)
    {
        var layer = new LinuxLayer(ArchiveProbe.NameOf(path), 0, source.Length) { Format = LayerOpener.FormatOf(source) };
        using var root = LayerOpener.Open([layer], _ => source.Slice(0, source.Length));
        return RootIdentity.Describe(new LinuxImageInfo { Kind = LinuxImageKind.RootFileSystem, Layers = [layer] }, root);
    }
}
