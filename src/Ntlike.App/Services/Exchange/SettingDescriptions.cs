using System.Text.RegularExpressions;

namespace Ntlike.App.Services.Exchange;

/// <summary>
/// Explication d'un réglage du preset, lue dans <c>docs/presets.md</c> (embarqué) : un réglage documenté est expliqué ici sans
/// rien recopier. Une ligne ambiguë n'est pas employée.
/// </summary>
public static partial class SettingDescriptions
{
    private const string Resource = "Ntlike.App.presets.md";

    private static readonly Lazy<ILookup<string, (string Section, string Text)>> Rows = new(Read);

    /// <summary>Explication en une phrase, ou null.</summary>
    /// <param name="path">Chemin dans le preset, par exemple <c>unattend.timeZone</c>.</param>
    public static string? Find(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var steps = Index().Replace(path, string.Empty).Split('.');
        for (var skip = 0; skip < steps.Length; skip++)
        {
            // Le plus précis d'abord : « deployment.fog.server », « fog.server », « server ».
            var found = Rows.Value[string.Join('.', steps[skip..])]
                .Where(r => skip == 0 || steps.Take(skip).Any(s => r.Section.Contains($"`{s}`", StringComparison.Ordinal) || r.Section.EndsWith($".{s}`", StringComparison.Ordinal)))
                .Select(r => r.Text)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (found.Count > 0)
            {
                return found.Count == 1 ? found[0] : null;
            }
        }

        return null;
    }

    private static ILookup<string, (string Section, string Text)> Read()
    {
        using var stream = typeof(SettingDescriptions).Assembly.GetManifestResourceStream(Resource) ?? throw new InvalidOperationException(Resource);
        using var reader = new StreamReader(stream);
        var rows = new List<(string Name, string Section, string Text)>();
        var section = string.Empty;
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith('#'))
            {
                section = Regex.Match(line, "^#+ (.*?)(?: : |$)").Groups[1].Value;
            }
            else if (line.StartsWith("| `", StringComparison.Ordinal) && section.Contains('`', StringComparison.Ordinal))
            {
                var cells = line.Trim('|', ' ').Split(" | ");
                rows.AddRange(Code().Matches(cells[0]).Select(m => (m.Groups[1].Value, section, Plain(cells[^1]))));
            }
        }

        return rows.ToLookup(r => r.Name, r => (r.Section, r.Text), StringComparer.Ordinal);
    }

    /// <summary>Première phrase, sans mise en forme.</summary>
    private static string Plain(string cell)
    {
        var text = Link().Replace(cell, "$1").Replace("`", string.Empty, StringComparison.Ordinal).Replace("*", string.Empty, StringComparison.Ordinal).Trim();
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        return end < 0 ? text : text[..(end + 1)];
    }

    [GeneratedRegex(@"\[\d+\]")]
    private static partial Regex Index();

    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex Code();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)")]
    private static partial Regex Link();
}
