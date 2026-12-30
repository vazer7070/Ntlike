using Ntlike.Core.Execution;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Reports;

/// <summary>Écrit le rapport d'une construction : dans son dossier, puis à côté du résultat.</summary>
public static class BuildReportWriter
{
    /// <summary>Noms dans le dossier de la construction.</summary>
    public const string HtmlName = "rapport.html", JsonName = "rapport.json";

    /// <returns>Fichier HTML à ouvrir.</returns>
    public static string Write(IFileSystem files, BuildPlan plan, BuildJournal journal)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(journal);
        var report = BuildReport.From(journal, Images(files, plan));
        var own = WinPath.Combine(journal.Folder, HtmlName);
        files.WriteDurable(own, BuildReportHtml.Render(report));
        files.WriteDurable(WinPath.Combine(journal.Folder, JsonName), report.ToJson());
        if (journal.State is not (BuildState.Succeeded or BuildState.CompletedWithErrors))
        {
            return own;
        }

        // Un dossier de support part tel quel sur une ISO ou un partage : le rapport reste à côté.
        var output = journal.Outputs.FirstOrDefault(o => !WinPath.IsUnder(o.Path, plan.Layout.MediaDirectory))?.Path;
        var folder = output is null ? plan.Layout.OutputDirectory : WinPath.GetDirectoryName(output) ?? plan.Layout.OutputDirectory;
        var name = WinPath.Combine(folder, IsoOutputPath.SanitizeFileName(plan.Contents?.ReportName ?? (journal.Installed ? plan.Title : journal.Preset)) + ".rapport");
        report = report with { Logs = BuildReport.LogsFrom(journal, folder) };
        files.WriteDurable(name + ".html", BuildReportHtml.Render(report));
        files.WriteDurable(name + ".json", report.ToJson());
        return name + ".html";
    }

    private static List<ReportImage> Images(IFileSystem files, BuildPlan plan) =>
    [
        .. plan.Steps.SelectMany(s => s.Actions).OfType<ImageSnapshotAction>()
            .GroupBy(a => a.Image, StringComparer.Ordinal)
            .Select(g => (Image: g.Key, Before: Read(files, g.First().File), After: Read(files, g.Last().File)))
            .Where(p => p.Before is not null || p.After is not null)
            .Select(p => ReportImages.Compare(p.Image, p.Before, p.After)),
    ];

    private static ImageSnapshot? Read(IFileSystem files, string path)
    {
        try
        {
            return files.FileExists(path) ? NtlikeJson.Deserialize<ImageSnapshot>(files.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
