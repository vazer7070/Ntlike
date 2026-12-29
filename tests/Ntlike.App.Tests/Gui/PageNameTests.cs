using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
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
        var (labels, choices, others) = (new List<PageLabel>(), new List<PageChoice>(), new List<PageValue>());
        foreach (var system in Enum.GetValues<PresetSystem>())
        {
            using var host = new TestHost();
            var preset = PresetFiller.Full();
            preset.System = system;
            var reader = await PageLabelReader.ReadAsync(host, preset);
            labels.AddRange(reader.Labels);
            choices.AddRange(reader.Choices);
            others.AddRange(reader.Values);
        }

        var shown = labels.Where(l => IsLabel(l) && PresetNames.All.Entries.ContainsKey(l.Path)).ToLookup(l => l.Path, StringComparer.Ordinal);
        Assert.True(shown.Count > 1000, $"{shown.Count} réglages reliés à leur page");
        var found = new StringBuilder("[nom différent du libellé]\n");
        var (unnamed, boxes) = (new List<string>(), new List<string>());
        foreach (var entry in PresetNames.All.Entries.Values.OrderBy(e => e.Order))
        {
            // Une case qui vide un champ de saisie n'en donne pas le nom : « Retirer la clé », à côté de « Valeur ».
            var fields = shown[entry.Path].Any(l => !l.IsBox) ? shown[entry.Path].Where(l => !l.IsBox) : shown[entry.Path];
            var texts = fields.Select(l => l.Label).Distinct(StringComparer.Ordinal).ToList();
            var names = new[] { entry.Text, entry.One }.OfType<string>().SelectMany(n => new[] { n, n.Split(" : ")[^1] }).Select(Plain).ToHashSet(StringComparer.Ordinal);
            if (texts.Any(t => names.Contains(Plain(t))))
            {
                continue;
            }

            // Une liste et une suite de cases montrent leurs éléments : le texte lu est le leur.
            if (texts.Count == 0 || entry.One is not null || IsFlags(entry.Path))
            {
                unnamed.Add(entry.Path);

                // Une suite de cases : chacune porte le texte d'une valeur.
                if (EnumOf(entry.Path) is { } type)
                {
                    var known = PresetNames.All.Values.Where(v => v.Key.StartsWith(type.Name + ".", StringComparison.Ordinal) || v.Key.StartsWith(entry.Path + "=", StringComparison.Ordinal)).Select(v => v.Value).ToHashSet(StringComparer.Ordinal);
                    boxes.AddRange(texts.Where(t => !known.Contains(t)).Select(t => $"{entry.Path} : {t}"));
                }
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

        Assert.True(boxes.Count == 0, "Cases sans leur texte dans PresetNames.txt :\n" + string.Join('\n', boxes));

        // Une valeur garde le texte qu'au moins une page lui donne.
        var values = choices.Select(c => (Key: $"{c.Value.GetType().Name}.{c.Value}", c.Label)).Where(c => PresetNames.All.Values.ContainsKey(c.Key)).ToLookup(c => c.Key, c => c.Label, StringComparer.Ordinal);
        Assert.True(values.Count > 200, $"{values.Count} valeurs vues");
        Assert.All(values, v => Assert.Contains(PresetNames.All.Values[v.Key], v));

        // Oui ou non, numéro ou mot dont la page montre un autre texte.
        // La clé générique proposée dans une liste reste masquée, comme toute clé de produit ; « Dans LVM » a ses propres mots pour un oui, un non ou rien.
        var wrong = others.Where(o => o.Value.Length > 0 && !o.Path.EndsWith("ProductKey", StringComparison.Ordinal) && !o.Path.EndsWith("lvm", StringComparison.Ordinal) && !o.Value.StartsWith("valeur ", StringComparison.Ordinal) && TextOf(o.Path, o.Value) != o.Label)
            .Select(o => $"{o.Path}={o.Value} = {o.Label}").Distinct(StringComparer.Ordinal).ToList();
        Assert.True(wrong.Count == 0, "Valeurs que la page écrit autrement :\n" + string.Join('\n', wrong));
        Assert.True(others.Count > 50, $"{others.Count} valeurs hors énumérations");
    }

    /// <summary>Les listes de la page « FOG » ne donnent que leur texte : chaque numéro y est lu.</summary>
    [Fact]
    public void FogNumbers_AreThoseOfThePage()
    {
        using var host = new TestHost();
        var fog = host.Session.Preset.Deployment.Fog;
        var page = host.Get<FogViewModel>().Image;
        foreach (var (name, set, read) in new (string, Action<int>, Func<string>)[]
        {
            ("osId", v => fog.OsId = v, () => page.System.Text),
            ("imageTypeId", v => fog.ImageTypeId = v, () => page.Type.Text),
            ("partitionTypeId", v => fog.PartitionTypeId = v, () => page.Partitions.Text),
        })
        {
            for (var id = 1; id <= 60; id++)
            {
                set(id);
                Assert.Equal(read(), TextOf("deployment.fog." + name, id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }
    }

    /// <summary>Valeur telle que les fenêtres d'échange l'écrivent.</summary>
    private static string? TextOf(string path, string value)
    {
        var type = PresetContract.PresetTypeInfo;
        JsonPropertyInfo? property = null;
        foreach (var name in path.Split('.', '[', ']').Where(n => n.Length > 0))
        {
            property = PresetContract.FindProperty(type, name)!;
            var info = PresetContract.TypeInfo(property.PropertyType);
            type = info.ElementType is { } element ? PresetContract.TypeInfo(element) : info;
        }

        JsonNode node = value is "true" or "false" ? value == "true" : (Nullable.GetUnderlyingType(property!.PropertyType) ?? property.PropertyType) == typeof(int) ? int.Parse(value, System.Globalization.CultureInfo.InvariantCulture) : value;
        return PresetNamesText.Value(path, property!, node);
    }

    /// <summary>Le texte lu n'est ni une valeur, ni une unité, ni un détail d'un champ secret, ni la langue d'une ligne.</summary>
    private static bool IsLabel(PageLabel label) => label.Label.Length > 0 && label.Label != label.Unit && label.Path != "languages.default" && !Noise().IsMatch(label.Label);

    private static bool IsFlags(string path) => EnumOf(path) is { } type && type.IsDefined(typeof(FlagsAttribute), false);

    /// <summary>Énumération d'un réglage, ou des éléments d'une liste.</summary>
    private static Type? EnumOf(string path)
    {
        var type = PresetContract.ResolveType(path.Replace("[]", "[0]", StringComparison.Ordinal))!;
        type = Nullable.GetUnderlyingType(type) ?? PresetContract.TypeInfo(type).ElementType ?? type;
        return type.IsEnum ? type : null;
    }

    /// <summary>Sans majuscules, ni unité, ni précision entre parenthèses.</summary>
    private static string Plain(string text) => Detail().Replace(text, string.Empty).ToLowerInvariant();

    [GeneratedRegex(@"valeur 0 de |^(Essai|Conservation|Nom de la variable|Variable d'environnement|s|min|Mo|Go)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Noise();

    [GeneratedRegex(@"(,? en (Mo|Go|secondes)| \([^)]*\))$", RegexOptions.CultureInvariant)]
    private static partial Regex Detail();
}
