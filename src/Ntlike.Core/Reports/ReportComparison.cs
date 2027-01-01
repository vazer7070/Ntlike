namespace Ntlike.Core.Reports;

/// <summary>Différences entre deux rapports : ce que l'image B a de plus, de moins ou d'autre que l'image A.</summary>
public sealed record ReportComparison(BuildReport A, BuildReport B, IReadOnlyList<ReportDifference> Results, IReadOnlyList<ReportDifference> Entries, IReadOnlyList<ReportImage> Images)
{
    public bool IsSame => Results.Count == 0 && Entries.Count == 0 && Images.All(i => i.Differences.Count == 0);

    public static ReportComparison Of(BuildReport a, BuildReport b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var results = new List<ReportDifference>();
        Compare("Construction", Facts(a), Facts(b), results);
        var entries = new List<ReportDifference>();
        foreach (var section in a.Sections.Concat(b.Sections).Select(s => s.Id).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(ReportSections.Order))
        {
            Compare(ReportSections.Title(section), Lines(a, section), Lines(b, section), entries, "non demandé");
        }

        // Les images se correspondent par leur nom, sinon par leur rang : une même édition n'a pas toujours le même numéro.
        var images = b.Images.Select((image, i) => (After: image, Before: a.Images.FirstOrDefault(o => o.Name == image.Name) ?? a.Images.ElementAtOrDefault(i)))
            .Where(p => p.Before is { Content: not null } && p.After.Content is not null)
            .Select(p => ReportImages.Compare(p.After.Name, p.Before!.Content, p.After.Content))
            .ToList();
        return new ReportComparison(a, b, results, entries, images);
    }

    internal static void Compare(string kind, IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after, List<ReportDifference> found, string? absent = null)
    {
        foreach (var (name, value) in before.Where(p => !after.ContainsKey(p.Key)))
        {
            found.Add(new ReportDifference(kind, ReportStatus.Removed, name, Empty(value), absent));
        }

        foreach (var (name, value) in after)
        {
            if (!before.TryGetValue(name, out var old))
            {
                found.Add(new ReportDifference(kind, ReportStatus.Added, name, absent, Empty(value)));
            }
            else if (!string.Equals(old, value, StringComparison.Ordinal))
            {
                found.Add(new ReportDifference(kind, ReportStatus.Changed, name, Empty(old), Empty(value)));
            }
        }

        static string? Empty(string value) => value.Length == 0 ? null : value;
    }

    private static Dictionary<string, string> Facts(BuildReport report)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Preset"] = report.Preset,
            ["Résultat"] = ReportText.State(report.State),
            ["Source"] = report.Source is { } source ? source.Name + (source.Sha256 is { } hash ? $" ({hash[..12]}…)" : string.Empty) : string.Empty,
            ["Éditions"] = string.Join(", ", report.Editions),
            ["NTLike"] = Utilities.NtlikeVersion.Display(report.Version),
        };
        foreach (var output in report.Outputs)
        {
            facts[output.Label ?? output.Name] = $"{output.Name}, {Utilities.FrenchFormat.Size(output.Bytes)}";
        }

        return facts;
    }

    private static Dictionary<string, string> Lines(BuildReport report, string section) => report.Sections
        .Where(s => s.Id.Equals(section, StringComparison.OrdinalIgnoreCase))
        .SelectMany(s => s.Entries)
        .GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => string.Join(", ", g.Select(e => ReportText.Status(e.Status) + (e.Detail is null ? string.Empty : " : " + e.Detail)).Distinct()), StringComparer.OrdinalIgnoreCase);
}

/// <summary>Comparaison de deux inventaires.</summary>
public static class ReportImages
{
    private static readonly (string Kind, Func<ImageSnapshot, SortedDictionary<string, string>> Items)[] Parts =
    [
        ("Applications", s => s.Apps),
        ("Applications système", s => s.SystemApps),
        ("Capacités", s => s.Capabilities),
        ("Fonctionnalités", s => s.Features),
        ("Paquets", s => s.Packages),
        ("Pilotes", s => s.Drivers),
        ("Services", s => s.Services),
        ("Tâches planifiées", s => s.Tasks),
    ];

    /// <summary>Ce qui a changé d'un inventaire à l'autre ; sans l'un des deux, aucune différence.</summary>
    public static ReportImage Compare(string image, ImageSnapshot? before, ImageSnapshot? after)
    {
        var found = new List<ReportDifference>();
        if (before is not null && after is not null)
        {
            foreach (var (kind, items) in Parts)
            {
                ReportComparison.Compare(kind, items(before), items(after), found);
            }
        }

        return new ReportImage(image) { BytesBefore = before?.Bytes, BytesAfter = after?.Bytes, Differences = found, Content = after };
    }
}
