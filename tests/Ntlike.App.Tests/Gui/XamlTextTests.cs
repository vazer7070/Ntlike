using Ntlike.App.Tests.Infrastructure;

namespace Ntlike.App.Tests.Gui;

/// <summary>
/// « Textes : rien d'inutile » (docs/dev/gui-conventions.md) : longueur des textes écrits dans les vues, et pas de bandeau
/// d'explication. Les textes des ViewModels ne sont pas vus ici.
/// </summary>
public class XamlTextTests
{
    private static readonly Dictionary<string, int> Limits = new(StringComparer.Ordinal)
    {
        ["Text"] = 40,
        ["Header"] = 40,
        ["Content"] = 60,
        ["Placeholder.Text"] = 50,
        ["ToolTip"] = 100,
    };

    [Fact]
    public void Views_hold_labels_not_explanations()
    {
        var problems = XamlInspector.XamlFiles(RepositoryPaths.GuiProject)
            .SelectMany(Problems)
            .ToList();
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static IEnumerable<string> Problems(string file)
    {
        var name = Path.GetFileName(file);
        foreach (var element in XamlInspector.Load(file).Descendants())
        {
            foreach (var attribute in element.Attributes())
            {
                var value = attribute.Value;
                if (attribute.Name.LocalName == "Style" && value.Contains("InfoBanner", StringComparison.Ordinal))
                {
                    yield return $"{name} : bandeau d'explication (InfoBanner)";
                }
                else if (!value.StartsWith('{') && Limits.TryGetValue(attribute.Name.LocalName, out var limit) && value.Length > limit)
                {
                    yield return $"{name} : {attribute.Name.LocalName} de {value.Length} caractères (au plus {limit}) : « {value} »";
                }
            }

            var text = string.Concat(element.Nodes().OfType<System.Xml.Linq.XText>().Select(t => t.Value)).Trim();
            if (text.Length > Limits["Text"])
            {
                yield return $"{name} : texte de {text.Length} caractères (au plus {Limits["Text"]}) : « {text} »";
            }
        }
    }
}
