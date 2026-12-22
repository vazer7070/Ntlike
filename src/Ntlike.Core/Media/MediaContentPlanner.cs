using Ntlike.Core.Planning;

namespace Ntlike.Core.Media;

/// <summary>Contenu du support d'installation (<c>media</c>) : fichiers ajoutés et retirés, <c>ei.cfg</c>, <c>PID.txt</c>.</summary>
public static class MediaContentPlanner
{
    /// <summary>Étapes appliquées au support terminé, avant la création de l'ISO.</summary>
    public static IEnumerable<PlanStep> Apply(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [];
    }
}
