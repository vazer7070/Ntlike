using Ntlike.Core.Planning;

namespace Ntlike.Core.Unattend;

/// <summary>
/// Placement des fichiers de réponses générés.
/// MODULE : Unattend. Stub du squelette : à implémenter.
/// </summary>
public static class UnattendPlanner
{
    /// <summary>Écrit <c>Windows\Panther\unattend.xml</c> dans l'édition montée si <c>Unattend.EmbedInImage</c>.</summary>
    public static IEnumerable<PlanStep> EmbedInImage(PlanContext context) => [];

    /// <summary>Écrit <c>autounattend.xml</c> à la racine du support si <c>Unattend.WriteToMedia</c>.</summary>
    public static IEnumerable<PlanStep> WriteMediaAnswerFile(PlanContext context) => [];
}
