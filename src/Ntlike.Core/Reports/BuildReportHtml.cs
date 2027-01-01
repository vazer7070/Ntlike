using System.Globalization;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;
using static Ntlike.Core.Reports.HtmlPage;

namespace Ntlike.Core.Reports;

/// <summary>Rapport en une page HTML autonome : ni script, ni fichier extérieur ; l'essentiel d'abord, les détails repliés, tout à l'impression.</summary>
public static class BuildReportHtml
{
    /// <summary>États qui demandent un regard.</summary>
    private static readonly ReportStatus[] Attention = [ReportStatus.Kept, ReportStatus.Returned, ReportStatus.Refused, ReportStatus.Failed, ReportStatus.NotRun, ReportStatus.NotFound];

    public static string Render(BuildReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var page = new HtmlPage(report.Preset.Length > 0 ? report.Preset : "Construction");
        page.Line($"<header><h1>{Text(page.Title)}</h1><p class=\"state {Tone(report.State)}\">{Text(ReportText.State(report.State))}</p></header>");
        Figures(page, report);
        if (report.Error is { } error)
        {
            page.Line($"<p class=\"error\">{Text(error)}</p>");
        }

        page.Table("Fichiers produits", ["", "Fichier", "Taille", "SHA-256"], report.Outputs.Select(o => new[] { Text(o.Label), Text(o.Name), Size(o.Bytes), Hash(o.Sha256) }));
        page.Table("Origine", ["", ""], Origin(report));
        Problems(page, report);
        foreach (var section in report.Sections)
        {
            page.Details(
                section.Title,
                Counts(section.Entries),
                ["État", "Élément", "Détail", "Image"],
                section.Entries.OrderBy(e => Array.IndexOf(Attention, e.Status) < 0).Select(e => new[] { Badge(e.Status), Text(e.Name), Text(e.Detail), Text(e.Image) }));
        }

        foreach (var image in report.Images)
        {
            page.Details(
                image.Name,
                image.BytesBefore is { } before && image.BytesAfter is { } after ? $"{Size(before)} → {Size(after)}" : Counts(image.Differences),
                ["", "Élément", "Avant", "Après", ""],
                image.Differences.Select(d => new[] { Text(d.Kind), Text(d.Name), Text(d.Before), Text(d.After), Badge(d.Status) }));
        }

        var longest = report.Steps.Select(s => s.Seconds).DefaultIfEmpty().Max();
        page.Details(
            "Étapes",
            ActionText.Count(report.Steps.Count, "étape", "étapes"),
            ["", "Étape", "Image", "", "Durée"],
            report.Steps.Select(s => new[]
            {
                s.Number.ToString(CultureInfo.InvariantCulture),
                Text(s.Title),
                Text(s.Image),
                s.State is JournalStepState.Succeeded ? string.Empty : Text(ReportText.Step(s.State)),
                s.Seconds > 0 ? $"<span class=\"bar\" style=\"width:{(longest > 0 ? s.Seconds / longest * 6 : 0).ToString("0.##", CultureInfo.InvariantCulture)}em\"></span>{Text(Duration(s.Seconds))}" : string.Empty,
            }));
        page.Line($"<footer>{Text(report.Id)} · NTLike {Text(Utilities.NtlikeVersion.Display(report.Version))}{string.Concat(report.Logs.Select(l => $" · {Log(l)}"))}</footer>");
        return page.ToString();
    }

    /// <summary>Page qui compare deux constructions.</summary>
    public static string Render(ReportComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        var (a, b) = (Name(comparison.A), Name(comparison.B));
        var page = new HtmlPage($"{a} / {b}");
        page.Line($"<header><h1>{Text(a)}<br>{Text(b)}</h1><p class=\"state\">{(comparison.IsSame ? "Identiques" : "Différentes")}</p></header>");
        page.Table("Constructions", ["", a, b, ""], Rows(comparison.Results).Select(r => r[1..]));
        page.Details("Demandes", Number(comparison.Entries.Count), ["", "Élément", a, b], Rows(comparison.Entries).Select(r => r[..^1]), isOpen: true);
        foreach (var image in comparison.Images)
        {
            page.Details(image.Name, Counts(image.Differences), ["", "Élément", a, b, ""], Rows(image.Differences), isOpen: true);
        }

        return page.ToString();

        static string Number(int count) => $"{count.ToString(CultureInfo.InvariantCulture)} différence{(count > 1 ? "s" : string.Empty)}";
        static string Name(BuildReport report) => $"{report.Preset}, {FrenchFormat.DateAndTime(report.Started)}";
        static IEnumerable<string[]> Rows(IEnumerable<ReportDifference> differences) => differences.Select(d => new[] { Text(d.Kind), Text(d.Name), Text(d.Before), Text(d.After), Badge(d.Status) });
    }

    private static void Figures(HtmlPage page, BuildReport report)
    {
        var figures = new List<(string Label, string Value)>
        {
            ("Durée", Duration(report.Seconds)),
            ("Images", string.Join(", ", report.Images.Where(i => i.BytesBefore is not null && i.BytesAfter is not null).Select(i => $"{Size(i.BytesBefore!.Value)} → {Size(i.BytesAfter!.Value)}"))),
            ("Retirés", Number(ReportStatus.Removed)),
            ("Ajoutés", Number(ReportStatus.Added)),
            ("Revenus", Number(ReportStatus.Returned)),
            ("Échecs", Failures(report)),
            ("Avertissements", report.Steps.Sum(s => s.Warnings.Count) is > 0 and var count ? count.ToString(CultureInfo.InvariantCulture) : string.Empty),
            ("Temps épargné", report.SavedSeconds > 0 ? Duration(report.SavedSeconds) : string.Empty),
        };
        page.Line("<dl class=\"figures\">" + string.Concat(figures.Where(f => f.Value.Length > 0).Select(f => $"<div><dt>{Text(f.Label)}</dt><dd>{Text(f.Value)}</dd></div>")) + "</dl>");

        string Number(ReportStatus status) => report.Entries(status).Count() is > 0 and var count ? count.ToString(CultureInfo.InvariantCulture) : string.Empty;
    }

    private static string Failures(BuildReport report) =>
        report.Steps.Count(s => s.State == JournalStepState.Failed) + report.Entries(ReportStatus.Refused).Count() is > 0 and var count ? count.ToString(CultureInfo.InvariantCulture) : string.Empty;

    private static IEnumerable<string[]> Origin(BuildReport report)
    {
        if (report.Source is { } source)
        {
            yield return ["Source", Text(source.Name) + (source.Bytes > 0 ? $", {Size(source.Bytes)}" : string.Empty) + (source.Sha256 is { } hash ? $"<br>{Hash(hash)}" : string.Empty)];
        }

        yield return ["Éditions", Text(string.Join(", ", report.Editions))];
        yield return ["Début", Text(FrenchFormat.DateAndTime(report.Started))];
        yield return ["Fin", Text(FrenchFormat.DateAndTime(report.Ended))];
        if (report.Resumed > 0)
        {
            yield return ["Reprises", report.Resumed.ToString(CultureInfo.InvariantCulture)];
        }
    }

    private static void Problems(HtmlPage page, BuildReport report)
    {
        page.Table("Échecs", ["Étape", "Message"], report.Steps.Where(s => s.Error is not null).Select(s => new[] { Text(Where(s)), Text(s.Error) }));
        page.Table(
            "À vérifier",
            ["État", "Élément", "Détail", "Image"],
            report.Entries(ReportStatus.Kept, ReportStatus.Returned, ReportStatus.Refused, ReportStatus.Failed).Select(e => new[] { Badge(e.Status), Text(e.Name), Text(e.Detail), Text(e.Image) }));
        page.Table("Avertissements", ["Étape", "Message"], report.Steps.SelectMany(s => s.Warnings.Select(w => new[] { Text(Where(s)), Text(w) })));

        static string Where(ReportStep step) => step.Image is null || step.Title.Contains(step.Image, StringComparison.Ordinal) ? step.Title : $"{step.Title} — {step.Image}";
    }

    private static string Counts(IEnumerable<ReportEntry> entries) => Counts(entries.Select(e => e.Status));

    private static string Counts(IEnumerable<ReportDifference> differences) => Counts(differences.Select(d => d.Status));

    private static string Counts(IEnumerable<ReportStatus> statuses) =>
        string.Join(", ", statuses.GroupBy(s => s).OrderBy(g => g.Key).Select(g => $"{g.Count().ToString(CultureInfo.InvariantCulture)} {Words(g.Key, g.Count())}"));

    /// <summary>« 3 retirés », « 2 échecs », « 2 non faits ».</summary>
    private static string Words(ReportStatus status, int count) =>
        count < 2 || status is ReportStatus.Info ? ReportText.Status(status) : status is ReportStatus.Kept ? "gardés (protection)" : ReportText.Status(status) + "s";

    private static string Badge(ReportStatus status) =>
        $"<span class=\"{(status is ReportStatus.Failed or ReportStatus.Refused ? "bad" : Attention.Contains(status) ? "warn" : "ok")}\">{Text(ReportText.Status(status))}</span>";

    private static string Tone(BuildState state) => state switch
    {
        BuildState.Succeeded => "ok",
        BuildState.CompletedWithErrors or BuildState.Cancelled or BuildState.Abandoned => "warn",
        BuildState.Failed => "bad",
        _ => string.Empty,
    };

    private static string Log(string log) => log.Contains('/', StringComparison.Ordinal)
        ? $"<a href=\"{Encode(string.Join('/', log.Split('/').Select(p => p == ".." ? p : Uri.EscapeDataString(p))))}\">{Text(log.Split('/')[^1])}</a>"
        : Text(log);

    private static string Hash(string? hash) => hash is null ? string.Empty : $"<code>{Text(hash)}</code>";

    private static string Size(long bytes) => Text(FrenchFormat.Size(bytes));

    private static string Duration(double seconds) => ActionText.Duration(TimeSpan.FromSeconds(seconds));
}
