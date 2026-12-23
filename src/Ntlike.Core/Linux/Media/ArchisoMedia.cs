using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Media;

/// <summary>Arch Linux et dérivées (<c>arch/</c>).</summary>
/// <remarks>
/// archinstall ne copie pas la session live : il pose un système neuf. Une installation préparée y exécute donc les étapes du preset, et la session
/// live ne les reçoit que si <c>linux.image.modifyLive</c> le demande. Calamares (EndeavourOS, Manjaro) copie la session, comme chez Fedora.
/// </remarks>
public sealed class ArchisoMedia : LiveRootMedia
{
    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.Archiso];

    private protected override IReadOnlyList<LinuxStep> LiveSteps(LinuxPlanContext context, LinuxTargetWork part) =>
        IsInstalledApart(context) && !context.Options.Image.ModifyLive ? [] : part.Steps;

    private protected override IReadOnlyList<LinuxStep> InstallSteps(LinuxPlanContext context, LinuxWork work) =>
        IsInstalledApart(context) ? [.. work.Targets[0].Steps.Concat(work.Install).OrderBy(s => s.Stage)] : work.Install;

    private protected override bool NeedsHook(LinuxPlanContext context) => !IsInstalledApart(context);

    private protected override string Finish(LinuxPlanContext context, bool isRebuilt) =>
        isRebuilt && context.Image.Layers[^1].Path is { } path ? $"ntl_archiso_sums \"$SOURCE\" {LinuxShell.Quote(path)}" : string.Empty;

    private static bool IsInstalledApart(LinuxPlanContext context) => context is { Options.Install.Enabled: true, Image.Installer: LinuxInstaller.Archinstall };
}
