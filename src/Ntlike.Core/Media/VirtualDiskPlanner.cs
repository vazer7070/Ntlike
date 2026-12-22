using Ntlike.Core.Planning;

namespace Ntlike.Core.Media;

/// <summary>Disque virtuel amorçable (<c>output.virtualDisk</c>) produit à partir de l'image d'installation finale.</summary>
public static class VirtualDiskPlanner
{
    public static IEnumerable<PlanStep> Create(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [];
    }
}
