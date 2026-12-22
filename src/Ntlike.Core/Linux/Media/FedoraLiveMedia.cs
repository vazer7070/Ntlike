using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Media;

/// <summary>Fedora live et dérivées (<c>LiveOS/</c>) : le système racine est refait.</summary>
public sealed class FedoraLiveMedia : LayeredMedia
{
    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.LiveOs];
}
