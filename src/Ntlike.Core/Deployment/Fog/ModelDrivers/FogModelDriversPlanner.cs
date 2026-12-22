using Ntlike.Core.Planning;

namespace Ntlike.Core.Deployment.Fog.ModelDrivers;

/// <summary>
/// Pilotes choisis au déploiement d'après le modèle du poste (<c>deployment.fog.modelDrivers</c>) : fichiers et script de
/// déploiement FOG, et installation des pilotes copiés par l'image.
/// </summary>
public static class FogModelDriversPlanner
{
    /// <summary>Édition montée : installe au premier démarrage les pilotes déposés par FOG.</summary>
    public static IEnumerable<PlanStep> ApplyToImage(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [];
    }

    /// <summary>Dossiers de pilotes par modèle et script de déploiement, sous <c>{output}\FOG</c>.</summary>
    public static IEnumerable<PlanStep> CreateArtifacts(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [];
    }
}
