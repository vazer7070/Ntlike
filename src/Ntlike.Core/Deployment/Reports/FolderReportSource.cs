using Ntlike.Core.Presets;

namespace Ntlike.Core.Deployment.Reports;

/// <summary>Rapports d'un dossier partagé, un fichier par ordinateur.</summary>
/// <param name="Entries">Dernier rapport de chaque ordinateur.</param>
/// <param name="Unreadable">Fichiers .json qui ne sont pas des rapports lisibles.</param>
public sealed record FolderReports(IReadOnlyList<ComputerReportEntry> Entries, IReadOnlyList<string> Unreadable)
{
    /// <summary>Lit un dossier.</summary>
    /// <param name="folder">Dossier.</param>
    /// <param name="preset">Preset auquel comparer.</param>
    /// <param name="onlyPreset">Seulement les ordinateurs de ce preset.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="IOException">Dossier inaccessible.</exception>
    /// <exception cref="UnauthorizedAccessException">Dossier refusé.</exception>
    public static FolderReports Read(string folder, Preset? preset = null, bool onlyPreset = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var entries = new List<ComputerReportEntry>();
        var unreadable = new List<string>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Parse(file) is not { } report)
            {
                unreadable.Add(Path.GetFileName(file));
            }
            else if (!onlyPreset || preset is null || string.Equals(report.Image.Preset, preset.Name, StringComparison.OrdinalIgnoreCase))
            {
                entries.Add(ComputerReportEntry.Of(report, file).With(ComputerReportReview.Compare(report, preset)));
            }
        }

        return new FolderReports(ComputerReportEntry.Latest(entries), unreadable);
    }

    private static ComputerReport? Parse(string file)
    {
        try
        {
            return new FileInfo(file).Length > 4 << 20 ? null : ComputerReport.Parse(File.ReadAllText(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fichier remplacé pendant la lecture, ou refusé : il est compté comme illisible.
            return null;
        }
    }
}
