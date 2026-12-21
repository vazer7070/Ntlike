using Ntlike.Core.Planning;

namespace Ntlike.Core.Media;

/// <summary>
/// Support d'installation : préparation de la source (ISO monté et copié, dossier copié) et création de l'ISO final.
/// MODULE : Support/ISO. Stub du squelette : à implémenter.
/// </summary>
public static class MediaPlanner
{
    public static IEnumerable<PlanStep> PrepareSource(PlanContext context) => [];

    public static IEnumerable<PlanStep> CreateIso(PlanContext context) => [];
}
