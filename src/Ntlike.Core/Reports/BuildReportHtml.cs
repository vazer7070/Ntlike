using System.Globalization;
using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Reports;

/// <summary>Rapport en une page HTML autonome : ni script, ni fichier extérieur ; l'essentiel d'abord, les détails repliés, tout à l'impression.</summary>
public static class BuildReportHtml
{
    /// <summary>États qui demandent un regard.</summary>
    private static readonly ReportStatus[] Attention = [ReportStatus.Kept, ReportStatus.Returned, ReportStatus.Refused, ReportStatus.Failed, ReportStatus.NotRun, ReportStatus.NotFound];

    public static string Render(BuildReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var page = new Page(report.Preset.Length > 0 ? report.Preset : "Construction");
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
        page.Line($"<footer>{Text(report.Id)} · NTLike {Text(report.Version)}{string.Concat(report.Logs.Select(l => $" · {Log(l)}"))}</footer>");
        return page.ToString();
    }

    /// <summary>Page qui compare deux constructions.</summary>
    public static string Render(ReportComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        var (a, b) = (Name(comparison.A), Name(comparison.B));
        var page = new Page($"{a} / {b}");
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

    private static void Figures(Page page, BuildReport report)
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

    private static void Problems(Page page, BuildReport report)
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

    private static string Log(string log) => log.StartsWith("../", StringComparison.Ordinal)
        ? $"<a href=\"{Encode(string.Join('/', log.Split('/').Select(p => p == ".." ? p : Uri.EscapeDataString(p))))}\">{Text(log.Split('/')[^1])}</a>"
        : Text(log);

    private static string Hash(string? hash) => hash is null ? string.Empty : $"<code>{Text(hash)}</code>";

    private static string Size(long bytes) => Text(FrenchFormat.Size(bytes));

    private static string Duration(double seconds) => ActionText.Duration(TimeSpan.FromSeconds(seconds));

    private static string Text(string? text) => Encode(text ?? string.Empty).ReplaceLineEndings("<br>");

    /// <summary>Les accents restent lisibles dans le fichier (UTF-8).</summary>
    private static string Encode(string text) =>
        new StringBuilder(text).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").ToString();

    private sealed class Page
    {
        private const string Style = """
            :root{color-scheme:light}
            body{font:15px/1.45 "Segoe UI",system-ui,sans-serif;color:#1b1f24;background:#fff;max-width:68rem;margin:2rem auto;padding:0 1.5rem}
            header{display:flex;gap:1rem;align-items:center;justify-content:space-between}
            h1{font-size:1.7rem;margin:0}h2{font-size:1.05rem;margin:1.8rem 0 .4rem}
            .state{margin:0;padding:.25rem .8rem;border-radius:1rem;background:#eceff3;white-space:nowrap}
            .state.ok{background:#dff3e4;color:#14532d}.state.warn{background:#fdf0cd;color:#6b4500}.state.bad{background:#fde2e1;color:#8c1d18}
            .figures{display:flex;flex-wrap:wrap;gap:.6rem;margin:1.2rem 0}
            .figures div{border:1px solid #d5dae1;border-radius:.4rem;padding:.5rem .9rem}
            dt{font-size:.8rem;color:#57606a}dd{margin:0;font-size:1.15rem;font-weight:600}
            .error{border-left:4px solid #c62828;padding:.4rem .8rem;background:#fdf3f2;white-space:pre-line}
            table{border-collapse:collapse;width:100%}
            th{text-align:left;font-weight:600;font-size:.8rem;color:#57606a}
            th,td{padding:.28rem .7rem .28rem 0;border-bottom:1px solid #e6e9ed;vertical-align:top;overflow-wrap:anywhere}
            th,td:first-child{overflow-wrap:normal}
            code{font:.82rem Consolas,ui-monospace,monospace}
            table+details{margin-top:1.4rem}details{border-top:1px solid #d5dae1;padding:.5rem 0}details:last-of-type{border-bottom:1px solid #d5dae1}
            summary{cursor:pointer;font-weight:600}summary span{font-weight:400;color:#57606a;margin-left:.6rem}
            .ok{color:#17663a}.warn{color:#8a5a00}.bad{color:#b3261e;font-weight:600}
            .ok,.warn,.bad{white-space:nowrap}
            .bar{display:inline-block;height:.55em;background:#7aa7d9;margin-right:.5em;border-radius:2px}
            footer{margin-top:1.5rem;color:#57606a;font-size:.85rem}
            @media print{body{margin:0;max-width:none;font-size:11px}details::details-content{content-visibility:visible;height:auto}tr{break-inside:avoid}}
            """;

        private readonly StringBuilder _body = new();

        public Page(string title) => Title = title;

        public string Title { get; }

        public void Line(string html) => _body.Append(html).Append('\n');

        /// <summary>Tableau sous un titre ; rien s'il est vide.</summary>
        public void Table(string title, IReadOnlyList<string> headers, IEnumerable<string[]> rows)
        {
            if (Rows(headers, rows) is { } table)
            {
                Line($"<h2>{Text(title)}</h2>\n{table}");
            }
        }

        /// <summary>Tableau replié ; rien s'il est vide.</summary>
        public void Details(string title, string note, IReadOnlyList<string> headers, IEnumerable<string[]> rows, bool isOpen = false)
        {
            if (Rows(headers, rows) is { } table)
            {
                Line($"<details{(isOpen ? " open" : string.Empty)}><summary>{Text(title)}<span>{note}</span></summary>\n{table}</details>");
            }
        }

        /// <summary>Une colonne sans contenu n'est pas montrée.</summary>
        private static string? Rows(IReadOnlyList<string> headers, IEnumerable<string[]> rows)
        {
            var all = rows.ToList();
            var shown = Enumerable.Range(0, headers.Count).Where(i => all.Any(r => i < r.Length && r[i].Length > 0)).ToList();
            if (shown.Count == 0)
            {
                return null;
            }

            var table = new StringBuilder("<table>");
            if (shown.Any(i => headers[i].Length > 0))
            {
                table.Append("<thead><tr>").AppendJoin(string.Empty, shown.Select(i => $"<th>{Text(headers[i])}</th>")).Append("</tr></thead>");
            }

            foreach (var row in all)
            {
                table.Append("<tr>").AppendJoin(string.Empty, shown.Select(i => $"<td>{(i < row.Length ? row[i] : string.Empty)}</td>")).Append("</tr>\n");
            }

            return table.Append("</table>").ToString();
        }

        public override string ToString() =>
            $"<!DOCTYPE html>\n<html lang=\"fr\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width\">\n<title>{Text(Title)}</title>\n<style>\n{Style}\n</style>\n</head>\n<body>\n{_body}</body>\n</html>\n";
    }
}
