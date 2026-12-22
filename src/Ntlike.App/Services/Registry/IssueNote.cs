using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Registry;

/// <summary>Remarque affichée : une phrase, et l'explication montrée au survol.</summary>
public sealed record IssueNote(string Message, string? Detail = null)
{
    /// <summary>Phrase et explication, pour une infobulle.</summary>
    public string FullText => Join(Message, Detail)!;

    public static IssueNote Of(ValidationIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);
        return new IssueNote(issue.Message, issue.Detail);
    }

    /// <summary>Phrase suivie de son explication ; null sans phrase.</summary>
    public static string? Join(string? message, string? detail) =>
        string.IsNullOrEmpty(message) || string.IsNullOrEmpty(detail) ? message : message + Environment.NewLine + detail;
}
