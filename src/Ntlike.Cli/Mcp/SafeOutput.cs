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
internal sealed class SafeOutput(bool showNames)
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify).TrimEnd('/', '\\');

    /// <summary>Dossier de l'utilisateur, que le moteur écrit aussi avec des « \ » sous Linux.</summary>
    private static readonly Regex? HomePattern = Home.Length < 3 ? null : new Regex(
        $@"(?<![\w.-])(?:{Regex.Escape(Home)}|{Regex.Escape(Home.Replace('/', '\\'))})(?![\w.-])",
        RegexOptions.CultureInvariant | (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None));

    private readonly Lock _lock = new();
    private readonly Dictionary<string, (PresetView Shown, PresetView WithNames)> _views = new(StringComparer.Ordinal);

    public bool ShowNames => showNames;

    /// <summary>Preset dont parleront les réponses suivantes.</summary>
    public PresetView Add(Preset preset)
    {
        var view = PresetView.Of(preset, showNames);
        lock (_lock)
        {
            // Une version par contenu : un secret remplacé reste masqué.
            _views[PresetSerializer.Save(preset)] = (view, showNames ? view : PresetView.Of(preset, showNames: true));
        }

        return view;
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
