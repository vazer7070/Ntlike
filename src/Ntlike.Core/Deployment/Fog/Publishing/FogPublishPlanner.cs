using Ntlike.Core.Deployment.Network;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Deployment.Fog.Publishing;

/// <summary>Publication sur le serveur FOG à la fin de la construction (<c>deployment.fog.publish</c>).</summary>
public static class FogPublishPlanner
{
    public static IEnumerable<PlanStep> Publish(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var fog = context.Preset.Deployment.Fog;
        if (!fog.Enabled || !fog.Publish.Enabled)
        {
            return [];
        }

        if (fog.Publish.UploadSnapins && !fog.GenerateSnapins)
        {
            FogSnapinPackage.List(context.Preset, null, (item, reason) => FogArtifactsPlanner.ReportRefusedSnapin(context, item, reason));
        }

        var kit = NetworkKitPlanner.Describe(context);
        var inputs = new FogPublishInputs
        {
            Build = DeploymentSupport.Build(context),
            IsServer = DeploymentSupport.IsServer(context),
            OsId = context.Preset.System == PresetSystem.Linux ? FogOperatingSystems.Linux : null,
            SnapinsDirectory = fog.GenerateSnapins ? DeploymentLayout.FogSnapinsDirectory(context.Layout) : null,
            WinPEMediaDirectory = kit.BuildsBootImage ? kit.MediaDirectory : null,
            PresetDirectory = string.IsNullOrWhiteSpace(context.Request.PresetDirectory) ? context.Layout.Root : context.Request.PresetDirectory,
            OutputDirectory = context.Layout.OutputDirectory,
        };
        var details = Describe(context.Preset, inputs);
        if (details.Count == 0)
        {
            return [];
        }

        return
        [
            new PlanStep
            {
                Id = context.StepId("fog-publish"),
                Title = "FOG : publication sur le serveur",
                Phase = PlanPhase.Publish,
                OnFailure = FailurePolicy.Continue,
                Actions = [new FogPublishAction(new FogPublishJob(context.Preset, inputs, FogResolvedSecrets.Collect(context)), details)],
            },
        ];
    }

    /// <summary>Ce que publiera le preset, une ligne par élément, sans interroger le serveur ni lire de secret.</summary>
    public static IReadOnlyList<string> Describe(Preset preset, FogPublishInputs? inputs = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        inputs ??= new FogPublishInputs();
        var fog = preset.Deployment.Fog;
        var publish = fog.Publish;
        var image = inputs.ImageDefinition(preset).Name;
        var lines = new List<string>();
        if (publish.CreateImage)
        {
            lines.Add($"Image « {image} »");
        }

        if (publish.UploadSnapins)
        {
            lines.AddRange(FogSnapinPackage.List(preset).Select(p => $"Snapin « {p.Name} »"));
        }

        lines.AddRange(publish.Groups.Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => $"Groupe « {g.Trim()} »"));
        if (publish.ActiveDirectoryDefaults)
        {
            lines.Add("Réglages Active Directory : " + preset.Domain.Domain?.Trim());
        }

        if (publish.UploadWinPE)
        {
            lines.Add($"WinPE et entrée de menu « {fog.IpxeMenuEntryName?.Trim()} »");
        }

        if (fog.Registration.Enabled)
        {
            var registration = fog.Registration;
            lines.Add($"Inscription des postes : nom « {registration.NameMask.Trim()} »"
                + (registration.DeployImmediately ? $", déploiement de « {image} »" : string.Empty)
                + (registration.DefaultForUnknownHosts ? ", sans aucune touche" : string.Empty));
        }

        if (fog.Menu.Enabled)
        {
            lines.Add("Réglages du menu PXE");
        }

        return lines;
    }
}
