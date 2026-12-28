using System.Text.RegularExpressions;
using Ntlike.Core.Planning;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Execution;

/// <summary>Lignes du rapport d'une étape qui n'en donne pas elle-même : ses paquets, ses pilotes, sinon son titre.</summary>
internal static partial class StepReport
{
    public static IEnumerable<ReportEntry> Of(PlanStep step)
    {
        if (SectionOf(step) is not { } section)
        {
            return [];
        }

        // Un paquet ou un pilote par commande DISM : chacun a sa ligne.
        var files = step.Actions.OfType<RunProcessAction>()
            .Select(a => AddedFile().Match(a.Arguments ?? string.Empty))
            .Where(m => m.Success)
            .Select(m => new ReportEntry(section, ReportStatus.Added, WinPath.GetFileName(WinPath.TrimTrailingSeparator(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value))))
            .ToList();
        return files.Count > 0 ? files : [new ReportEntry(section, ReportStatus.Done, step.Title)];
    }

    private static string? SectionOf(PlanStep step) => step.Phase switch
    {
        PlanPhase.RemoveComponents => ReportSections.Components,
        PlanPhase.Updates => ReportSections.Updates,
        PlanPhase.EnableFeatures => ReportSections.Features,
        PlanPhase.Drivers => ReportSections.Drivers,
        PlanPhase.Registry or PlanPhase.Settings => ReportSections.Settings,
        PlanPhase.Files or PlanPhase.Media => ReportSections.Files,
        PlanPhase.Software or PlanPhase.PostSetup => ReportSections.Software,
        PlanPhase.Commands => ReportSections.Commands,
        PlanPhase.Domain or PlanPhase.Unattend or PlanPhase.Deployment or PlanPhase.Artifacts or PlanPhase.Publish => ReportSections.Deployment,
        _ => null,
    };

    [GeneratedRegex("""/(?:PackagePath|Driver):(?:"([^"]+)"|([^\s"]+))""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddedFile();
}
