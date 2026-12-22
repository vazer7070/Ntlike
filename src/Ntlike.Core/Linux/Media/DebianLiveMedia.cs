using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Media;

/// <summary>Debian live et dérivées (<c>live/</c>) : le système racine est refait.</summary>
public sealed class DebianLiveMedia : LayeredMedia
{
    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.DebianLive];
}
