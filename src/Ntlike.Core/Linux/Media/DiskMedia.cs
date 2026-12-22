using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Media;

/// <summary>Disque : ses systèmes de fichiers sont modifiés sur place, dans une copie.</summary>
public sealed class DiskMedia : LayeredMedia
{
    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.Disk];
}
