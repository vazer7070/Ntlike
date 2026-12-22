using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Media;

/// <summary>Fedora, RHEL et dérivées : kickstart et étapes jointes au support.</summary>
public sealed class AnacondaMedia : InstallerMedia
{
    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.Anaconda];
}
