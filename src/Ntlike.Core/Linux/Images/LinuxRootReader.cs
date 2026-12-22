using Ntlike.Core.Linux.Images.Disks;
using Ntlike.Core.Linux.Images.FileSystems;

namespace Ntlike.Core.Linux.Images;

/// <summary>
/// Lecteur des systèmes racines : couches squashfs, erofs et ext4 lues dans l'image ou dans le dossier où elle est extraite, partition
/// d'un disque, archive, dossier. Rien n'est monté ; seule une archive compressée passe par un fichier temporaire.
/// </summary>
public sealed class LinuxRootReader : ILinuxRootReader
{
    /// <exception cref="InvalidDataException">Contenu abîmé.</exception>
    /// <exception cref="NotSupportedException">Système de fichiers ou compression que NTLike ne lit pas.</exception>
    public Task<ILinuxRoot?> OpenAsync(string imagePath, LinuxImageInfo image, LinuxTarget target, CancellationToken cancellationToken = default) =>
        OpenAsync(imagePath, image, target, null, cancellationToken);

    /// <inheritdoc cref="OpenAsync(string, LinuxImageInfo, LinuxTarget, CancellationToken)"/>
    /// <param name="imagePath">Fichier ou dossier de l'image.</param>
    /// <param name="image">Image reconnue.</param>
    /// <param name="target">Système à lire.</param>
    /// <param name="progress">Avancement, de 0 à 1, pour une archive compressée.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public Task<ILinuxRoot?> OpenAsync(string imagePath, LinuxImageInfo image, LinuxTarget target, IProgress<double>? progress, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(target);
        return target.Layers.Count == 0 ? Task.FromResult<ILinuxRoot?>(null) : Task.Run<ILinuxRoot?>(() => Open(imagePath, image, target.Layers, progress, cancellationToken), cancellationToken);
    }

    private static LinuxRoot Open(string path, LinuxImageInfo image, IReadOnlyList<LinuxLayer> layers, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        switch (layers[0].Format)
        {
            case LinuxLayerFormat.Directory:
                return new LinuxDirectoryRoot(path);
            case LinuxLayerFormat.Archive:
                return TarRoot.Open(path, progress, cancellationToken);
        }

        if (Directory.Exists(path))
        {
            return LayerOpener.Open(layers, layer => new FileSource(Path.Combine(path, layer.Path ?? string.Empty)));
        }

        var file = new FileSource(path);
        if (image.Kind != LinuxImageKind.Disk)
        {
            return LayerOpener.Open(layers, layer => file.Slice(layer.Offset, layer.Size), file);
        }

        ImageSource disk;
        try
        {
            disk = VirtualDisk.Open(file);
        }
        catch
        {
            file.Dispose();
            throw;
        }

        return LayerOpener.Open(layers, layer => disk.Slice(layer.Offset, layer.Size), disk, file);
    }
}
