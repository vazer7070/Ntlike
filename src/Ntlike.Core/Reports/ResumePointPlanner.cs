using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Reports;

/// <summary>Point de reprise au milieu d'une édition (<see cref="PresetBuildOptions.ResumePoint"/>).</summary>
internal static class ResumePointPlanner
{
    /// <summary>Enregistre l'image sans la démonter, une fois finies les longues opérations de DISM.</summary>
    /// <param name="always">L'image est enregistrée même sans point de reprise demandé.</param>
    public static IEnumerable<PlanStep> Keep(PlanContext context, bool always = false)
    {
        var kind = context.Preset.Build.ResumePoint is ResumePointKind.None && always ? ResumePointKind.Commit : context.Preset.Build.ResumePoint;
        if (kind == ResumePointKind.None || context.Target is not { Kind: ImageTargetKind.Install, AlreadyMounted: false } target)
        {
            return [];
        }

        var copy = kind == ResumePointKind.Copy ? CopyFile(context, target) : null;
        List<PlanAction> actions = [DismCommand.Create(context, DismArgs.CommitImage(target.MountDirectory), $"Enregistrement de {target.Label}")];
        if (copy is not null)
        {
            actions.Add(new CopyAction(target.ImageFile, copy) { Recurse = false, Description = $"Copie de {WinPath.GetFileName(target.ImageFile)}" });
        }

        return
        [
            new PlanStep
            {
                Id = context.StepId("resume-point"),
                Title = "Point de reprise",
                Phase = PlanPhase.Cleanup,
                TargetLabel = target.Label,
                IsLongRunning = true,
                Actions = actions,
                Commits = new ScopeCommit(target.ScopeId, copy),
                DiskSpace = copy is null ? [] : [new DiskSpaceNeed(copy, DiskSpaceNeed.Media)],
            },
        ];
    }

    /// <summary>La copie ne sert plus une fois l'édition enregistrée.</summary>
    public static IEnumerable<PlanStep> Release(PlanContext context) =>
        context.Preset.Build.ResumePoint != ResumePointKind.Copy || context.Target is not { Kind: ImageTargetKind.Install, AlreadyMounted: false } target
            ? []
            :
            [
                new PlanStep
                {
                    Id = context.StepId("resume-point.release"),
                    Title = "Suppression du point de reprise",
                    Phase = PlanPhase.Cleanup,
                    TargetLabel = target.Label,
                    OnFailure = FailurePolicy.Continue,
                    Actions = [new DeletePathAction(CopyFile(context, target)) { Recurse = false }],
                },
            ];

    internal static string CopyFile(PlanContext context, ImageTarget target) =>
        WinPath.Combine(BuildJournals.FolderOf(context.Layout.Root, context.Identity.Id), $"point-{target.Index}.wim");
}
