using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Media;

/// <summary>Installeur sans système racine : les modifications sont jointes au support et exécutées à la fin de l'installation.</summary>
public abstract class InstallerMedia : LinuxMedia
{
    public override IEnumerable<PlanStep> Plan(LinuxPlanContext context, LinuxWork work) =>
    [
        Write(
            context, "Modifications à appliquer après l'installation", WinPath.Combine(context.Common.Layout.TempDirectory, "support"),
            [.. work.Content.Files, .. Payload(context, [.. work.Targets[0].Steps, .. work.Install])]),
    ];
}
