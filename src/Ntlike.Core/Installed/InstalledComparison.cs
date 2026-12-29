using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ntlike.Core.Reports;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Installed;

public enum DifferenceKind
{
    /// <summary>Présent alors que le preset le retire.</summary>
    Present,

    /// <summary>Absent alors que le preset l'ajoute.</summary>
    Missing,

    /// <summary>Présent, dans un autre état que celui du preset.</summary>
    Different,
}

/// <summary>Différence entre un Windows installé et un preset.</summary>
public sealed record InstalledDifference
{
    /// <summary>Section (<see cref="ReportSections"/>).</summary>
    public string Section { get; init; } = string.Empty;

    public DifferenceKind Kind { get; init; }

    public string Name { get; init; } = string.Empty;

    public string Expected { get; init; } = string.Empty;

    public string Actual { get; init; } = string.Empty;

    /// <summary>« présent », « absent », « activée au lieu de désactivée », « désactivée au lieu d'activée ».</summary>
    [JsonIgnore]
    public string State => Kind switch
    {
        DifferenceKind.Present => "présent",
        DifferenceKind.Missing => Actual.Length == 0 ? "absent" : Actual,
        _ => $"{Actual} au lieu {(Expected.Length > 0 && Vowels.Contains(Expected[0], StringComparison.Ordinal) && !Expected.Contains('=', StringComparison.Ordinal) ? "d'" : "de ")}{Expected}",
    };

    /// <summary>Devant lesquelles « de » s'élide ; une valeur du registre (« nom = donnée ») garde « de ».</summary>
    private const string Vowels = "aeiouyàâéèêëîïôùûœæ";
}

public sealed record ComparedComputer
{
    public string Name { get; init; } = string.Empty;

    public string Edition { get; init; } = string.Empty;

    public string Release { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;
}

/// <summary>Un Windows installé comparé à un preset : ce que rend le script <see cref="InstalledScript"/>.</summary>
public sealed record InstalledComparison
{
    public const int CurrentFormat = 1;

    public int Format { get; init; } = CurrentFormat;

    public string Kind { get; init; } = string.Empty;

    public DateTimeOffset Written { get; init; }

    public string Preset { get; init; } = string.Empty;

    public ComparedComputer Computer { get; init; } = new();

    public IReadOnlyList<InstalledDifference> Differences { get; init; } = [];

    /// <summary>Ce qui n'a pas pu être vérifié.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Une section entière n'a pas pu être lue.</summary>
    public bool Incomplete { get; init; }

    [JsonIgnore]
    public bool IsCompliant => Differences.Count == 0 && !Incomplete;

    /// <summary>« Conforme », ou le nombre de différences.</summary>
    [JsonIgnore]
    public string Verdict => (Differences.Count, Incomplete) switch
    {
        (0, true) => "Lecture incomplète",
        (0, false) => "Conforme",
        var (count, incomplete) => $"{count.ToString(CultureInfo.InvariantCulture)} différence{(count > 1 ? "s" : string.Empty)}{(incomplete ? ", lecture incomplète" : string.Empty)}",
    };

    /// <summary>Différences par section, dans l'ordre du rapport de construction.</summary>
    public IEnumerable<IGrouping<string, InstalledDifference>> Sections() =>
        Differences.OrderBy(d => ReportSections.Order(d.Section)).GroupBy(d => ReportSections.Title(d.Section));

    /// <summary>Null si le texte n'est pas une comparaison.</summary>
    public static InstalledComparison? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var result = NtlikeJson.Deserialize<InstalledComparison>(json);
            return result is { Kind: "ntlike-installed" }
                ? result with { Differences = [.. (result.Differences ?? []).Where(d => d is not null)], Notes = [.. (result.Notes ?? []).Where(n => !string.IsNullOrWhiteSpace(n))], Computer = result.Computer ?? new() }
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string ToJson() => NtlikeJson.Serialize(this);

    public string ToHtml()
    {
        var page = new HtmlPage($"{Computer.Name} — {Preset}");
        page.Line($"<h1>{HtmlPage.Encode(Computer.Name)} : {HtmlPage.Encode(Verdict)}</h1>");
        page.Line($"<p>{HtmlPage.Encode($"{Preset} · {Computer.Edition} {Computer.Release} ({Computer.Version}) · {Written.ToLocalTime():dd/MM/yyyy HH:mm}")}</p>");
        foreach (var section in Sections())
        {
            page.Table(section.Key, ["Élément", "État"], section.Select(d => new[] { HtmlPage.Text(d.Name), HtmlPage.Text(d.State) }));
        }

        if (Notes.Count > 0)
        {
            page.Table("Non vérifié", ["Élément"], Notes.Select(n => new[] { HtmlPage.Text(n) }));
        }

        return page.ToString();
    }
}
