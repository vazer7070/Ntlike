using Ntlike.Core.Planning;

namespace Ntlike.Core.Deployment.Fog.Capture;

/// <summary>Capture automatique de l'image par FOG dans une machine Hyper-V jetable (<c>deployment.fog.capture</c>).</summary>
public static class FogCapturePlanner
{
    public static IEnumerable<PlanStep> Capture(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [];
    }
}
