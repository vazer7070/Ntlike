using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Media;

/// <summary>Système racine seul : squashfs, archive, distribution WSL.</summary>
public sealed class RootMedia : LayeredMedia
{
    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.RootFileSystem];
}
