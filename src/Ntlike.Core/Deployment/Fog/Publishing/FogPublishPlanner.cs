using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Deployment.Network;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Dism;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Deployment.Fog.Publishing;

/// <summary>Publication sur le serveur FOG à la fin de la construction (<c>deployment.fog.publish</c>).</summary>
public static class FogPublishPlanner
{
    /// <param name="context">Contexte du plan.</param>
    /// <param name="imageComesBefore">Une étape déjà planifiée crée l'image dans FOG.</param>
    public static IEnumerable<PlanStep> Publish(PlanContext context, bool imageComesBefore = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        var fog = context.Preset.Deployment.Fog;
        if (!fog.Enabled || !fog.Publish.Enabled)
        {
            return [];
        }

        var steps = new List<PlanStep>();
        var snapins = FogReportSnapin.For(context.Preset);
        if (fog.Publish.UploadSnapins)
        {
            // Sans dossier de snapins, les paquets sont faits à l'envoi : les installateurs sont à récupérer avant.
            snapins = fog.GenerateSnapins ? FogSnapinPackage.List(context) : FogSnapinPlanner.Packages(context, "Deployment.Fog.Publish.UploadSnapins");
            if (!fog.GenerateSnapins)
            {
                steps.AddRange(FogSnapinPlanner.Downloads(context, snapins, PlanPhase.Publish));
            }
        }

        var kit = NetworkKitPlanner.Describe(context);
        var inputs = new FogPublishInputs
        {
            Build = DeploymentSupport.Build(context),
            IsServer = DeploymentSupport.IsServer(context),
            Architecture = DeploymentSupport.Architecture(context),
            OsId = context.Preset.System == PresetSystem.Linux ? FogOperatingSystems.Linux : null,
            SnapinsDirectory = fog.GenerateSnapins ? DeploymentLayout.FogSnapinsDirectory(context.Layout) : null,
            WinPEMediaDirectory = kit.BuildsBootImage ? kit.MediaDirectory : null,
            PresetDirectory = string.IsNullOrWhiteSpace(context.Request.PresetDirectory) ? context.Layout.Root : context.Request.PresetDirectory,
            OutputDirectory = context.Layout.OutputDirectory,
            WorkspaceDirectory = context.Layout.Root,
            ImageComesBefore = imageComesBefore,
            CaptureFollows = FogCapturePlanner.FillsPublishedImage(context.Preset) && !ImagePlanner.DescribeFinalInstallImage(context).Skipped,
            IsValidated = true,
        };
        var details = Describe(context.Preset, inputs);
        if (details.Count == 0)
        {
            return [];
        }

        steps.Add(new PlanStep
        {
            Id = context.StepId("fog-publish"),
            Title = "FOG : publication sur le serveur",
            Phase = PlanPhase.Publish,
            OnFailure = FailurePolicy.Continue,
            Actions = [new FogPublishAction(new FogPublishJob(context.Preset, inputs, FogResolvedSecrets.Collect(context, snapins)) { Snapins = snapins }, details)],
        });
        return steps;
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

        lines.AddRange(FogSnapinPackage.Published(inputs.CreateContext(preset)).Select(p => $"Snapin « {p.Name} »"));
        lines.AddRange(publish.Groups.Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => $"Groupe « {g.Trim()} »"));
        if (publish.ActiveDirectoryDefaults)
        {
            lines.Add("Réglages Active Directory : " + preset.Domain.Domain?.Trim());
        }

        if (preset.System == PresetSystem.Linux)
        {
            if (fog.GenerateIpxeMenu)
            {
                lines.Add($"Entrée de menu « {LinuxNetworkSettings.FogEntry(preset).Name} »");
            }
        }
        else if (publish.UploadWinPE)
        {
            lines.Add($"WinPE et entrée de menu « {fog.IpxeMenuEntryName?.Trim()} »");
        }

        if (FogRegistrationPlugin.IsRequested(preset))
        {
            lines.Add("Extension d'inscription sur le serveur FOG");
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
