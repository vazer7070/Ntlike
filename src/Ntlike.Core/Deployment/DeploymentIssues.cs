using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment;

/// <summary>Problèmes de planification avec une phrase courte et un détail montré à la demande.</summary>
internal static class DeploymentIssues
{
    /// <summary>Consigne un problème une seule fois (les planificateurs sont appelés plusieurs fois).</summary>
    public static void Report(this PlanContext context, IssueSeverity severity, string code, string message, string? path = null, string? detail = null)
    {
        var issue = ShortText.Fit(new ValidationIssue(severity, code, message) { Path = path, Detail = detail });
        if (!context.Issues.Any(i => i.Code == code && i.Message == issue.Message && i.Path == path))
        {
            context.Issues.Add(issue);
        }
    }
}

/// <summary>Codes du kit de déploiement réseau que d'autres programmes reconnaissent.</summary>
public static class NetworkKitIssueCodes
{
    /// <summary>L'image WinPE du kit n'est pas construite.</summary>
    public const string WinPENotBuilt = "NTL-NET-008";

    public const string WinPEComponentsIgnored = "NTL-NET-009";

    /// <summary>Prérequis de la vérification du disque sans confirmation sur le poste.</summary>
    public const string UnattendedDiskCheck = "NTL-NET-028";

    /// <summary>La règle du disque demande un composant que le WinPE n'a peut-être pas.</summary>
    public const string DiskRuleNeedsStorage = "NTL-NET-029";
}
