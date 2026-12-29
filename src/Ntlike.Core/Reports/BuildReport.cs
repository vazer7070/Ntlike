using System.Text.Json;
using System.Text.RegularExpressions;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;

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

    /// <summary>
    /// Journaux texte : chemin relatif au dossier du rapport (<see cref="LogsFrom"/>), ou nom seul s'ils ne peuvent pas être atteints ainsi.
    /// </summary>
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
            Sections = [.. entries.GroupBy(e => e.Section, StringComparer.OrdinalIgnoreCase).OrderBy(g => ReportSections.Order(g.Key)).Select(g => new ReportSection(g.Key, ReportSections.Title(g.Key), [.. OnePerImage(g)]))],
            Images = images,
            Steps = [.. journal.Steps.Select((s, i) => new ReportStep(i + 1, Anonymous(s.Title)!, s.Target, s.State, s.Seconds) { Error = Anonymous(s.Error), Warnings = [.. s.Warnings.Select(w => Anonymous(w)!)] })],
            Logs = LogsFrom(journal, journal.Folder),
        };
    }

    /// <summary>Une mise à jour ajoutée en plusieurs passes n'a qu'une ligne par image ; ce qui vient d'être ajouté n'est pas « déjà présent ».</summary>
    private static IEnumerable<ReportEntry> OnePerImage(IGrouping<string, ReportEntry> section)
    {
        if (!section.Key.Equals(ReportSections.Updates, StringComparison.OrdinalIgnoreCase))
        {
            return section.Distinct();
        }

        var added = section.Where(e => e.Status == ReportStatus.Added).Select(e => (e.Image, e.Name)).ToHashSet();
        return section
            .Where(e => e.Status != ReportStatus.Info || e.Detail?.StartsWith(UpdatePackageGuard.AlreadyPresent, StringComparison.Ordinal) != true || !added.Contains((e.Image, e.Name)))
            .DistinctBy(e => (e.Image, e.Name, e.Status, e.Detail));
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

        // Une application retirée est nommée avec sa version, qui n'est pas forcément celle de l'image finale.
        var family = entry.Name.IndexOf('_') is > 0 and var cut ? entry.Name[..cut] : entry.Name;
        foreach (var apps in entry.Section == ReportSections.Features ? [] : new[] { content.Apps, content.SystemApps })
        {
            if ((apps.ContainsKey(entry.Name) ? entry.Name : apps.ContainsKey(family) ? family : null) is { } name)
            {
                return entry with { Status = ReportStatus.Returned, Name = name, Detail = apps[name] is { Length: > 0 } version ? version : entry.Detail };
            }
        }

        var isBack = entry.Section == ReportSections.Features
            ? content.Features.TryGetValue(entry.Name, out var state) && state == "activée"
            : new[] { content.Capabilities, content.Packages, content.Services, content.Tasks }.Any(c => c.ContainsKey(entry.Name) || c.ContainsKey(family));
        return isBack ? entry with { Status = ReportStatus.Returned } : entry;
    }

    /// <summary>Chaque édition qui reprend le Winre.wim d'une autre épargne le temps de son traitement.</summary>
    private static double WinReSaved(BuildJournal journal)
    {
        var serviced = journal.Steps.Where(s => s.Id.StartsWith("winre#", StringComparison.OrdinalIgnoreCase)).ToList();
        var times = serviced.Count(s => s.Phase == PlanPhase.Unmount);
        return times == 0 ? 0 : serviced.Sum(s => s.Seconds) / times * journal.Steps.Count(s => s.Id.Contains(":winre.copy:", StringComparison.OrdinalIgnoreCase) && s.State == JournalStepState.Succeeded);
    }

    /// <summary>
    /// Journaux d'une construction, vus d'un dossier. Un autre disque, un autre partage ou un chemin qui nommerait un compte : le nom seul.
    /// </summary>
    internal static IReadOnlyList<string> LogsFrom(BuildJournal journal, string folder)
    {
        return [.. journal.Logs.Select(l => WinPath.IsUnder(l, journal.Workspace) && Relative(l) is { } relative && Anonymous("/" + relative) == "/" + relative ? relative : Name(l))];

        string? Relative(string log)
        {
            var (from, to) = (Parts(folder), Parts(log));
            if (from[0].Equals(to[0], StringComparison.OrdinalIgnoreCase) is false)
            {
                return null;
            }

            var common = from.Zip(to).TakeWhile(p => p.First.Equals(p.Second, StringComparison.OrdinalIgnoreCase)).Count();
            return string.Concat(Enumerable.Repeat("../", from.Length - common)) + string.Join('/', to[common..]);
        }

        // Le lecteur ou le partage est le premier élément ; vide pour un dossier de Linux.
        static string[] Parts(string path)
        {
            var parts = Slashes(WinPath.TrimTrailingSeparator(WinPath.Normalize(path))).Split('/');
            return WinPath.IsUnc(path) && parts.Length >= 4 ? [string.Join('/', parts[..4]), .. parts[4..]] : parts;
        }
    }

    private static string Slashes(string path) => path.Replace('\\', '/');

    private static string Name(string path) => Slashes(path).TrimEnd('/').Split('/')[^1];

    /// <summary>
    /// Le nom va jusqu'au séparateur ou au guillemet suivant, espaces compris ; sans l'un ni l'autre, il s'arrête au premier espace, car la
    /// suite est la phrase.
    /// </summary>
    [GeneratedRegex(@"((?:[A-Za-z]:)?[\\/](?:Users|home)[\\/])(?!Public\b|Default\b|All Users\b)(?:(?:[^\\/""'«»:\r\n]|(?<=\w)'(?=\w))+(?<=\S)(?=[\\/""»]|'(?!\w))|[^\\/\s""'«»:]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Profile();
}
