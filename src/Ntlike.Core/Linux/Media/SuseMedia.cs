using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Media;

/// <summary>openSUSE et SLES : AutoYaST ou Agama, et étapes jointes au support.</summary>
public sealed class SuseMedia : InstallerMedia
{
    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.SuseInstaller];
}
