using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels;

namespace Ntlike.App.Tests.Gui;

/// <summary>
/// Garde-fous sur les vues WPF : la compilation XAML vérifie les types et propriétés, mais pas les clés de ressources
/// ni les chemins de liaison, qui échoueraient silencieusement (ou à l'exécution) sous Windows.
/// </summary>
public partial class XamlStaticTests
{
    private const string ViewModelNamespace = "Ntlike.App.ViewModels.";

    private static string Gui => RepositoryPaths.GuiProject;

    private static IReadOnlyList<string> Files => XamlInspector.XamlFiles(Gui).ToList();

    [Fact]
    public void GuiProjectContainsXaml() => Assert.NotEmpty(Files);

    [Fact]
    public void XamlFilesAreWellFormed()
    {
        foreach (var file in Files)
        {
            var exception = Record.Exception(() => XamlInspector.Load(file));
            Assert.True(exception is null, $"{file} : {exception?.Message}");
        }
    }

    [Fact]
    public void EveryXClassHasCodeBehind()
    {
        var missing = Files
            .Where(f => XamlInspector.Load(f).Root?.Attribute(XamlInspector.XamlNs + "Class") is not null)
            .Where(f => !File.Exists(XamlInspector.CodeBehindPath(f)))
            .ToList();
        Assert.True(missing.Count == 0, "Code-behind manquant : " + string.Join(", ", missing));
    }

    [Fact]
    public void ResourceKeysExist()
    {
        var globalFiles = Files.Where(f => IsGlobalResourceFile(f)).ToList();
        var globalKeys = globalFiles.SelectMany(f => XamlInspector.DefinedKeys(XamlInspector.Load(f))).ToHashSet(StringComparer.Ordinal);

        var missing = new List<string>();
        foreach (var file in Files)
        {
            var document = XamlInspector.Load(file);
            var keys = new HashSet<string>(globalKeys, StringComparer.Ordinal);
            keys.UnionWith(XamlInspector.DefinedKeys(document));
            keys.UnionWith(XamlInspector.AllMergedFiles(file).SelectMany(f => XamlInspector.DefinedKeys(XamlInspector.Load(f))));
            missing.AddRange(XamlInspector.ResourceReferences(file, document)
                .Where(r => !keys.Contains(r.Key))
                .Select(r => $"{r.Use} → clé « {r.Key} » introuvable"));
        }

        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void RootBindingsResolveOnViewModels()
    {
        var problems = new List<string>();
        foreach (var file in Files)
        {
            var viewModel = ViewModelForView(file, out var isView);
            if (!isView)
            {
                continue;
            }

            if (viewModel is null)
            {
                problems.Add($"{Relative(file)} : aucun ViewModel correspondant (convention XxxView → XxxViewModel)");
                continue;
            }

            var document = XamlInspector.Load(file);
            foreach (var (use, path) in XamlInspector.RootBindings(file, document))
            {
                var segment = XamlInspector.FindMissingSegment(viewModel, path);
                if (segment is not null)
                {
                    problems.Add($"{use} → « {segment} » introuvable sur {viewModel.Name} (chemin {path})");
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void EveryPageHasAView()
    {
        var missing = ServiceRegistration.DiscoverPageTypes()
            .Select(t => (Type: t, File: ViewFileFor(t)))
            .Where(x => x.File is null || !File.Exists(x.File))
            .Select(x => $"{x.Type.FullName} → {x.File ?? "?"}")
            .ToList();
        Assert.True(missing.Count == 0, "Vues manquantes :" + Environment.NewLine + string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void EveryComboBoxLetsTheWheelScrollThePage()
    {
        var styles = Files.SelectMany(f => XamlInspector.Load(f).Descendants()
            .Where(e => e.Name.LocalName == "Style" && (string?)e.Attribute("TargetType") is "ComboBox" or "{x:Type ComboBox}")
            .Select(e => (File: Relative(f), Style: e))).ToList();
        var theme = Assert.Single(styles, s => s.File.StartsWith("Themes", StringComparison.Ordinal) && s.Style.Attribute(XamlInspector.XamlNs + "Key") is null);
        Assert.Contains(theme.Style.Elements(), e => (string?)e.Attribute("Property") == "infra:ComboBoxWheel.PassThrough" && (string?)e.Attribute("Value") == "True");

        // Un style qui ne reprend pas celui du thème perdrait la protection.
        Assert.All(styles.Where(s => s.Style != theme.Style), s => Assert.True(s.Style.Attribute("BasedOn") is not null, $"{s.File} : style de liste déroulante sans BasedOn"));
    }

    /// <summary>
    /// Les liaisons des lignes d'une grille forment un groupe : sans <c>UpdateSourceTrigger</c>, WPF n'écrit qu'à la fin d'une édition
    /// de la ligne, qui ne vient jamais dans une grille en lecture seule. La case se coche et la page n'en sait rien.
    /// </summary>
    [Fact]
    public void EveryChoiceOfAGridRowIsWrittenAtOnce()
    {
        var documents = Files.Select(f => (File: f, Document: XamlInspector.Load(f))).ToList();
        var templates = documents.SelectMany(d => d.Document.Descendants().Where(IsGridPart))
            .SelectMany(e => e.DescendantsAndSelf().Attributes())
            .Select(a => ResourceReference().Match(a.Value))
            .Where(m => m.Success)
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
        var choices = documents.SelectMany(d => d.Document.Descendants()
                .Where(e => e.AncestorsAndSelf().Any(a => IsGridPart(a) || (a.Name.LocalName is "DataTemplate" or "Style" && a.Attribute(XamlInspector.XamlNs + "Key") is { } key && templates.Contains(key.Value))))
                .SelectMany(e => e.Attributes().Where(a => IsChoice(e.Name.LocalName, a.Name.LocalName) && a.Value.StartsWith("{Binding", StringComparison.Ordinal)))
                .Where(a => !a.Value.Contains("OneWay", StringComparison.Ordinal) && !a.Value.Contains("RelativeSource", StringComparison.Ordinal) && !a.Value.Contains("ElementName", StringComparison.Ordinal))
                .Select(a => (Use: $"{Relative(d.File)}:{((IXmlLineInfo)a).LineNumber} {a.Name.LocalName}=\"{a.Value}\"", a.Value)))
            .ToList();

        Assert.True(choices.Count > 40, $"{choices.Count} choix seulement.");
        var waiting = choices.Where(c => !c.Value.Contains("UpdateSourceTrigger=", StringComparison.Ordinal)).Select(c => c.Use).ToList();
        Assert.True(waiting.Count == 0, string.Join(Environment.NewLine, waiting));

        static bool IsGridPart(XElement element) => element.Name.LocalName is "DataGrid" or "DataGridTemplateColumn";
        static bool IsChoice(string control, string property) => (control, property) is
            ("CheckBox" or "RadioButton" or "ToggleButton", "IsChecked") or ("ComboBox" or "ListBox", "SelectedItem" or "SelectedValue" or "SelectedIndex") or ("ComboBox" or "TextBox", "Text");
    }

    [Fact]
    public void BindingPathParser()
    {
        Assert.True(XamlInspector.TryParseBindingPath("{Binding Session.Preset.Name}", out var p1));
        Assert.Equal("Session.Preset.Name", p1);
        Assert.True(XamlInspector.TryParseBindingPath("{Binding Path=Busy.Progress, Mode=OneWay, TargetNullValue=0}", out var p2));
        Assert.Equal("Busy.Progress", p2);
        Assert.True(XamlInspector.TryParseBindingPath("{Binding Level, Converter={StaticResource SeverityToBrush}}", out var p3));
        Assert.Equal("Level", p3);
        Assert.True(XamlInspector.TryParseBindingPath("{Binding}", out var p4));
        Assert.Equal(string.Empty, p4);
        Assert.False(XamlInspector.TryParseBindingPath("{Binding DataContext.X, RelativeSource={RelativeSource AncestorType=Window}}", out _));
        Assert.False(XamlInspector.TryParseBindingPath("{StaticResource Foo}", out _));
        Assert.Null(XamlInspector.FindMissingSegment(typeof(MainViewModel), "Session.Mounted.MountDirectory"));
        Assert.Equal("Nope", XamlInspector.FindMissingSegment(typeof(MainViewModel), "Session.Nope"));
    }

    [GeneratedRegex(@"^\{(?:Static|Dynamic)Resource (\w+)\}$")]
    private static partial Regex ResourceReference();

    private static bool IsGlobalResourceFile(string file)
    {
        var relative = Relative(file).Replace('\\', '/');
        return relative == "App.xaml" || relative.StartsWith("Themes/", StringComparison.Ordinal);
    }

    private static string Relative(string file) => Path.GetRelativePath(Gui, file);

    /// <summary>Vue → ViewModel : MainWindow → MainViewModel ; Views/[Sous/]XxxView.xaml → ViewModels.[Pages|Sous].XxxViewModel.</summary>
    private static Type? ViewModelForView(string file, out bool isView)
    {
        var relative = Relative(file).Replace('\\', '/');
        if (relative == "MainWindow.xaml")
        {
            isView = true;
            return typeof(MainViewModel);
        }

        isView = relative.StartsWith("Views/", StringComparison.Ordinal) && relative.EndsWith("View.xaml", StringComparison.Ordinal);
        if (!isView)
        {
            return null;
        }

        var stem = relative["Views/".Length..^"View.xaml".Length].Replace('/', '.');
        var assembly = typeof(MainViewModel).Assembly;
        return assembly.GetType(ViewModelNamespace + "Pages." + stem + "ViewModel")
               ?? assembly.GetType(ViewModelNamespace + stem + "ViewModel");
    }

    /// <summary>Même convention que <c>Ntlike.Gui.Infrastructure.ViewLocator</c>.</summary>
    private static string? ViewFileFor(Type viewModelType)
    {
        var fullName = viewModelType.FullName;
        if (fullName is null || !fullName.StartsWith(ViewModelNamespace, StringComparison.Ordinal) ||
            !fullName.EndsWith("ViewModel", StringComparison.Ordinal))
        {
            return null;
        }

        var relative = fullName[ViewModelNamespace.Length..^"ViewModel".Length];
        if (relative.StartsWith("Pages.", StringComparison.Ordinal))
        {
            relative = relative["Pages.".Length..];
        }

        return Path.Combine([Gui, "Views", .. relative.Split('.')]) + "View.xaml";
    }
}
