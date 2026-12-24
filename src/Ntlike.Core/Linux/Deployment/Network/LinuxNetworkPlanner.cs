using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Deployment.Network;

/// <summary>Installation par le réseau dans un plan : nom propre au poste, puis fichiers à servir.</summary>
public sealed class LinuxNetworkModule : LinuxModule
{
    public override string Section => "deployment";

    /// <summary>
    /// Le nom que donnent iPXE, la liste des postes ou FOG l'emporte sur celui des réponses, commun à tous les postes ; il passe avant
    /// tout, car la jonction au domaine l'emploie. Les étapes suivantes le trouvent dans <c>NTL_HOST</c>.
    /// </summary>
    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target.Kind != LinuxTargetKind.Installed || !GivesName(context))
        {
            return [];
        }

        // Au premier démarrage d'une installation menée à la main, la ligne du noyau ne dit plus rien : la liste et l'adresse de FOG la remplacent.
        var (options, fog) = (context.Preset.Deployment.Pxe.Linux, context.Preset.Deployment.Fog);
        var names = LinuxNetworkScript.Machines(options).Where(m => !string.IsNullOrWhiteSpace(m.Machine.Name)).Select(m => $"{m.Mac}={m.Machine.Name!.Trim()}").ToList();
        var server = options.FogHostName && fog.Enabled
            && FogServerAddress.TryParse(fog.ServerUrl, out var address, string.IsNullOrWhiteSpace(fog.ClientServerAddress) ? null : fog.ClientServerAddress.Trim())
            ? address.ServerUrl : null;
        return
        [
            new LinuxStep
            {
                Name = "network-name",
                Title = "Nom du poste installé par le réseau",
                Phase = PlanPhase.Deployment,

                // Un installeur sans système racine fait toutes les étapes de l'image à la fin, avant celles de ce moment.
                Moment = context.Image.HasRoot ? LinuxMoment.Install : LinuxMoment.Image,
                Stage = LinuxStage.Start,
                Body = "ntl_net_name \"$@\"",
                Arguments = [server ?? string.Empty, .. names],
                Lines = [.. names, .. server is null ? Array.Empty<string>() : [server]],
                NeedsNetwork = options.FogHostName,
                NeedsInstaller = true,
                ContinueOnError = true,
            },
        ];
    }

    /// <summary>Vrai si un poste installé peut recevoir un nom qui lui est propre.</summary>
    internal static bool GivesName(LinuxPlanContext context)
    {
        var options = context.Preset.Deployment.Pxe.Linux;
        return LinuxNetworkSettings.IsRequested(context.Preset) && LinuxNetworkBoot.IsSupported(context.Image)
            && (options.FogHostName || LinuxNetworkScript.Machines(options).Any(m => !string.IsNullOrWhiteSpace(m.Machine.Name)));
    }

    /// <summary>Étapes qui écrivent ou envoient les fichiers, une fois l'ISO faite.</summary>
    public static IEnumerable<PlanStep> CreateArtifacts(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return LinuxNetworkSettings.IsRequested(context.Preset) && LinuxNetworkBoot.IsSupported(context.Image)
            ? CreateSteps(context.Common, context.Options.Output.Iso.Enabled ? null : context.Common.Request.SourcePath, context.Options.Output.Iso.Enabled)
            : [];
    }

    /// <summary>Les mêmes étapes, sans construction (<c>ntlike pxe linux</c>) ; vide si le serveur est inconnu.</summary>
    /// <param name="context">Contexte.</param>
    /// <param name="iso">ISO à servir ; null = celle que produit le preset.</param>
    /// <param name="isRebuilt">Vrai si le plan fait cette ISO avant ces étapes.</param>
    public static IReadOnlyList<PlanStep> CreateSteps(PlanContext context, string? iso, bool isRebuilt = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (LinuxNetworkSettings.FromPreset(context.Preset, DeploymentLayout.PxeDirectory(context.Layout), context.ExpandTokens) is not { } settings)
        {
            return [];
        }

        iso ??= LinuxMedia.IsoPath(new LinuxPlanContext(context, new LinuxImageInfo { Kind = LinuxImageKind.Casper }));
        var work = WinPath.Combine(context.Layout.TempDirectory, "netboot");
        var steps = new List<PlanStep>();
        if (settings.Folder is not null)
        {
            steps.Add(new PlanStep
            {
                Id = context.StepId("pxe-linux"),
                Title = "PXE : fichiers d'installation",
                Phase = PlanPhase.Artifacts,
                IsLongRunning = true,
                Actions = [new WriteLinuxNetworkAction(iso, settings) { Work = work }],
            });
        }

        if (settings.Ssh is { } ssh)
        {
            steps.Add(new PlanStep
            {
                Id = context.StepId("pxe-linux-publish"),
                Title = $"PXE : fichiers d'installation vers {ssh.Host}",
                Phase = PlanPhase.Publish,
                IsLongRunning = true,
                OnFailure = FailurePolicy.Continue,
                Actions = [new PublishLinuxNetworkAction(iso, settings, context.Secrets) { Work = work, IsRebuilt = isRebuilt }],
            });
        }

        return steps;
    }
}
