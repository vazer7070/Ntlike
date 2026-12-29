using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ntlike.Core.Execution;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;

namespace Ntlike.Cli.Mcp;

/// <summary>
/// Seule sortie vers un assistant : résultat, erreur, question et document y passent. Un secret d'un preset vu pendant la session y est
/// masqué partout, même dans la réponse d'un autre outil.
/// </summary>
/// <param name="showNames">La personne montre aussi les noms.</param>
/// <param name="environment">Variable d'environnement, pour masquer aussi la valeur que le preset y prend.</param>
internal sealed class SafeOutput(bool showNames, Func<string, string?> environment)
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify).TrimEnd('/', '\\');

    /// <summary>Dossier de l'utilisateur, que le moteur écrit aussi avec des « \ » sous Linux.</summary>
    private static readonly Regex? HomePattern = Home.Length < 3 ? null : new Regex(
        $@"(?<![\w.-])(?:{Regex.Escape(Home)}|{Regex.Escape(Home.Replace('/', '\\'))})(?![\w.-])",
        RegexOptions.CultureInvariant | (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None));

    /// <summary>Au-delà, une valeur d'une question n'est montrée que par son début et sa fin.</summary>
    private const int ShownCharacters = 200, ShownLines = 12;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, (PresetView Shown, PresetView WithNames)> _views = new(StringComparer.Ordinal);

    public bool ShowNames => showNames;

    /// <summary>Preset dont parleront les réponses suivantes.</summary>
    public PresetView Add(Preset preset)
    {
        // Une version par contenu : un secret remplacé reste masqué.
        var content = PresetSerializer.Save(preset);
        lock (_lock)
        {
            if (!_views.TryGetValue(content, out var views))
            {
                var view = PresetView.Of(preset, showNames, environment);
                _views[content] = views = (view, showNames ? view : PresetView.Of(preset, showNames: true, environment));
            }

            return views.Shown;
        }
    }

    public string Clean(string? text)
    {
        var clean = SecretMasker.Default.Apply(text);
        foreach (var view in Views())
        {
            clean = view.Shown.Clean(clean);
        }

        return showNames || HomePattern is null ? clean : HomePattern.Replace(clean, "~");
    }

    /// <summary>Question à la personne : elle doit reconnaître son serveur et ses fichiers ; les secrets restent masqués.</summary>
    /// <remarks>Une valeur choisie par l'assistant ne peut pas y ajouter une ligne ni en changer le sens de lecture.</remarks>
    public string CleanQuestion(string text)
    {
        var clean = SecretMasker.Default.Apply(text);
        foreach (var view in Views())
        {
            clean = view.WithNames.Clean(clean);
        }

        return string.Concat(clean.Select(c => c != '\n' && (char.IsControl(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator) ? '?' : c));
    }

    /// <summary>
    /// Valeur montrée dans une question : sans secret, sur une ligne (« ⏎ » pour chaque retour), et le milieu d'un long texte compté mais omis.
    /// </summary>
    public string Show(string value)
    {
        // Masquer d'abord : un secret coupé ne serait plus reconnu.
        var lines = CleanQuestion(PresetView.HideTypedSecrets(value).ReplaceLineEndings("\n")).Trim('\n').Split('\n').Select(l => Shorten(l.TrimEnd())).ToList();
        if (lines.Count > ShownLines)
        {
            lines = [.. lines.Take(ShownLines - 4), $"… ({lines.Count - ShownLines + 1} lignes non montrées) …", .. lines.TakeLast(3)];
        }

        return string.Join(" ⏎ ", lines);
    }

    private static string Shorten(string line) => line.Length <= ShownCharacters ? line : $"{line[..(ShownCharacters - 60)]}… ({line.Length - ShownCharacters + 20} caractères non montrés) …{line[^40..]}";

    public JsonNode? Clean(JsonNode? node) => PresetView.CleanAll(node, Clean);

    /// <summary>« ~ » que <see cref="Clean(string?)"/> a écrit, dans un chemin que l'assistant renvoie.</summary>
    public static string Expand(string path) => path == "~" ? Home : path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal) ? Home + path[1..] : path;

    private (PresetView Shown, PresetView WithNames)[] Views()
    {
        lock (_lock)
        {
            return [.. _views.Values];
        }
    }
}
