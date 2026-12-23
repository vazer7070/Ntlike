using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Media;

/// <summary>Fedora live et dérivées (<c>LiveOS/</c>) : Anaconda et Calamares copient le système refait.</summary>
public sealed class FedoraLiveMedia : LiveRootMedia
{
    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.LiveOs];
}
