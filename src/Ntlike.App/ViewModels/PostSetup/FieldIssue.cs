using Ntlike.App.Services.PostSetup;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.PostSetup;

/// <summary>Remarque affichée sous un champ, en une phrase ; le message complet du moteur est en infobulle.</summary>
public sealed record FieldIssue(IssueSeverity Severity, string Message, string? Detail = null)
{
    public string Glyph => IssueLine.GlyphFor(Severity);

    public static FieldIssue From(ValidationIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);
        return new FieldIssue(issue.Severity, PostSetupText.Message(issue), issue.Code.Length == 0 ? issue.Detail : $"{issue.Message} ({issue.Code})");
    }

    /// <summary>La plus grave ; à gravité égale, la première.</summary>
    public static FieldIssue? Worst(IEnumerable<FieldIssue?> issues) =>
        issues.OfType<FieldIssue>().OrderByDescending(i => i.Severity).FirstOrDefault();
}
