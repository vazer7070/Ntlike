namespace Ntlike.Core.Linux.Images;

/// <summary>Lecteur des systèmes racines : couches squashfs lues dans l'image.</summary>
public sealed class LinuxRootReader : ILinuxRootReader
{
    public Task<ILinuxRoot?> OpenAsync(string imagePath, LinuxImageInfo image, LinuxTarget target, CancellationToken cancellationToken = default) =>
        Task.FromResult<ILinuxRoot?>(null);
}
