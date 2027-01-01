using Ntlike.Core.Execution;
using Ntlike.Core.Validation;
using Spectre.Console;

namespace Ntlike.Cli.Reports;

/// <summary>Problème de validation ou de planification en JSON.</summary>
internal sealed record IssueJson(IssueSeverity Severity, string Code, string Message, string? Detail, string? Path);

/// <summary>Nombre de problèmes par gravité.</summary>
internal sealed record IssueCounts(int Errors, int Warnings, int Infos)
{
    public static IssueCounts Of(IEnumerable<ValidationIssue> issues)
    {
        var list = issues.ToList();
        return new IssueCounts(
            list.Count(i => i.Severity == IssueSeverity.Error),
            list.Count(i => i.Severity == IssueSeverity.Warning),
            list.Count(i => i.Severity == IssueSeverity.Info));
    }

    /// <summary>« 1 erreur, 2 avertissements, 3 informations » (ou « aucun problème »).</summary>
    public string Describe()
    {
        var parts = new List<string>();
        Add(Errors, "erreur", "erreurs");
        Add(Warnings, "avertissement", "avertissements");
        Add(Infos, "information", "informations");
        return parts.Count == 0 ? "aucun problème" : string.Join(", ", parts);

        void Add(int count, string singular, string plural)
        {
            if (count > 0)
            {
                parts.Add($"{count} {(count > 1 ? plural : singular)}");
            }
        }
    }
}

/// <summary>Affichage des problèmes, groupés par gravité, avec leur code.</summary>
internal static class IssueReport
{
    public static void Write(IAnsiConsole console, IEnumerable<ValidationIssue> issues, SecretMasker masker)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(issues);
        ArgumentNullException.ThrowIfNull(masker);
        foreach (var group in issues.GroupBy(i => i.Severity).OrderByDescending(g => g.Key))
        {
            var (color, title) = group.Key switch
            {
                IssueSeverity.Error => ("red", "Erreurs"),
                IssueSeverity.Warning => ("yellow", "Avertissements"),
                _ => ("blue", "Informations"),
            };
            console.WriteMarkupLine($"[bold {color}]{title} ({group.Count()})[/]");
            foreach (var issue in group)
            {
                var path = string.IsNullOrWhiteSpace(issue.Path) ? string.Empty : $" ({issue.Path})";
                console.WriteMarkupLine($"  [{color}]{issue.Code}[/] : {masker.Apply(issue.Message + path)}");
                foreach (var line in masker.Apply(issue.Detail).Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0))
                {
                    console.WriteMarkupLine($"      [grey]{line}[/]");
                }
            }

            console.WriteRawLine();
        }
    }

    public static IReadOnlyList<IssueJson> ToJson(IEnumerable<ValidationIssue> issues, SecretMasker masker)
    {
        ArgumentNullException.ThrowIfNull(issues);
        ArgumentNullException.ThrowIfNull(masker);
        return issues.OrderByDescending(i => i.Severity)
            .Select(i => new IssueJson(i.Severity, i.Code, masker.Apply(i.Message), i.Detail is null ? null : masker.Apply(i.Detail), i.Path))
            .ToList();
    }

    /// <summary>Code de sortie : <see cref="ExitCodes.ValidationFailed"/> s'il y a une erreur (ou un avertissement en mode strict).</summary>
    public static int ExitCode(IEnumerable<ValidationIssue> issues, bool strict = false)
    {
        ArgumentNullException.ThrowIfNull(issues);
        var threshold = strict ? IssueSeverity.Warning : IssueSeverity.Error;
        return issues.Any(i => i.Severity >= threshold) ? ExitCodes.ValidationFailed : ExitCodes.Success;
    }
}
