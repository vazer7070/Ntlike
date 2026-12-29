using Ntlike.Core.Planning;

namespace Ntlike.Core.Installed;

/// <summary>Ce qu'une confirmation doit dire avant de modifier un Windows installé.</summary>
public static class InstalledConfirmation
{
    /// <summary>Changement d'édition du plan, avec les deux éditions, ou null.</summary>
    public static string? EditionChange(BuildPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Issues.Find(i => i.Code == InstalledIssueCodes.EditionChange)?.Message;
    }
}
