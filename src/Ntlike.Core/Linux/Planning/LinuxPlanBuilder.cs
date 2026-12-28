using Ntlike.Core.Commands;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Deployment;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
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
        var issues = PresetValidator.Validate(preset, new PresetValidationContext { LinuxImage = request.LinuxImage, LinuxPackages = request.LinuxPackages });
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
            CheckOutputs(context, media);
            if (common.Request.IsoOutputPath is { Length: > 0 })
            {
                issues = [.. issues.Where(i => i.Code != LinuxMediaModule.NoResult)];
            }

            plan.Steps.AddRange(context.Downloads.Steps());
            plan.Steps.AddRange(context.Pictures.Steps());
            plan.Steps.AddRange(steps);
            plan.Steps.AddRange(PxePlanner.CreateArtifacts(common));
            plan.Steps.AddRange(LinuxNetworkModule.CreateArtifacts(context));
            plan.Steps.AddRange(DeploymentPlanner.CreateArtifacts(common));
            plan.Steps.AddRange(FogHostName.CreateArtifacts(common));
            var fogImage = FogDirectImagePlanner.Publish(context).ToList();
            plan.Steps.AddRange(fogImage);
            plan.Steps.AddRange(FogPublishPlanner.Publish(common, imageComesBefore: fogImage.Count > 0));
            plan.Steps.AddRange(BuildCommandPlanner.At(common, BuildStage.AfterBuild));
        }

        plan.PlanningIssues = common.Issues.ToList();
        plan.Issues.AddRange(ValidationIssues.Merge(issues, common.Issues));
        PlanBuilder.EnsureUniqueIds(plan);
        return plan;
    }

    /// <summary>Un résultat ne prend jamais la place de l'image ouverte.</summary>
    private static void CheckOutputs(LinuxPlanContext context, LinuxMedia media)
    {
        if (!string.IsNullOrWhiteSpace(context.Common.Request.IsoOutputPath) && context.Image.Kind is LinuxImageKind.RootFileSystem or LinuxImageKind.Disk)
        {
            context.Common.AddIssue(
                IssueSeverity.Error, MediaIssues.IsoWithoutMedia,
                $"Pas d'ISO possible : {ShortText.Cut(WinPath.GetFileName(context.Common.Request.SourcePath))} n'est pas un support complet.",
                "linux.output.iso", "Utilisez une ISO ou un dossier de support.");
        }

        foreach (var (label, path) in media.Outputs(context))
        {
            var isIso = label == "ISO";
            var section = isIso ? "iso" : label.StartsWith("Contenu", StringComparison.Ordinal) ? "content" : label.StartsWith("Disque", StringComparison.Ordinal) ? "disk" : "archive";
            var property = $"linux.output.{section}.path";
            if (IsSameFile(path, context.Common.Request.SourcePath))
            {
                context.Common.AddIssue(
                    IssueSeverity.Error, MediaIssues.OutputIsSource,
                    isIso ? "L'ISO créé remplacerait l'ISO source : choisissez un autre nom." : "Le résultat remplacerait l'image source : choisissez un autre nom.",
                    property, detail: $"Fichier : {path}.");
            }

            // Sous Linux, « D:\… » et « \\serveur\… » partiraient dans un dossier de ce nom, à la racine.
            if (context.Common.Request.BuildsOnWindows == false && (path is [_, ':', ..] || WinPath.IsUnc(path)))
            {
                context.Common.AddIssue(IssueSeverity.Error, "NTL-LIN-003", $"Chemin de Windows, impossible sur cet ordinateur : {ShortText.Path(path, 60)}", property, detail: $"{label} : {path}");
            }
        }
    }

    /// <summary>Même fichier de l'ordinateur ; la casse ne compte pas sous Windows, elle compte sous Linux.</summary>
    private static bool IsSameFile(string first, string second)
    {
        var (a, b) = (WinPath.TrimTrailingSeparator(WinPath.ComparisonPath(first.Trim())), WinPath.TrimTrailingSeparator(WinPath.ComparisonPath(second.Trim())));
        return string.Equals(a, b, IsLinux(a) && IsLinux(b) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

        static bool IsLinux(string path) => path.StartsWith(WinPath.Separator) && !WinPath.IsUnc(path);
    }

    /// <summary>
    /// Étapes des modules, par système et par moment. Les étapes du premier démarrage deviennent une étape de l'image qui les y dépose ;
    /// celles de la fin de l'installation sont prises une fois, dans le premier système. Sans réponses de NTLike, personne ne les lancerait
    /// à la fin d'une installation : elles rejoignent alors le premier démarrage. Si le menu garde l'installation manuelle, ou en a une dont
    /// l'utilisateur donne les réponses, elles y sont aussi, et ne font rien quand <see cref="Install.LinuxInstallPayload"/> les a déjà faites.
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

        // Le support d'un installeur sans système racine lance toujours les étapes lui-même.
        var isWritten = LinuxAnswers.AreWritten(context.Image, context.Options);
        var isRunByInstaller = isWritten || !context.Image.HasRoot;
        var isDeferred = context.Image.HasRoot && (!LinuxAnswers.AreAllWritten(context.Image, context.Options) || context.Options.Install.KeepManual);
        foreach (var target in context.Targets)
        {
            var steps = context.PlanFor(target, modules);
            var now = steps.Where(s => s.Moment == LinuxMoment.Image).ToList();
            var end = steps.Where(s => s.Moment == LinuxMoment.Install).ToList();
            var later = steps.Where(s => s.Moment == LinuxMoment.FirstBoot).ToList();
            if (isDeferred)
            {
                // Une étape prévue aux deux moments n'est refaite que si l'installation ne l'a pas faite.
                later = end.Where(s => !later.Any(l => IsSame(l, s))).Select(s => Defer(s, isWritten))
                    .Concat(later.Select(l => isWritten && end.Any(s => IsSame(l, s)) ? Defer(l, isGuarded: true) : l)).OrderBy(s => s.Stage).ToList();
            }

            if (later.Count > 0 && target.Kind == LinuxTargetKind.Installed)
            {
                // Avant la remise en ordre, qui efface les traces de la construction.
                var position = now.FindIndex(s => s.Stage > LinuxStage.Deployment);
                now.Insert(position < 0 ? now.Count : position, LinuxFirstBoot.Embed(context, later));
            }

            targets.Add(new LinuxTargetWork(target, now));
            if (install.Count == 0 && isRunByInstaller)
            {
                install = end;
            }
        }

        // Sans système racine, toutes les étapes attendent la fin de l'installation, sur le support.
        LinuxInstallPayload.WarnSecrets(context, [.. targets.SelectMany(t => t.Steps).Where(s => !context.Image.HasRoot || s.SecretNames.Count > 0), .. install]);
        context.InstallSteps = [.. install.Where(s => !s.NeedsInstaller)];
        return new LinuxWork(targets, install, content);
    }

    /// <summary>Même étape à deux moments ; deux logiciels peuvent porter le même nom.</summary>
    private static bool IsSame(LinuxStep first, LinuxStep second) => first.Name == second.Name && first.Arguments.SequenceEqual(second.Arguments);

    /// <summary>Étape de fin d'installation, faite au premier démarrage.</summary>
    /// <param name="step">Étape.</param>
    /// <param name="isGuarded">Une installation automatique a pu la faire.</param>
    private static LinuxStep Defer(LinuxStep step, bool isGuarded) => new()
    {
        Name = step.Name,
        Title = step.Title,
        Phase = step.Phase,
        Moment = LinuxMoment.FirstBoot,
        Stage = step.Stage,
        Place = step.Place,
        Body = isGuarded ? $"if [ -e {LinuxInstallPayload.Mark} ]; then exit 0; fi\n{step.Body}" : step.Body,
        Arguments = step.Arguments,
        Lines = step.Lines,
        Inputs = step.Inputs,
        Secrets = step.Secrets,
        NeedsNetwork = step.NeedsNetwork,
        ContinueOnError = step.ContinueOnError,
        IsLongRunning = step.IsLongRunning,
        Conditions = step.Conditions,
        Restart = step.Restart,
        TimeoutMinutes = step.TimeoutMinutes,
        Attempts = step.Attempts,
    };
}
