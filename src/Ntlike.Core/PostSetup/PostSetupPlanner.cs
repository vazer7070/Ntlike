using Ntlike.Core.Planning;

namespace Ntlike.Core.PostSetup;

/// <summary>
/// Post-installation : SetupComplete.cmd, script PowerShell principal (logiciels, scripts, jonction PostSetup, renommage,
/// extraits contribués), Active Setup, copie des installateurs dans l'image.
/// MODULE : Post-installation. Stub du squelette : à implémenter.
/// </summary>
public static class PostSetupPlanner
{
    public static IEnumerable<PlanStep> Apply(PlanContext context) => [];
}
