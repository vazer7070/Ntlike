using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;
using static Ntlike.Core.Reports.HtmlPage;

namespace Ntlike.Core.Trials;

/// <summary>Rapport d'essai en une page autonome : le résultat, ce qui ne va pas, puis tous les contrôles et les captures.</summary>
public static class TrialReportHtml
{
    /// <param name="report">Rapport.</param>
    /// <param name="readScreen">Contenu d'une capture d'après son nom ; null si elle manque.</param>
    public static string Render(TrialReport report, Func<string, byte[]?>? readScreen = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        var image = report.Image;
        var page = new HtmlPage(image.Preset.Length > 0 ? image.Preset : Name(image));
        page.Line($"<header><h1>{Text(page.Title)}</h1><p class=\"state {Tone(report.State)}\">{Text(report.Verdict)}</p></header>");
        page.Line("<dl class=\"figures\">" + string.Concat(new[]
        {
            ("Conformes", Count(report, TrialCheckState.Right)),
            ("À regarder", Count(report, TrialCheckState.Review)),
            ("Échecs", Count(report, TrialCheckState.Failed)),
            ("Non contrôlés", Count(report, TrialCheckState.Skipped)),
            ("Durée", TrialText.Duration(report.Seconds)),
        }.Where(f => f.Item2 != "0").Select(f => $"<div><dt>{Text(f.Item1)}</dt><dd>{Text(f.Item2)}</dd></div>")) + "</dl>");
        var hardware = report.Hardware;
        page.Table("Essai", ["", ""], new[]
        {
            new[] { "Image", Text(Name(image)) },
            ["Construction", Text(image.BuildId)],
            ["Date", Text(FrenchFormat.DateAndTime(report.Started))],
            ["Machine", Text($"{TrialText.Name(report.Engine)}, {hardware.MemoryMb} Mo, {hardware.Processors} processeur{(hardware.Processors > 1 ? "s" : string.Empty)}, {(image.Kind == TrialMediaKind.Disk ? string.Empty : $"disque de {hardware.DiskSizeGb} Go, ")}"
                + (hardware.SecureBoot == Presets.TrialSecureBoot.Off ? "sans Secure Boot" : "Secure Boot") + (hardware.Tpm ? ", TPM" : ", sans TPM"))],
            ["Réseau", Text(hardware.Switch.Length == 0 ? "isolé" : hardware.Switch)],
            ["Ajouté à côté de l'image", Text(string.Join('\n', report.Additions))],
        }.Where(r => r[1].Length > 0));

        foreach (var result in report.Results)
        {
            var title = TrialText.Name(result.Scenario);
            if (report.Results.Count > 1)
            {
                page.Line($"<h2>{Text(title)} <span class=\"{Class(result.State)}\">{Text(TrialText.Name(result.State))}</span></h2>");
            }

            page.Table(string.Empty, ["", ""], new[]
            {
                new[] { "Système", Text(result.System) },
                ["Contrôlé", Text(result.Reading)],
                ["Machine gardée", result.Kept ? Text(result.Machine) : string.Empty],
            }.Where(r => r[1].Length > 0));
            var attention = result.Checks.Where(c => c.State is TrialCheckState.Failed or TrialCheckState.Review).OrderBy(c => c.State != TrialCheckState.Failed).ToList();
            page.Table("À voir", ["", "", "Contrôle", "Attendu", "Constaté"], attention.Select(c => Row(c, withSection: true)));
            foreach (var section in result.Checks.Where(c => !attention.Contains(c)).GroupBy(c => c.Section))
            {
                var right = section.Count(c => c.State == TrialCheckState.Right);
                page.Details(section.Key, right > 0 ? $"{right} conforme{(right > 1 ? "s" : string.Empty)}" : string.Empty, ["", "Contrôle", "Attendu", "Constaté"], section.Select(c => Row(c, withSection: false)));
            }

            page.Details("Déroulement", TrialText.Duration(result.Seconds), ["", "", ""], result.Moments.Select(m => new[] { Text(TrialText.Duration(m.Seconds)), Text(m.Text), Screen(m.Screen, readScreen) }));
        }

        page.Line($"<footer>{Text(report.Id)} · NTLike {Text(Utilities.NtlikeVersion.Display(report.Version))}</footer>");
        return page.ToString();
    }

    /// <summary>Page qui compare deux essais.</summary>
    public static string Render(TrialComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        var (a, b) = (Title(comparison.Before), Title(comparison.After));
        var page = new HtmlPage($"{a} / {b}");
        page.Line($"<header><h1>{Text(a)}<br>{Text(b)}</h1><p class=\"state {(comparison.IsWorse ? "bad" : "ok")}\">{Text(comparison.Verdict)}</p></header>");
        page.Table("Résultats", ["", a, b], [["Verdict", Text(comparison.Before.Verdict), Text(comparison.After.Verdict)], ["Image", Text(Name(comparison.Before.Image)), Text(Name(comparison.After.Image))]]);
        foreach (var scenario in comparison.Differences.GroupBy(d => d.Scenario))
        {
            page.Table(scenario.Key, ["", "Contrôle", a, b], scenario.Select(d => new[] { Text(d.Section), Text(d.Name), Cell(d.Before), Cell(d.After) }));
        }

        return page.ToString();

        static string Title(TrialReport report) => $"{(report.Image.Preset.Length > 0 ? report.Image.Preset : Name(report.Image))}, {FrenchFormat.DateAndTime(report.Started)}";
        static string Cell(TrialCheck? check) => check is null ? Text("absent") : Badge(check) + (check.Actual.Length > 0 ? "<br>" + Text(check.Actual) : string.Empty);
    }

    internal static string Name(TrialImage image) => image.Kind == TrialMediaKind.Network ? "Démarrage par le réseau" : WinPath.GetFileName(WinPath.Normalize(image.Path));

    private static string[] Row(TrialCheck check, bool withSection)
    {
        var actual = Text(check.Actual) + (check.Detail.Length > 0 && check.Detail != check.Actual ? $"<details><summary>Détail</summary>{Text(check.Detail)}</details>" : string.Empty);
        return withSection ? [Badge(check), Text(check.Section), Text(check.Name), Text(check.Expected), actual] : [Badge(check), Text(check.Name), Text(check.Expected), actual];
    }

    private static string Badge(TrialCheck check) => $"<span class=\"{Class(check.State)}\">{Text(check.Ignored ? "Écarté" : TrialText.Name(check.State))}</span>";

    private static string Screen(string? name, Func<string, byte[]?>? read) =>
        name is null ? string.Empty
        : read?.Invoke(name) is not { } content ? Text(name)
        : $"<img loading=\"lazy\" alt=\"\" style=\"max-width:26rem;width:100%\" src=\"data:image/{(name.EndsWith(".png", StringComparison.Ordinal) ? "png" : "jpeg")};base64,{Convert.ToBase64String(content)}\">";

    private static string Count(TrialReport report, TrialCheckState state) => report.Checks.Count(c => c.State == state).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Tone(TrialCheckState state) => state switch { TrialCheckState.Right => "ok", TrialCheckState.Review => "warn", TrialCheckState.Failed => "bad", _ => string.Empty };

    private static string Class(TrialCheckState state) => Tone(state);
}
