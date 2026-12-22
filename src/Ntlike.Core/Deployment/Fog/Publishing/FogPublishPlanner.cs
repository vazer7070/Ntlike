using Ntlike.Core.Planning;

namespace Ntlike.Core.Deployment.Fog.Publishing;

/// <summary>Publication sur le serveur FOG à la fin de la construction (<c>deployment.fog.publish</c>).</summary>
public static class FogPublishPlanner
{
    public static IEnumerable<PlanStep> Publish(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [];
    }
}
