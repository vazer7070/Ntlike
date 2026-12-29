using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Reports;

/// <summary>Un ordinateur de la liste : son dernier rapport, ou ce que FOG sait de lui s'il n'en a pas rendu.</summary>
public sealed record ComputerReportEntry
{
    public required string Name { get; init; }

    /// <summary>Verdict, écarts avec le preset et FOG compris.</summary>
    public ComputerVerdict Verdict { get; init; }

    /// <summary>Raisons du verdict : celles du rapport, puis les écarts.</summary>
    public IReadOnlyList<string> Reasons { get; init; } = [];

    /// <summary>Dernier rapport ; null si l'ordinateur n'en a jamais rendu.</summary>
    public ComputerReport? Report { get; init; }

    /// <summary>Dernier déploiement par FOG ; null s'il est inconnu.</summary>
    public DateTimeOffset? Deployed { get; init; }

    /// <summary>Hôte de FOG ; null pour un rapport d'un dossier.</summary>
    public int? HostId { get; init; }

    /// <summary>Dernier passage de l'agent FOG.</summary>
    public DateTimeOffset? AgentSeen { get; init; }

    /// <summary>Secure Boot d'après FOG, qui ne connaît pas les certificats ; vide s'il n'en sait rien.</summary>
    public string FogSecureBoot { get; init; } = string.Empty;

    /// <summary>« actif, 2011 et 2023 » : d'après le rapport, sinon d'après FOG.</summary>
    public string SecureBoot => Report?.SecureBoot?.Summary ?? Report?.Start.SecureBoot switch { true => "actif", false => "désactivé", _ => FogSecureBoot };

    /// <summary>Fichier du rapport ; null s'il vient de FOG.</summary>
    public string? File { get; init; }

    public string Model { get; init; } = string.Empty;

    public string Serial { get; init; } = string.Empty;

    /// <summary>Image : preset du rapport, sinon image de l'hôte dans FOG.</summary>
    public string Image { get; init; } = string.Empty;

    /// <summary>Domaine joint ; vide sinon.</summary>
    public string Domain { get; init; } = string.Empty;

    public int MissingDrivers => Report?.Devices.Count(d => d.IsDriverMissing) ?? 0;

    /// <summary>Logiciels installés, et ceux que le preset demande.</summary>
    public (int Installed, int Total) Software => Report is null ? (0, 0)
        : (Report.Software.Count(s => s.State == ReportedSoftwareState.Succeeded), Report.Software.Count(s => s.State != ReportedSoftwareState.Skipped));

    /// <summary>Son dernier rapport attend encore une étape : un nouveau dirait la suite.</summary>
    public bool IsWaiting => Report is { Waiting.Count: > 0 };

    public bool NeedsAttention => Verdict != ComputerVerdict.Right;

    /// <summary>Entrée d'un rapport, sans rien à quoi le comparer.</summary>
    public static ComputerReportEntry Of(ComputerReport report, string? file = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new ComputerReportEntry
        {
            Name = report.Name.Current,
            Verdict = report.Verdict,
            Reasons = [.. report.Reasons, .. report.Waiting],
            Report = report,
            File = file,
            Model = ComputerReportText.Model(report.Computer.Manufacturer, report.Computer.Model),
            Serial = report.Computer.Serial,
            Image = report.Image.Preset,
            Domain = report.Domain.Joined ? report.Domain.Name : string.Empty,
        };
    }

    /// <summary>Ajoute des écarts : un ordinateur conforme devient à vérifier.</summary>
    public ComputerReportEntry With(IReadOnlyCollection<string> differences) => differences.Count == 0 ? this : this with
    {
        Verdict = Verdict == ComputerVerdict.Right ? ComputerVerdict.Review : Verdict,
        Reasons = [.. Reasons, .. differences.Except(Reasons)],
    };

    /// <summary>Le dernier rapport de chaque ordinateur : le même peut avoir un rapport sous un ancien nom, ou à deux endroits.</summary>
    public static IReadOnlyList<ComputerReportEntry> Latest(IEnumerable<ComputerReportEntry> entries) =>
        [.. entries
            .GroupBy(e => e.Report is { Key.Length: > 0 } report ? report.Key : "nom:" + e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(e => e.Report?.Written ?? DateTimeOffset.MinValue).First())
            .OrderBy(e => e.Name, NaturalOrder)];

    /// <summary>PC-2 avant PC-10.</summary>
    internal static IComparer<string> NaturalOrder { get; } = StringComparer.Create(FrenchFormat.Culture, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering);
}
