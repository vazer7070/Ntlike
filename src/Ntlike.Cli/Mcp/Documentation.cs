using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Ntlike.Cli.Mcp;

/// <summary>
/// Documentation de NTLike, contenue dans le programme et lue titre par titre. Ce qui dit comment donner des droits à un assistant
/// s'adresse à la personne : il n'y figure pas.
/// </summary>
internal static partial class Documentation
{
    private const string Prefix = "Ntlike.Cli.Docs.";

    /// <summary><c>presets</c>, <c>cli</c>, <c>fog</c>…</summary>
    public static IReadOnlyList<string> Names { get; } = Assembly.GetExecutingAssembly().GetManifestResourceNames()
        .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)).Select(n => n[Prefix.Length..^".md".Length]).Order(StringComparer.Ordinal).ToList();

    private static readonly Lazy<IReadOnlyList<Section>> Loaded = new(() => Names.SelectMany(Read).ToList());

    /// <summary>Titres d'un document, ou des passages qui contiennent tous ces mots.</summary>
    public static JsonArray List(string? document, string? search)
    {
        var words = TextSearch.Normalize(search).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new JsonArray([.. Loaded.Value
            .Where(s => (document is null || s.Document == document) && Array.TrueForAll(words, w => s.Searched.Contains(w, StringComparison.Ordinal)))
            .Select(s => new JsonObject { ["document"] = s.Document, ["section"] = s.Title, ["length"] = s.Text.Length })]);
    }

    /// <exception cref="CliException">Section inconnue.</exception>
    public static string Text(string document, string section) =>
        Loaded.Value.FirstOrDefault(s => s.Document == document && string.Equals(s.Title, section, StringComparison.OrdinalIgnoreCase))?.Text
        ?? throw new CliException(ExitCodes.InvalidArguments, $"Pas de section « {section} » dans « {document} ».");

    private static IEnumerable<Section> Read(string document)
    {
        using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(Prefix + document + ".md")!, Encoding.UTF8);
        var (title, text, isCode) = (document, new StringBuilder(), false);
        while (reader.ReadLine() is { } line)
        {
            if (Rights().IsMatch(line) && !line.StartsWith('#'))
            {
                continue;
            }

            isCode ^= line.StartsWith("```", StringComparison.Ordinal);
            if (!isCode && line.StartsWith('#'))
            {
                if (text.ToString().Trim().Length > 0 && !IsAboutRights(title))
                {
                    yield return new Section(document, title, text.ToString().Trim());
                }

                (title, text) = (line.TrimStart('#', ' ').Replace("`", string.Empty, StringComparison.Ordinal), new StringBuilder());
            }

            text.Append(line).Append('\n');
        }

        if (!IsAboutRights(title))
        {
            yield return new Section(document, title, text.ToString().Trim());
        }
    }

    private static bool IsAboutRights(string title) => title == "Assistants" || Rights().IsMatch(title);

    [GeneratedRegex(@"ntlike[ -]mcp|--allow-changes|--show-names|#assistants", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Rights();

    private sealed record Section(string Document, string Title, string Text)
    {
        /// <summary>Texte sans casse ni accents.</summary>
        public string Searched => field ??= TextSearch.Normalize(Text);
    }
}
