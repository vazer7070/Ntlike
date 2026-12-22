using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Media;

/// <summary>Installeur Debian : preseed et étapes jointes au support.</summary>
public sealed class DebianInstallerMedia : InstallerMedia
{
    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.DebianInstaller];
}
