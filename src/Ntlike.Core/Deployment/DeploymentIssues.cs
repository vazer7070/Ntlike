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
