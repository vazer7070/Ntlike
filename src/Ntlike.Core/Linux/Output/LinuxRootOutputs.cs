using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Linux.Output;

/// <summary>Disques et archives faits à partir d'un système racine modifié, pendant qu'il est ouvert (<c>$NTL_ROOT</c>).</summary>
public static class LinuxRootOutputs
{
    /// <summary>Étapes à placer après les modifications du système <paramref name="target"/> et avant sa fermeture.</summary>
    public static IEnumerable<PlanStep> Plan(LinuxPlanContext context, LinuxTarget target) => FogDirectImagePlanner.Plan(context, target);

    /// <summary>Fichiers produits : nom montré, chemin sur l'ordinateur.</summary>
    public static IReadOnlyList<(string Label, string Path)> Describe(LinuxPlanContext context) => [];

    /// <summary>Programmes nécessaires sur le système qui construit, image FOG comprise.</summary>
    public static IReadOnlyList<string> Tools(LinuxPlanContext context) =>
        [.. Tools(context.Options.Output), .. FogDirectImagePlanner.Tools(context.Preset)];

    /// <summary>Programmes nécessaires aux seuls résultats de <c>linux.output</c>.</summary>
    public static IReadOnlyList<string> Tools(LinuxOutputOptions options) => [];
}
