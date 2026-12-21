using Ntlike.Core.Planning;

namespace Ntlike.Core.Deployment;

/// <summary>
/// Déploiement : client FOG dans l'image, personnalisation du WinPE du kit réseau, artefacts (scripts WDS, kit de capture FOG,
/// menu iPXE, contenu du partage de déploiement).
/// MODULE : Déploiement. Stub du squelette : à implémenter.
/// </summary>
public static class DeploymentPlanner
{
    /// <summary>Sur l'édition montée (avant la post-installation) : charge utile et extraits (ex. client FOG).</summary>
    public static IEnumerable<PlanStep> ApplyToImage(PlanContext context) => [];

    /// <summary>Sur boot.wim monté (index WinPE) si nécessaire.</summary>
    public static IEnumerable<PlanStep> ApplyToBootImage(PlanContext context) => [];

    /// <summary>À la fin : artefacts WDS/FOG/kit réseau.</summary>
    public static IEnumerable<PlanStep> CreateArtifacts(PlanContext context) => [];
}
