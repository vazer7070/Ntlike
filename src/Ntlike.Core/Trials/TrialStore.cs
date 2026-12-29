using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Trials;

/// <summary>Rapport d'essai gardé dans l'espace de travail.</summary>
/// <param name="Report">Rapport.</param>
/// <param name="Folder">Son dossier : rapport et captures.</param>
public sealed record StoredTrial(TrialReport Report, string Folder)
{
    /// <summary>Page à ouvrir.</summary>
    public string Html => WinPath.Combine(Folder, BuildReportWriter.HtmlName);
}

/// <summary>
/// Rapports des essais. Celui d'une image construite ici est rangé avec sa construction (<c>Constructions\ID\Essais</c>), et disparaît avec elle ; les
/// autres sont dans <c>Essais</c>.
/// </summary>
public sealed class TrialStore(IFileSystem files)
{
    private const string Folder = TrialPlanner.FolderName, Screens = "captures";

    public string FolderOf(TrialReport report, WorkspaceLayout layout)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(layout);
        return IsBuildFolder(report.Image.BuildId, layout)
            ? WinPath.Combine(BuildJournals.FolderOf(layout.Root, report.Image.BuildId), Folder, report.Id)
            : TrialPlanner.FolderOf(layout, report.Id);
    }

    /// <summary>Écrit le rapport, en JSON et en HTML.</summary>
    /// <returns>Page HTML.</returns>
    public string Save(TrialReport report, WorkspaceLayout layout)
    {
        var folder = FolderOf(report, layout);
        files.WriteDurable(WinPath.Combine(folder, BuildReportWriter.JsonName), report.ToJson());
        var html = WinPath.Combine(folder, BuildReportWriter.HtmlName);
        files.WriteDurable(html, Page(report, folder));
        return html;
    }

    /// <summary>Page du rapport, captures comprises : un seul fichier, à donner à quelqu'un.</summary>
    public string Page(StoredTrial trial)
    {
        ArgumentNullException.ThrowIfNull(trial);
        return Page(trial.Report, trial.Folder);
    }

    private string Page(TrialReport report, string folder) => TrialReportHtml.Render(report, name => Read(WinPath.Combine(folder, name)));

    /// <summary>Essais de l'espace de travail, du plus récent au plus ancien.</summary>
    /// <param name="layout">Espace de travail.</param>
    /// <param name="buildId">Seulement ceux de cette construction.</param>
    public IReadOnlyList<StoredTrial> List(WorkspaceLayout layout, string? buildId = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        string[] roots = buildId is null
            ? [WinPath.Combine(layout.Root, Folder), WinPath.Combine(layout.Root, BuildJournals.FolderName)]
            : [WinPath.Combine(BuildJournals.FolderOf(layout.Root, buildId), Folder)];
        return [.. roots.SelectMany(Files).Select(Load).OfType<StoredTrial>().OrderByDescending(t => t.Report.Started)];
    }

    /// <summary>Lit un essai : identifiant, dossier, ou fichier .json.</summary>
    public StoredTrial? Find(string idOrPath, WorkspaceLayout layout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idOrPath);
        var text = idOrPath.Trim();
        if (files.FileExists(text))
        {
            return Load(text);
        }

        var inFolder = WinPath.Combine(text, BuildReportWriter.JsonName);
        return files.DirectoryExists(text) && files.FileExists(inFolder) ? Load(inFolder)
            : List(layout) is var all && all.FirstOrDefault(t => t.Report.Id.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } exact ? exact
            : all.Where(t => t.Report.Id.StartsWith(text, StringComparison.OrdinalIgnoreCase) || t.Report.Id.EndsWith(text, StringComparison.OrdinalIgnoreCase)).ToList() is [var only] ? only : null;
    }

    /// <summary>Efface un rapport et ses captures ; une machine gardée dans le même dossier reste.</summary>
    public void Delete(StoredTrial trial)
    {
        ArgumentNullException.ThrowIfNull(trial);
        foreach (var name in new[] { BuildReportWriter.JsonName, BuildReportWriter.HtmlName })
        {
            if (WinPath.Combine(trial.Folder, name) is var file && files.FileExists(file))
            {
                files.Delete(file, recurse: false);
            }
        }

        DeleteFolder(trial.Folder);
    }

    /// <summary>Efface les captures, puis le dossier s'il est vide.</summary>
    private void DeleteFolder(string folder)
    {
        if (WinPath.Combine(folder, Screens) is var screens && files.DirectoryExists(screens))
        {
            files.Delete(screens, recurse: true);
        }

        if (files.DirectoryExists(folder) && !files.EnumerateFiles(folder, "*", recurse: true).Any())
        {
            files.Delete(folder, recurse: true);
        }
    }

    /// <summary>Efface les captures d'un essai coupé, qui n'a pas de rapport.</summary>
    /// <param name="id">Identifiant de l'essai.</param>
    /// <param name="layout">Espace de travail.</param>
    internal void Forget(string id, WorkspaceLayout layout)
    {
        string[] roots = [WinPath.Combine(layout.Root, Folder), WinPath.Combine(layout.Root, BuildJournals.FolderName)];
        var folders = roots.SelectMany(r => Files(r, "1-*")).Select(WinPath.GetDirectoryName).OfType<string>()
            .Where(f => WinPath.GetFileName(f) == Screens).Select(f => WinPath.GetDirectoryName(f) ?? string.Empty)
            .Where(f => WinPath.GetFileName(f).Equals(id, StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        foreach (var folder in folders.Where(f => !files.FileExists(WinPath.Combine(f, BuildReportWriter.JsonName))))
        {
            DeleteFolder(folder);
        }
    }

    /// <summary>Garde une capture ; rend son nom, relatif au dossier du rapport.</summary>
    internal string SaveScreen(string folder, int machine, int number, byte[] content)
    {
        var name = $"{Screens}/{machine}-{number:000}.{(content.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) ? "png" : "jpg")}";
        var path = WinPath.Combine(folder, name);
        files.CreateDirectory(WinPath.GetDirectoryName(path)!);
        files.WriteAllBytes(path, content);
        return name;
    }

    internal byte[]? Read(string path)
    {
        try
        {
            using var stream = files.OpenRead(path);
            if (stream is null)
            {
                return null;
            }

            using var content = new MemoryStream();
            stream.CopyTo(content);
            return content.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool IsBuildFolder(string buildId, WorkspaceLayout layout) => buildId.Length > 0 && files.DirectoryExists(BuildJournals.FolderOf(layout.Root, buildId));

    private List<string> Files(string root) => Files(root, BuildReportWriter.JsonName);

    private List<string> Files(string root, string pattern)
    {
        try
        {
            return [.. files.EnumerateFiles(root, pattern, recurse: true)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private StoredTrial? Load(string file)
    {
        try
        {
            // Celui d'une construction porte le même nom : son contenu les distingue.
            return TrialReport.Parse(files.ReadAllText(file)) is { } report ? new StoredTrial(report, WinPath.GetDirectoryName(WinPath.Normalize(file)) ?? string.Empty) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
