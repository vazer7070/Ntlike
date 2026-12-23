using Ntlike.Core.Commands;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Linux.Deployment;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Planning;

/// <summary>
/// Plan d'une image Linux : les modules décrivent des <see cref="LinuxStep"/> pour chaque système de l'image, le type d'image
/// (<see cref="LinuxMedia"/>) décide où elles s'exécutent, puis viennent les planificateurs communs (PXE, FOG).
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
            plan.Steps.AddRange(BuildCommandPlanner.At(common, BuildStage.BeforeBuild));
            var steps = media.Plan(context, Collect(context, [.. LinuxModules.All, new LinuxFogClientModule(), new LinuxNetworkModule()])).ToList();
            plan.Steps.AddRange(context.Downloads.Steps());
            plan.Steps.AddRange(steps);
            plan.Steps.AddRange(PxePlanner.CreateArtifacts(common));
            plan.Steps.AddRange(LinuxNetworkModule.CreateArtifacts(context));
            if (preset.Deployment.Fog is { Enabled: true, GenerateSnapins: true })
            {
                plan.Steps.AddRange(FogSnapinPlanner.CreateArtifacts(common));
            }

            plan.Steps.AddRange(FogHostName.CreateArtifacts(common));
            plan.Steps.AddRange(FogDirectImagePlanner.Publish(context));
            plan.Steps.AddRange(FogPublishPlanner.Publish(common));
            plan.Steps.AddRange(BuildCommandPlanner.At(common, BuildStage.AfterBuild));
        }

        plan.PlanningIssues = common.Issues.ToList();
        plan.Issues.AddRange(ValidationIssues.Merge(issues, common.Issues));
        PlanBuilder.EnsureUniqueIds(plan);
        return plan;
    }

    /// <summary>
    /// Étapes des modules, par système et par moment. Les étapes du premier démarrage deviennent une étape de l'image qui les y dépose ;
    /// celles de la fin de l'installation sont prises une fois, dans le premier système.
    /// </summary>
    internal static LinuxWork Collect(LinuxPlanContext context, IReadOnlyList<LinuxModule> modules)
    {
        var content = new LinuxMediaContent();
        foreach (var module in modules)
        {
            module.PlanMedia(content, context);
        }

        var targets = new List<LinuxTargetWork>();
        IReadOnlyList<LinuxStep> install = [];
        foreach (var target in context.Targets)
        {
            var steps = context.PlanFor(target, modules);
            var now = steps.Where(s => s.Moment == LinuxMoment.Image).ToList();
            var later = steps.Where(s => s.Moment == LinuxMoment.FirstBoot).ToList();
            if (later.Count > 0 && target.Kind == LinuxTargetKind.Installed)
            {
                // Avant la remise en ordre, qui efface les traces de la construction.
                var position = now.FindIndex(s => s.Stage > LinuxStage.Deployment);
                now.Insert(position < 0 ? now.Count : position, LinuxFirstBoot.Embed(context, later));
            }

            targets.Add(new LinuxTargetWork(target, now));
            if (install.Count == 0)
            {
                install = steps.Where(s => s.Moment == LinuxMoment.Install).ToList();
            }
        }

        context.InstallSteps = install;
        return new LinuxWork(targets, install, content);
    }
}
