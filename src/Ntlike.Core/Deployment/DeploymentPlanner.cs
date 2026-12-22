using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Network;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Deployment.Wds;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment;

/// <summary>
/// Intégrations de déploiement : client FOG dans l'image (<see cref="ApplyToImage"/>), WinPE du kit de déploiement
/// réseau (<see cref="ApplyToBootImage"/>) et artefacts de fin de plan sous <c>{output}\FOG</c>, <c>{output}\WDS</c>
/// et <c>{output}\NetworkKit</c> (<see cref="CreateArtifacts"/> ; arborescence décrite par <see cref="DeploymentLayout"/>).
/// MODULE : Déploiement.
/// </summary>
public static class DeploymentPlanner
{
    /// <summary>
    /// Édition d'install.wim montée (cible <see cref="ImageTargetKind.Install"/>) : copie du MSI du client FOG dans la
    /// charge utile et extrait SetupComplete qui l'installe (<see cref="FogOptions.InstallClient"/>).
    /// </summary>
    public static IEnumerable<PlanStep> ApplyToImage(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not { Kind: ImageTargetKind.Install })
        {
            return [];
        }

        var fog = context.Preset.Deployment.Fog;
        if (context.Preset.Domain.Mode == DomainJoinMode.FogClient)
        {
            if (!fog.Enabled || !fog.InstallClient)
            {
                DeploymentSupport.IssueOnce(context, IssueSeverity.Warning, "NTL-FOG-026", "La jonction au domaine est déléguée au client FOG, mais son installation n'est pas demandée (Deployment.Fog.Enabled et InstallClient) : installez-le autrement ou changez de méthode de jonction.", "Domain.Mode");
            }
            else
            {
                DeploymentSupport.IssueOnce(context, IssueSeverity.Info, "NTL-FOG-027", "Jonction déléguée au client FOG : renseignez les paramètres AD de l'hôte dans FOG. Le client n'obtient ces paramètres qu'une fois approuvé (déploiement FOG récent, ou jeton d'inscription pour l'agent).", "Domain.Mode");
            }
        }

        return FogClientPlanner.Apply(context).Concat(FogModelDriversPlanner.ApplyToImage(context)).ToList();
    }

    /// <summary>
    /// Image de démarrage montée : seule l'image WinPE du kit de déploiement réseau (<see cref="ImageTargetKind.Kit"/>,
    /// construite par <see cref="CreateArtifacts"/>) reçoit <c>startnet.cmd</c>. Le boot.wim du support (index 1 et 2)
    /// n'est pas modifié : un mot de passe intégré au kit ne doit pas se retrouver dans l'ISO.
    /// </summary>
    public static IEnumerable<PlanStep> ApplyToBootImage(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return NetworkKitPlanner.ApplyToKit(context);
    }

    /// <summary>
    /// Fin du plan (étapes globales) : kit de déploiement réseau (partage, WinPE, ISO), artefacts FOG (kit de capture,
    /// menu iPXE, snapins), scripts WDS, publication du partage puis, si demandé, import dans WDS.
    /// </summary>
    public static IEnumerable<PlanStep> CreateArtifacts(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var kit = NetworkKitPlanner.Describe(context);
        var network = NetworkKitPlanner.CreateArtifacts(context, kit);
        var steps = new List<PlanStep>(network.Steps);
        steps.AddRange(FogArtifactsPlanner.CreateArtifacts(context, kit));
        steps.AddRange(FogModelDriversPlanner.CreateArtifacts(context));
        steps.AddRange(PxePlanner.CreateArtifacts(context));
        var wds = WdsPlanner.CreateArtifacts(context, kit);
        steps.AddRange(wds.Steps);
        if (network.Publish is { } publish)
        {
            steps.Add(publish);
        }

        steps.AddRange(wds.ImportSteps);
        steps.AddRange(FogPublishPlanner.Publish(context));
        steps.AddRange(FogCapturePlanner.Capture(context));
        return steps;
    }
}
