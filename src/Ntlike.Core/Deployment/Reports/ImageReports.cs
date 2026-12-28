using Ntlike.Core.Execution;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Reports;

/// <summary>Du rapport d'un ordinateur à celui de la construction de son image, par l'identifiant écrit dans l'image.</summary>
public static class ImageReports
{
    /// <param name="files">Système de fichiers.</param>
    /// <param name="workspace">Espace de travail où l'image a peut-être été construite.</param>
    /// <param name="id">Identifiant de <see cref="ReportedImage.Id"/>.</param>
    /// <returns>Page du rapport ; null si l'image a été construite ailleurs, ou si la construction a été effacée.</returns>
    public static string? Find(IFileSystem files, string workspace, string id)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(id);

        // L'identifiant vient d'un ordinateur : il ne désigne rien d'autre qu'un dossier des constructions.
        if (string.IsNullOrWhiteSpace(workspace) || id.Length is 0 or > 100 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            return null;
        }

        var file = WinPath.Combine(BuildJournals.FolderOf(workspace, id), BuildReportWriter.HtmlName);
        return files.FileExists(file) ? file : null;
    }
}
