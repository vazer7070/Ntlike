using Ntlike.App.Tests.Infrastructure;

namespace Ntlike.App.Tests.Gui;

/// <summary>
/// « Textes : rien d'inutile » (docs/dev/gui-conventions.md) : longueur des textes écrits dans les vues, et pas de bandeau
/// d'explication. Les textes des ViewModels ne sont pas vus ici.
/// </summary>
public class XamlTextTests
{
    /// <summary>Vues antérieures à la règle, pas encore revues. Retirer une vue de la liste dès qu'elle est revue.</summary>
    private static readonly HashSet<string> Pending = new(StringComparer.OrdinalIgnoreCase)
    {
        "AdditionsView.xaml",
        "ApplyView.xaml",
        "BootImageView.xaml",
        "CapabilityAdditionsView.xaml",
        "DriverContentsView.xaml",
        "DriverRemovalView.xaml",
        "DriversView.xaml",
        "FeaturesView.xaml",
        "HomeView.xaml",
        "OutputView.xaml",
        "PathFieldView.xaml",
        "PresetPropertiesDialog.xaml",
        "PresetTemplateDialog.xaml",
        "RegistryView.xaml",
        "ServicesView.xaml",
        "SettingsView.xaml",
        "SourceView.xaml",
        "TweaksView.xaml",
        "UpdatesView.xaml",
        "WorkspaceView.xaml",
    };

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
            .Where(f => !Pending.Contains(Path.GetFileName(f)))
            .SelectMany(Problems)
            .ToList();
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Pending_views_still_need_a_review()
    {
        var files = XamlInspector.XamlFiles(RepositoryPaths.GuiProject).ToLookup(f => Path.GetFileName(f)!, StringComparer.OrdinalIgnoreCase);
        var done = Pending.Where(name => !files[name].SelectMany(Problems).Any()).ToList();
        Assert.True(done.Count == 0, "À retirer de la liste d'attente : " + string.Join(", ", done));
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
