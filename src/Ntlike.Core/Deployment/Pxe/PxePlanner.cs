using Ntlike.Core.Planning;

namespace Ntlike.Core.Deployment.Pxe;

/// <summary>Configurations DHCP du démarrage réseau (<c>deployment.pxe</c>), écrites dans <c>{output}\PXE</c>.</summary>
public static class PxePlanner
{
    public static IEnumerable<PlanStep> CreateArtifacts(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [];
    }
}
