using System.Text;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Import;

namespace Ntlike.App.Tests.Gui;

/// <summary>
/// Un nom de <see cref="PresetNames"/> est le texte de la page : les libellés sont lus dans les vues et reliés au réglage que leur champ
/// change. <c>PageNameTests.txt</c> liste les noms qui en diffèrent, avec le texte de la page, et les réglages qu'aucun libellé ne nomme.
/// </summary>
public sealed partial class PageNameTests
{
    private static readonly string ListFile = Path.Combine(RepositoryPaths.Root, "tests", "Ntlike.App.Tests", "Gui", "PageNameTests.txt");

    [Fact]
    public async Task Names_AreThoseOfThePages()
    {
        var (labels, choices) = (new List<PageLabel>(), new List<PageChoice>());
        foreach (var system in Enum.GetValues<PresetSystem>())
        {
            using var host = new TestHost();
            var preset = PresetFiller.Full();
            preset.System = system;
            var reader = await PageLabelReader.ReadAsync(host, preset);
            labels.AddRange(reader.Labels);
            choices.AddRange(reader.Choices);
        }

        var shown = labels.Where(l => IsLabel(l) && PresetNames.All.Entries.ContainsKey(l.Path)).ToLookup(l => l.Path, l => l.Label, StringComparer.Ordinal);
        Assert.True(shown.Count > 1000, $"{shown.Count} réglages reliés à leur page");
        var found = new StringBuilder("[nom différent du libellé]\n");
        var unnamed = new List<string>();
        foreach (var entry in PresetNames.All.Entries.Values.OrderBy(e => e.Order))
        {
            var texts = shown[entry.Path].Distinct(StringComparer.Ordinal).ToList();
            var names = new[] { entry.Text, entry.One }.OfType<string>().SelectMany(n => new[] { n, n.Split(" : ")[^1] }).Select(Plain).ToHashSet(StringComparer.Ordinal);
            if (texts.Any(t => names.Contains(Plain(t))))
            {
                continue;
            }

            // Une liste et une suite de cases montrent leurs éléments : le texte lu est le leur.
            if (texts.Count == 0 || entry.One is not null || IsFlags(entry.Path))
            {
                unnamed.Add(entry.Path);
            }
            else
            {
                found.Append(entry.Path).Append(" = ").AppendJoin(" | ", texts).Append('\n');
            }
        }

        found.Append("[sans libellé à relier]\n").AppendJoin('\n', unnamed).Append('\n');
        var expected = File.ReadAllText(ListFile).ReplaceLineEndings("\n");
        var changed = found.ToString().Split('\n').Except(expected.Split('\n')).Select(l => "+ " + l).Concat(expected.Split('\n').Except(found.ToString().Split('\n')).Select(l => "- " + l)).ToList();
        Assert.True(changed.Count == 0, "Un libellé a changé : corriger PresetNames.txt, ou PageNameTests.txt si la différence est voulue.\n" + string.Join('\n', changed));

        // Une valeur garde le texte qu'au moins une page lui donne.
        var values = choices.Select(c => (Key: $"{c.Value.GetType().Name}.{c.Value}", c.Label)).Where(c => PresetNames.All.Values.ContainsKey(c.Key)).ToLookup(c => c.Key, c => c.Label, StringComparer.Ordinal);
        Assert.True(values.Count > 200, $"{values.Count} valeurs vues");
        Assert.All(values, v => Assert.Contains(PresetNames.All.Values[v.Key], v));
    }

    /// <summary>Le texte lu n'est ni une valeur, ni une unité, ni un détail d'un champ secret.</summary>
    private static bool IsLabel(PageLabel label) => label.Label.Length > 0 && label.Label != label.Unit && !Noise().IsMatch(label.Label);

    private static bool IsFlags(string path) => PresetContract.ResolveType(path.Replace("[]", "[0]", StringComparison.Ordinal)) is { IsEnum: true } type && type.IsDefined(typeof(FlagsAttribute), false);

    /// <summary>Sans majuscules, ni unité, ni précision entre parenthèses.</summary>
    private static string Plain(string text) => Detail().Replace(text, string.Empty).ToLowerInvariant();

    [GeneratedRegex(@"valeur 0 de |^(Essai|Conservation|Nom de la variable|Variable d'environnement|s|min|Mo|Go)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Noise();

    [GeneratedRegex(@"(,? en (Mo|Go|secondes)| \([^)]*\))$", RegexOptions.CultureInvariant)]
    private static partial Regex Detail();
}
