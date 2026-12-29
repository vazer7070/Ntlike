using System.Globalization;
using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;
using static Ntlike.Core.Reports.HtmlPage;

namespace Ntlike.Core.Deployment.Reports;

/// <summary>Liste des ordinateurs en CSV (point-virgule, pour Excel en français) ou en une page HTML autonome.</summary>
public static class ComputerReportExport
{
    private static readonly string[] Headers = ["Verdict", "Nom", "Modèle", "Numéro de série", "Image", "Système", "Domaine", "Pilotes manquants", "Logiciels", "Rapport", "Déployé", "À vérifier"];

    /// <summary>À écrire en UTF-8 avec BOM : Excel lit alors les accents.</summary>
    public static string Csv(IEnumerable<ComputerReportEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var text = new StringBuilder().AppendJoin(';', Headers).Append("\r\n");
        foreach (var e in entries)
        {
            text.AppendJoin(';', new[]
            {
                ComputerReportText.Verdict(e.Verdict), e.Name, e.Model, e.Serial, e.Image, e.Report?.Image.Version ?? string.Empty, e.Domain,
                e.Report is null ? string.Empty : e.MissingDrivers.ToString(CultureInfo.InvariantCulture), Ratio(e), ComputerReportText.Date(e),
                e.Deployed is { } deployed ? FrenchFormat.DateAndTime(deployed) : string.Empty, string.Join(" | ", e.Reasons),
            }.Select(Cell)).Append("\r\n");
        }

        return text.ToString();

        // « 5/6 » serait une date pour Excel.
        static string Ratio(ComputerReportEntry entry) => entry.Software is { Total: > 0 } s ? string.Create(CultureInfo.InvariantCulture, $"{s.Installed} sur {s.Total}") : string.Empty;
    }

    public static string Html(IReadOnlyList<ComputerReportEntry> entries, string title = "Ordinateurs")
    {
        ArgumentNullException.ThrowIfNull(entries);
        var page = new HtmlPage(title);
        page.Line($"<header><h1>{Text(title)}</h1><p class=\"state\">{Text(FrenchFormat.DateAndTime(DateTimeOffset.Now))}</p></header>");
        page.Line("<dl class=\"figures\">" + string.Concat(Enum.GetValues<ComputerVerdict>().Select(v => (Verdict: v, Count: entries.Count(e => e.Verdict == v))).Where(v => v.Count > 0)
            .Select(v => $"<div><dt>{Text(ComputerReportText.Verdict(v.Verdict))}</dt><dd>{v.Count.ToString(CultureInfo.InvariantCulture)}</dd></div>")) + "</dl>");
        page.Table(
            "Ordinateurs",
            ["", "Nom", "Modèle", "Image", "Domaine", "Pilotes", "Logiciels", "Rapport"],
            entries.OrderByDescending(e => e.NeedsAttention).Select(e => new[] { Badge(e.Verdict), Text(e.Name), Text(e.Model), Text(e.Image), Text(e.Domain), Text(ComputerReportText.Drivers(e)), Text(ComputerReportText.SoftwareCount(e)), Text(ComputerReportText.Date(e)) }));
        foreach (var entry in entries.Where(e => e.NeedsAttention))
        {
            page.Details(entry.Name, Text(ComputerReportText.Verdict(entry.Verdict)), [""], entry.Reasons.Select(r => new[] { Text(r) }), isOpen: true);
        }

        return page.ToString();
    }

    /// <summary>Rapport d'un seul ordinateur.</summary>
    public static string Html(ComputerReportEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var page = new HtmlPage(entry.Name);
        page.Line($"<header><h1>{Text(entry.Name)}</h1><p class=\"state {Tone(entry.Verdict)}\">{Text(ComputerReportText.Verdict(entry.Verdict))}</p></header>");
        page.Table("À vérifier", [""], entry.Reasons.Select(r => new[] { Text(r) }));
        foreach (var (title, rows) in ComputerReportText.Sections(entry))
        {
            page.Table(title, ["", ""], rows.Select(r => new[] { Text(r.Label), Text(r.Value) }));
        }

        if (entry.Report is not { } report)
        {
            return page.ToString();
        }

        page.Table("Périphériques en erreur", ["Périphérique", "Identifiant", "Code"], report.Devices.Select(d => new[] { Text(d.Name), Text(d.Id), d.Code.ToString(CultureInfo.InvariantCulture) }));
        page.Table("Différences avec le preset", ["Élément", "État"], report.Differences.Select(d => new[] { Text(d.Name), Text(d.State) }));
        page.Table(
            "Logiciels",
            ["", "Logiciel", "Détail", "Durée"],
            report.Software.Select(s => new[] { $"<span class=\"{(s.State is ReportedSoftwareState.Failed or ReportedSoftwareState.Missing ? "bad" : s.State == ReportedSoftwareState.Deferred ? "warn" : "ok")}\">{Text(ComputerReportText.Software(s.State))}</span>", Text(s.Name), Text(s.Message), Duration(s.Seconds) }));
        page.Table(
            "Étapes",
            ["Étape", "Début", "Durée", "Redémarrages", ""],
            report.Phases.Select(p => new[] { Text(ComputerReportText.Phase(p.Name)), p.Started is { } started ? Text(FrenchFormat.DateAndTime(started)) : string.Empty, Duration(p.Seconds), p.Restarts > 0 ? p.Restarts.ToString(CultureInfo.InvariantCulture) : string.Empty, p.Reference ? "machine de référence" : string.Empty }));
        page.Table("Remarques", [""], report.Notes.Select(n => new[] { Text(n) }));
        page.Details("Journal", string.Empty, [""], report.Journal.Select(l => new[] { Text(l) }), isOpen: true);
        page.Line($"<footer>{Text(string.Join(" · ", new[] { FrenchFormat.DateAndTime(report.Written), report.Image.Id }.Where(t => t.Length > 0)))}</footer>");
        return page.ToString();
    }

    private static string Badge(ComputerVerdict verdict) => $"<span class=\"{Tone(verdict)}\">{Text(ComputerReportText.Verdict(verdict))}</span>";

    private static string Tone(ComputerVerdict verdict) => verdict switch { ComputerVerdict.Right => "ok", ComputerVerdict.Failed => "bad", _ => "warn" };

    private static string Duration(int seconds) => seconds > 0 ? Text(ActionText.Duration(TimeSpan.FromSeconds(seconds))) : string.Empty;

    /// <summary>Une valeur venue d'un ordinateur ne devient jamais une formule du tableur.</summary>
    private static string Cell(string value)
    {
        var text = value.Length > 0 && "=+-@\t\r".Contains(value[0], StringComparison.Ordinal) ? "'" + value : value;
        return text.AsSpan().IndexOfAny(";\"\r\n") >= 0 ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }
}
