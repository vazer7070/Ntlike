using System.Text.Json;
using System.Text.RegularExpressions;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Reports;

/// <summary>Fichier cité par un rapport : son nom seul, car son dossier peut porter le nom d'un compte.</summary>
public sealed record ReportFile(string Name, long Bytes, string? Sha256 = null)
{
    /// <summary>Ce qu'est le fichier (« ISO », « Image d'installation »).</summary>
    public string? Label { get; init; }
}

/// <summary>Section du rapport : ce qui était demandé, et ce que c'est devenu.</summary>
public sealed record ReportSection(string Id, string Title, IReadOnlyList<ReportEntry> Entries);

/// <summary>Étape de la construction.</summary>
public sealed record ReportStep(int Number, string Title, string? Image, JournalStepState State, double Seconds)
{
    public string? Error { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>Élément apparu, disparu ou changé dans une image entre son ouverture et sa fermeture.</summary>
/// <param name="Kind">Rubrique de l'inventaire (« Services »).</param>
/// <param name="Status"><see cref="ReportStatus.Added"/>, <see cref="ReportStatus.Removed"/> ou <see cref="ReportStatus.Changed"/>.</param>
public sealed record ReportDifference(string Kind, ReportStatus Status, string Name, string? Before = null, string? After = null);

/// <summary>Image de la construction, avant et après.</summary>
public sealed record ReportImage(string Name)
{
    public long? BytesBefore { get; init; }

    public long? BytesAfter { get; init; }

    public IReadOnlyList<ReportDifference> Differences { get; init; } = [];

    /// <summary>Contenu à la fermeture ; null si l'inventaire n'a pas été fait.</summary>
    public ImageSnapshot? Content { get; init; }
}

/// <summary>Rapport d'une construction. Son fichier JSON a ce format, versionné par <see cref="Format"/>.</summary>
public sealed partial record BuildReport
{
    public const int CurrentFormat = 1;

    public int Format { get; init; } = CurrentFormat;

    /// <summary>Identifiant, le même que dans l'image (<see cref="BuildIdentity"/>).</summary>
    public required string Id { get; init; }

    public string Preset { get; init; } = string.Empty;

    public PresetSystem System { get; init; }

    /// <summary>Version de NTLike.</summary>
    public string Version { get; init; } = string.Empty;

    public BuildState State { get; init; }

    public DateTimeOffset Started { get; init; }

    public DateTimeOffset Ended { get; init; }

    /// <summary>Temps passé à construire, en secondes.</summary>
    public double Seconds { get; init; }

    /// <summary>Nombre de reprises.</summary>
    public int Resumed { get; init; }

    /// <summary>Temps épargné, en secondes : étapes gardées par une reprise, WinRE traité une fois pour plusieurs éditions.</summary>
    public double SavedSeconds { get; init; }

    public ReportFile? Source { get; init; }

    public IReadOnlyList<string> Editions { get; init; } = [];

    public IReadOnlyList<ReportFile> Outputs { get; init; } = [];

    public string? Error { get; init; }

    public IReadOnlyList<ReportSection> Sections { get; init; } = [];

    public IReadOnlyList<ReportImage> Images { get; init; } = [];

    public IReadOnlyList<ReportStep> Steps { get; init; } = [];

    /// <summary>Journaux texte, relatifs au dossier de la construction quand ils sont dans le même espace de travail.</summary>
    public IReadOnlyList<string> Logs { get; init; } = [];

    /// <summary>Lignes d'un état donné.</summary>
    public IEnumerable<ReportEntry> Entries(params ReportStatus[] statuses) => Sections.SelectMany(s => s.Entries).Where(e => statuses.Contains(e.Status));

    /// <summary>Rapport d'une construction, d'après son journal et ses inventaires.</summary>
    public static BuildReport From(BuildJournal journal, IReadOnlyList<ReportImage>? images = null)
    {
        ArgumentNullException.ThrowIfNull(journal);
        images ??= [];
        var entries = journal.Steps.Where(s => s.State is not (JournalStepState.Pending or JournalStepState.Running)).SelectMany(s => s.Report).Select(e => Complete(e, images)).ToList();
        return new BuildReport
        {
            Id = journal.Id,
            Preset = journal.Preset,
            System = journal.System,
            Version = journal.Version,
            State = journal.State,
            Started = journal.Started,
            Ended = journal.Updated,
            Seconds = journal.Seconds,
            Resumed = journal.Resumed.Count,
            SavedSeconds = journal.KeptSeconds + WinReSaved(journal),
            Source = journal.Sources.FirstOrDefault() is { } source ? new ReportFile(Name(source.Path), source.Bytes, source.Sha256) : null,
            Editions = journal.Editions,
            Outputs = [.. journal.Outputs.Select(o => new ReportFile(Name(o.Path), o.Bytes, o.Sha256) { Label = o.Label })],
            Error = Anonymous(journal.Error),
            Sections = [.. entries.GroupBy(e => e.Section, StringComparer.OrdinalIgnoreCase).OrderBy(g => ReportSections.Order(g.Key)).Select(g => new ReportSection(g.Key, ReportSections.Title(g.Key), [.. g.Distinct()]))],
            Images = images,
            Steps = [.. journal.Steps.Select((s, i) => new ReportStep(i + 1, Anonymous(s.Title)!, s.Target, s.State, s.Seconds) { Error = Anonymous(s.Error), Warnings = [.. s.Warnings.Select(w => Anonymous(w)!)] })],
            Logs = [.. journal.Logs.Select(l => RelativeLog(l, journal.Workspace))],
        };
    }

    /// <summary>Lit le JSON d'un rapport ; null si ce n'en est pas un.</summary>
    public static BuildReport? Parse(string json)
    {
        try
        {
            return NtlikeJson.Deserialize<BuildReport>(json) is { Format: >= 1 } report ? report : null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    public string ToJson() => NtlikeJson.Serialize(this);

    /// <summary>Texte sans le nom d'un compte de l'ordinateur.</summary>
    internal static string? Anonymous(string? text) => text is null ? null : Profile().Replace(text, "$1…");

    /// <summary>Un élément retiré, mais présent à la fermeture de l'image, est revenu.</summary>
    private static ReportEntry Complete(ReportEntry entry, IReadOnlyList<ReportImage> images)
    {
        entry = entry with { Name = Anonymous(entry.Name)!, Detail = Anonymous(entry.Detail) };
        if (entry.Status != ReportStatus.Removed || images.FirstOrDefault(i => i.Name == entry.Image)?.Content is not { } content)
        {
            return entry;
        }

        var isBack = entry.Section == ReportSections.Features
            ? content.Features.TryGetValue(entry.Name, out var state) && state == "activée"
            : new[] { content.Apps, content.Capabilities, content.Packages, content.SystemApps, content.Services, content.Tasks }.Any(c => c.ContainsKey(entry.Name) || (entry.Name.IndexOf('_') is > 0 and var cut && c.ContainsKey(entry.Name[..cut])));
        return isBack ? entry with { Status = ReportStatus.Returned } : entry;
    }

    /// <summary>Chaque édition qui reprend le Winre.wim d'une autre épargne le temps de son traitement.</summary>
    private static double WinReSaved(BuildJournal journal)
    {
        var serviced = journal.Steps.Where(s => s.Id.StartsWith("winre#", StringComparison.OrdinalIgnoreCase)).ToList();
        var times = serviced.Count(s => s.Phase == PlanPhase.Unmount);
        return times == 0 ? 0 : serviced.Sum(s => s.Seconds) / times * journal.Steps.Count(s => s.Id.Contains(":winre.copy:", StringComparison.OrdinalIgnoreCase) && s.State == JournalStepState.Succeeded);
    }

    private static string RelativeLog(string log, string workspace)
    {
        var (path, root) = (Slashes(log), Slashes(workspace).TrimEnd('/') + "/");
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? "../../" + path[root.Length..] : Name(log);
    }

    private static string Slashes(string path) => path.Replace('\\', '/');

    private static string Name(string path) => Slashes(path).TrimEnd('/').Split('/')[^1];

    [GeneratedRegex(@"((?:[A-Za-z]:)?[\\/](?:Users|home)[\\/])(?!Public\b|Default\b|All Users\b)[^\\/\s""'«»:]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Profile();
}
