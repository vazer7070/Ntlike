using System.Globalization;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Reports;

/// <summary>Une ligne du détail d'un rapport.</summary>
/// <param name="Label">Libellé, ou nom de l'élément.</param>
/// <param name="Value">Valeur.</param>
/// <param name="IsProblem">L'élément explique le verdict.</param>
public sealed record ComputerReportLine(string Label, string Value, bool IsProblem = false);

/// <summary>Une rubrique du détail d'un rapport.</summary>
public sealed record ComputerReportSection(string Title, IReadOnlyList<ComputerReportLine> Lines);

/// <summary>Textes des rapports d'ordinateurs.</summary>
public static class ComputerReportText
{
    public static string Verdict(ComputerVerdict verdict) => verdict switch
    {
        ComputerVerdict.Right => "Conforme",
        ComputerVerdict.Review => "À vérifier",
        ComputerVerdict.Failed => "Échec",
        _ => "Sans rapport",
    };

    public static string Software(ReportedSoftwareState state) => state switch
    {
        ReportedSoftwareState.Succeeded => "installé",
        ReportedSoftwareState.Skipped => "non concerné",
        ReportedSoftwareState.Deferred => "en attente",
        ReportedSoftwareState.Failed => "échec",
        ReportedSoftwareState.Pending => "à la première session",
        _ => "non installé",
    };

    /// <summary>« 5/6 » ; vide sans logiciel.</summary>
    public static string SoftwareCount(ComputerReportEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var (installed, total) = entry.Software;
        return total == 0 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"{installed}/{total}");
    }

    public static string Drivers(ComputerReportEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.MissingDrivers switch { 0 => string.Empty, 1 => "1 manquant", var n => string.Create(CultureInfo.InvariantCulture, $"{n} manquants") };
    }

    public static string Date(ComputerReportEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Report is { } report ? FrenchFormat.DateAndTime(report.Written) : string.Empty;
    }

    /// <summary>Marque et modèle, sans répéter la marque.</summary>
    public static string Model(string manufacturer, string model) =>
        manufacturer.Length == 0 || model.StartsWith(manufacturer, StringComparison.OrdinalIgnoreCase) ? model : $"{manufacturer} {model}".Trim();

    public static string Phase(string name) => name switch
    {
        "PostSetup" => "Premier démarrage",
        "FirstLogon" => "Première session",
        "Deferred" => "Logiciels reportés",
        "CloneSetup" => "Ordinateur cloné",
        _ => name,
    };

    public static string YesNo(bool? value) => value switch { true => "oui", false => "non", _ => string.Empty };

    /// <summary>Détails d'un rapport, par rubrique ; une ligne sans valeur n'y est pas.</summary>
    public static IEnumerable<(string Title, IReadOnlyList<(string Label, string Value)> Rows)> Sections(ComputerReportEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Report is not { } r)
        {
            yield return Section("Ordinateur", ("Modèle", entry.Model), ("Numéro de série", entry.Serial), ("Image", entry.Image), ("Domaine", entry.Domain), ("Secure Boot", entry.SecureBoot), ("Déployé", When(entry.Deployed)), ("Agent FOG vu", When(entry.AgentSeen)));
            yield break;
        }

        yield return Section(
            "Ordinateur",
            ("Modèle", entry.Model),
            ("Numéro de série", r.Computer.Serial),
            ("Adresses", string.Join(", ", r.Computer.Addresses.Select(Address).Concat(r.Computer.Networks))),
            ("Démarrage", string.Join(", ", new[] { r.Start.Uefi switch { true => "UEFI", false => "BIOS", _ => null }, r.Start.SecureBoot switch { true => "Secure Boot", false => "sans Secure Boot", _ => null }, r.Start.Tpm.Length > 0 ? "TPM " + r.Start.Tpm : null }.Where(t => t is not null))),
            ("BitLocker", r.Start.BitLocker switch { "on" => "activé", "off" => "désactivé", "locked" => "verrouillé", _ => string.Empty }),
            ("Espace libre", r.Disk.Size > 0 ? $"{FrenchFormat.Gigabytes(r.Disk.Free)} sur {FrenchFormat.Gigabytes(r.Disk.Size)}" : string.Empty));
        if (r.SecureBoot is { } secureBoot)
        {
            yield return Section("Secure Boot", [.. secureBoot.Lines().Select(l => (l.Label, l.Value))]);
        }

        yield return Section(
            "Image",
            ("Preset", r.Image.Preset),
            ("Construite", DateTimeOffset.TryParse(r.Image.Date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var built) ? FrenchFormat.DateAndTime(built) : string.Empty),
            ("Construction", r.Image.Id),
            ("Système", $"{r.Image.Edition} {r.Image.Release} ({r.Image.Version})".Trim()),
            ("Installée", When(r.Image.Installed)),
            ("Déployée", When(entry.Deployed)));
        yield return Section(
            "Nom et domaine",
            ("Nom", r.Name.Current),
            ("Nom attendu", Differs(r.Name.Expected, r.Name.Current)),
            ("Nom au redémarrage", r.Name.Next),
            (r.Domain.Joined ? "Domaine" : "Groupe de travail", r.Domain.Name),
            ("Domaine attendu", Differs(r.Domain.Expected, r.Domain.Joined ? r.Domain.Name : string.Empty)),
            ("Unité", r.Domain.Unit),
            ("Unité attendue", r.Domain.Unit.Length > 0 ? Differs(r.Domain.ExpectedUnit, r.Domain.Unit) : r.Domain.ExpectedUnit),
            ("Canal sécurisé", YesNo(r.Domain.Channel)));
        if (r.Fog is { } fog)
        {
            yield return Section("Client FOG", ("Service", $"{fog.Client} {fog.Version}, {(fog.Running ? "démarré" : "arrêté")}".Replace(" ,", ",", StringComparison.Ordinal)), ("Serveur", fog.Server), ("Accepté", YesNo(fog.Approved)));
        }

        static string Differs(string expected, string current) => expected.Equals(current, StringComparison.OrdinalIgnoreCase) ? string.Empty : expected;
        static string When(DateTimeOffset? date) => date is { } d ? FrenchFormat.DateAndTime(d) : string.Empty;
        static (string, IReadOnlyList<(string, string)>) Section(string title, params (string Label, string Value)[] rows) => (title, [.. rows.Where(x => x.Value.Length > 0)]);
    }

    /// <summary>Tout le détail d'un rapport : ses rubriques, puis les périphériques, les logiciels, les étapes et les remarques. Une rubrique vide n'y est pas.</summary>
    public static IEnumerable<ComputerReportSection> Details(ComputerReportEntry entry)
    {
        var sections = Sections(entry).Select(s => new ComputerReportSection(s.Title, [.. s.Rows.Select(r => new ComputerReportLine(r.Label, r.Value))]));
        if (entry.Report is { } report)
        {
            sections = sections
                .Append(new("Périphériques en erreur", [.. report.Devices.Select(d => new ComputerReportLine(d.Name, $"{d.Id}, {(d.IsDriverMissing ? "pilote manquant" : $"code {d.Code.ToString(CultureInfo.InvariantCulture)}")}", IsProblem: true))]))
                .Append(new("Différences avec le preset", [.. report.Differences.Select(d => new ComputerReportLine(d.Name, d.State, IsProblem: true))]))
                .Append(new("Logiciels", [.. report.Software.Select(s => new ComputerReportLine(s.Name, Join(Software(s.State), s.Message, Duration(s.Seconds)), s.State is ReportedSoftwareState.Failed or ReportedSoftwareState.Missing or ReportedSoftwareState.Deferred))]))
                .Append(new("Étapes", [.. report.Phases.Select(p => new ComputerReportLine(Phase(p.Name), Join(Duration(p.Seconds), Restarts(p.Restarts), p.Reference ? "machine de référence" : null, p.ExitCode is 0 or 3010 ? null : $"code {p.ExitCode.ToString(CultureInfo.InvariantCulture)}")))]))
                .Append(new("Remarques", [.. report.Notes.Select(n => n.Split(" : ", 2)).Select(n => new ComputerReportLine(n[0], n.Length > 1 ? n[1] : string.Empty))]));
        }

        return sections.Where(s => s.Lines.Count > 0);

        static string Join(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrEmpty(p)));
        static string? Duration(int seconds) => seconds > 0 ? Execution.ActionText.Duration(TimeSpan.FromSeconds(seconds)) : null;
        static string? Restarts(int count) => count switch { 0 => null, 1 => "1 redémarrage", _ => $"{count.ToString(CultureInfo.InvariantCulture)} redémarrages" };
    }

    /// <summary>02155D000021 → 02:15:5D:00:00:21.</summary>
    public static string Address(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.Length == 12 ? string.Join(':', address.Chunk(2).Select(c => new string(c))) : address;
    }
}
