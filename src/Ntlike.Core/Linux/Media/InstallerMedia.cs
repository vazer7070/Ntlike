using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Media;

/// <summary>Installeur sans système racine : les modifications sont jointes au support et appliquées à la fin de l'installation.</summary>
public sealed class InstallerMedia : LinuxMedia
{
    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.DebianInstaller, LinuxImageKind.Anaconda];

    public override IEnumerable<PlanStep> Plan(LinuxPlanContext context, IReadOnlyList<LinuxStep> steps) =>
        [Payload(context, steps, WinPath.Combine(context.Common.Layout.TempDirectory, "ntlike"))];
}
