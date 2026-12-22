using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Planning;

/// <summary>
/// Plan d'une image Linux : les modules décrivent des <see cref="LinuxStep"/>, le type d'image (<see cref="LinuxMedia"/>) décide où elles
/// s'exécutent, puis viennent les planificateurs communs (PXE, FOG).
/// </summary>
public static class LinuxPlanBuilder
{
    public static BuildPlan Build(Preset preset, BuildRequest request, ISecretResolver secrets, IToolLocator tools, IPlanInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(request);
        var layout = new WorkspaceLayout(request.WorkspaceRoot);
        var common = new PlanContext(preset, request, layout, secrets, tools, inputs);
        var plan = new BuildPlan
        {
            Title = $"NTLike — {preset.Name}",
            PresetName = preset.Name,
            PresetFile = request.PresetFile,
            System = PresetSystem.Linux,
            Layout = layout,
            CreatedAt = common.Timestamp,
        };
        var issues = PresetValidator.Validate(preset, new PresetValidationContext { LinuxImage = request.LinuxImage });
        if (request.LinuxImage is not { } image)
        {
            common.AddIssue(IssueSeverity.Error, "NTL-LIN-001", "Image Linux non reconnue.");
        }
        else if (LinuxMedia.For(image.Kind) is not { } media)
        {
            common.AddIssue(IssueSeverity.Error, "NTL-LIN-002", $"Type d'image non pris en charge : {image.Kind}.");
        }
        else
        {
            var context = new LinuxPlanContext(common, image);
            plan.Steps.AddRange(media.Plan(context, LinuxModules.All.SelectMany(module => module.Plan(context)).ToList()));
            plan.Steps.AddRange(PxePlanner.CreateArtifacts(common));
            plan.Steps.AddRange(FogPublishPlanner.Publish(common));
        }

        plan.PlanningIssues = common.Issues.ToList();
        plan.Issues.AddRange(ValidationIssues.Merge(issues, common.Issues));
        PlanBuilder.EnsureUniqueIds(plan);
        return plan;
    }
}
