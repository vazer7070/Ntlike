using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows.Input;
using System.Xml.Linq;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.Gui;

/// <summary>Champ d'une page et réglage du preset qu'il change.</summary>
/// <param name="Path">Chemin du réglage, sans indice : <c>unattend.localAccounts[].name</c>.</param>
/// <param name="Label">Texte lu à côté du champ.</param>
/// <param name="Unit">Unité écrite après le champ, ou null.</param>
/// <param name="Place">Fichier et ligne de la vue.</param>
/// <param name="Page">Page qui le montre.</param>
/// <param name="IsBox">Case à cocher ou choix, et non un champ de saisie.</param>
public sealed record PageLabel(string Path, string Label, string? Unit, string Place, string Page, bool IsBox = false);

/// <summary>Texte d'une valeur dans une liste déroulante.</summary>
public sealed record PageChoice(Enum Value, string Label, string Place, string Page);

/// <summary>Texte d'une valeur qui n'est pas une énumération : <c>power.hibernate</c>, « true », « Activée ».</summary>
public sealed record PageValue(string Path, string Value, string Label, string Place);

/// <summary>Champ dont le réglage n'a pas pu être trouvé.</summary>
public sealed record UnlinkedField(string Label, string Binding, string Reason, string Place, string Page);

/// <summary>
/// Relie les champs des pages aux réglages du preset, sans rien afficher : chaque vue est parcourue avec les vrais ViewModels d'un
/// preset rempli, chaque champ lié est changé, et la différence du preset dit quel réglage il porte.
/// </summary>
public sealed class PageLabelReader
{
    private static readonly Dictionary<string, string> Files = XamlInspector.XamlFiles(RepositoryPaths.GuiProject)
        .Select(f => (File: f, Class: (string?)XamlInspector.Load(f).Root!.Attribute(XamlInspector.XamlNs + "Class")))
        .Where(f => f.Class is not null)
        .ToDictionary(f => f.Class!, f => f.File, StringComparer.Ordinal);

    private static readonly Dictionary<string, XDocument> Documents = XamlInspector.XamlFiles(RepositoryPaths.GuiProject).ToDictionary(f => f, XamlInspector.Load, StringComparer.Ordinal);

    private static readonly string[] ValueAttributes = ["Text", "IsChecked", "SelectedValue", "SelectedItem", "PasswordBoxAssistant.BoundPassword"];

    private static readonly string[] Texts =
    [
        "Essai", "7", "12", "C:\\Essai\\essai.txt", "C:\\Essai", "10.9.8.7", "10.9.8.7/24", "https://essai.exemple.fr", "https://essai.exemple.fr/essai.msi", "/essai", "07:15", "Z:",
        "0644", new string('a', 64), "essai.exemple.fr", "fr-BE", "aa:bb:cc:dd:ee:ff", "SHA256:" + new string('A', 43),
    ];

    private readonly TestHost _host;
    private readonly Preset _preset;
    private readonly HashSet<(string, object)> _visited = [];
    private readonly List<(string Label, object Context, string Place)> _lists = [];
    private string _page = string.Empty;

    private PageLabelReader(TestHost host, Preset preset)
    {
        _host = host;
        _preset = preset;
    }

    public List<PageLabel> Labels { get; } = [];

    public List<UnlinkedField> Unlinked { get; } = [];

    public List<PageChoice> Choices { get; } = [];

    public List<PageValue> Values { get; } = [];

    /// <summary>Lit toutes les pages d'un système.</summary>
    public static async Task<PageLabelReader> ReadAsync(TestHost host, Preset preset)
    {
        var reader = new PageLabelReader(host, preset);
        foreach (var type in ServiceRegistration.DiscoverPageTypes().OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            host.Session.LoadPreset(reader.Copy(), null);
            var page = (PageViewModel)host.Services.GetService(type)!;
            if (!page.IsFor(preset.System))
            {
                continue;
            }

            try
            {
                await page.OnActivatedAsync();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
            {
                reader.Unlinked.Add(new UnlinkedField(string.Empty, type.Name, "Page non chargée : " + ex.Message, string.Empty, page.Title));
            }

            reader._page = page.Title;
            reader.View(ViewOf(type), page, null);
            reader.RemoveFromLists();
        }

        return reader;
    }

    /// <summary>Retire un élément de chaque tableau de la page : la liste qui raccourcit porte son titre.</summary>
    private void RemoveFromLists()
    {
        foreach (var (label, context, place) in _lists)
        {
            Change(label, null, "RemoveCommand", [() => Command(context, "RemoveCommand")!.Execute(null)], () => { }, place);
        }

        _lists.Clear();
    }

    private Preset Copy() => PresetTree.FromJson(PresetTree.ToJson(_preset));

    private static string? ViewOf(Type viewModel)
    {
        var name = viewModel.FullName!;
        var index = name.IndexOf(".ViewModels.", StringComparison.Ordinal);
        return index < 0 || !name.EndsWith("ViewModel", StringComparison.Ordinal) ? null
            : "Ntlike.Gui.Views." + (name[(index + ".ViewModels.".Length)..^"ViewModel".Length] + "View").Replace("Pages.", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>Parcourt une vue ; <paramref name="around"/> est le titre de ce qui la contient.</summary>
    private void View(string? name, object? context, string? around)
    {
        if (context is null || name is null || !Files.TryGetValue(name, out var file) || !_visited.Add((name, context)))
        {
            return;
        }

        if (context is StringListEditorViewModel list)
        {
            List(list, around, file);
            return;
        }

        Walk(Documents[file].Root!, context, file, around);
    }

    private void Walk(XElement element, object? context, string file, string? around)
    {
        var name = element.Name.LocalName;
        if (name.EndsWith(".Resources", StringComparison.Ordinal) || name is "Style" or "ControlTemplate" or "ResourceDictionary")
        {
            return;
        }

        if (element.Attribute("DataContext") is { } data && XamlInspector.TryParseBindingPath(data.Value, out var contextPath))
        {
            context = Resolve(context, contextPath);
        }

        if (context is null)
        {
            return;
        }

        if ((name is "TabItem" or "Expander" or "GroupBox" || name.EndsWith("Field", StringComparison.Ordinal)) && Value(element.Attribute("Header"), context) is { Length: > 0 } header)
        {
            around = header;
        }

        if (element.Name.NamespaceName.StartsWith("clr-namespace:Ntlike.Gui.Views", StringComparison.Ordinal))
        {
            View(element.Name.NamespaceName["clr-namespace:".Length..].Split(';')[0] + "." + name, context, around);
        }

        // Les listes d'abord : leur choix remplit le détail.
        if (element.Attribute("ItemsSource") is not null && element.Attribute("SelectedItem") is not null)
        {
            SelectFirst(element, context);
            if (Command(context, "RemoveCommand") is not null)
            {
                _lists.Add((LabelOf(element, context) is { Length: > 0 } title ? title : around ?? string.Empty, context, PlaceOf(file, element)));
            }
        }

        Field(element, context, file, around);
        if (name is "ContentControl" or "ContentPresenter" && element.Attribute("Content") is { } content && XamlInspector.TryParseBindingPath(content.Value, out var shown)
            && Resolve(context, shown) is { } child)
        {
            if (Template(element.Attribute("ContentTemplate"), file) is var (templateFile, contentTemplate))
            {
                foreach (var inner in contentTemplate.Elements())
                {
                    Walk(inner, child, templateFile, around);
                }
            }
            else
            {
                Present(child, around);
            }
        }

        if (element.Attribute("ItemsSource") is { } source && XamlInspector.TryParseBindingPath(source.Value, out var itemsPath) && Resolve(context, itemsPath) is IEnumerable items and not string)
        {
            var all = items.Cast<object?>().OfType<object>().ToList();
            foreach (var choice in all)
            {
                if (choice.GetType().GetProperty("Value")?.GetValue(choice) is Enum value && choice.GetType().GetProperty("Label")?.GetValue(choice) is string label)
                {
                    Choices.Add(new PageChoice(value, label, PlaceOf(file, element), _page));
                }
            }

            var templates = element.Elements().Where(e => e.Name.LocalName.EndsWith(".ItemTemplate", StringComparison.Ordinal) || e.Name.LocalName.EndsWith(".Columns", StringComparison.Ordinal)).ToList();
            var rows = file;
            if (Template(element.Attribute("ItemTemplate"), file) is var (itemFile, itemTemplate))
            {
                rows = itemFile;
                templates.Add(itemTemplate);
            }

            // Une ligne suffit pour un tableau ; une suite de champs se lit en entier.
            foreach (var item in name is "ItemsControl" ? all.Take(60) : all.Take(1))
            {
                if (templates.Count == 0 && name is "ItemsControl")
                {
                    Present(item, around);
                }

                foreach (var template in templates)
                {
                    foreach (var column in template.Elements())
                    {
                        Walk(column, item, rows, Value(column.Attribute("Header"), item) is { Length: > 0 } title ? title : around);
                    }
                }
            }

            foreach (var other in element.Elements().Except(templates))
            {
                Walk(other, context, file, around);
            }

            return;
        }

        foreach (var inner in element.Elements())
        {
            Walk(inner, context, file, around);
        }
    }

    /// <summary>Contenu montré par sa vue, ou par le modèle de son type dans <c>RowFields.xaml</c>.</summary>
    private void Present(object item, string? around)
    {
        if (ViewOf(item.GetType()) is { } view && Files.ContainsKey(view))
        {
            View(view, item, around);
            return;
        }

        foreach (var (file, document) in RowFiles())
        {
            for (var type = item.GetType(); type is not null; type = type.BaseType)
            {
                var template = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "DataTemplate" && ((string?)e.Attribute("DataType"))?.TrimEnd('}').Split(':')[^1] == type.Name);
                if (template is not null)
                {
                    foreach (var element in template.Elements())
                    {
                        Walk(element, item, file, around);
                    }

                    return;
                }
            }
        }
    }

    /// <summary>Dictionnaires qui donnent un modèle à un type : les lignes Linux d'abord.</summary>
    private static IEnumerable<(string File, XDocument Document)> RowFiles() =>
        Documents.Where(d => d.Value.Descendants().Any(e => e.Name.LocalName == "DataTemplate" && e.Attribute("DataType") is not null))
            .OrderByDescending(d => Path.GetFileName(d.Key) == "RowFields.xaml")
            .Select(d => (d.Key, d.Value));

    /// <summary>Modèle nommé par <c>{StaticResource X}</c>, cherché dans la vue puis dans les dictionnaires.</summary>
    private static (string File, XElement Template)? Template(XAttribute? reference, string file)
    {
        if (reference is null || !reference.Value.StartsWith("{StaticResource ", StringComparison.Ordinal))
        {
            return null;
        }

        var key = reference.Value["{StaticResource ".Length..].TrimEnd('}').Trim();
        return Documents.OrderByDescending(d => d.Key == file)
            .SelectMany(d => d.Value.Descendants().Where(e => (string?)e.Attribute(XamlInspector.XamlNs + "Key") == key), (d, e) => ((string, XElement)?)(d.Key, e))
            .FirstOrDefault();
    }

    private static void SelectFirst(XElement element, object context)
    {
        if (XamlInspector.TryParseBindingPath(element.Attribute("ItemsSource")!.Value, out var items) && XamlInspector.TryParseBindingPath(element.Attribute("SelectedItem")!.Value, out var selected)
            && Resolve(context, selected) is null && Resolve(context, items) is IEnumerable all && all.Cast<object?>().FirstOrDefault() is { } first && Owner(context, selected) is var (owner, property)
            && property.CanWrite && property.PropertyType.IsInstanceOfType(first))
        {
            Try(() => property.SetValue(owner, first));
        }
    }

    private void List(StringListEditorViewModel list, string? around, string file)
    {
        var label = list.Header ?? around ?? string.Empty;
        Change(label, null, "Items", Texts.Select(t => (Action)(() => list.AddRange([t]))), () => { }, Path.GetFileName(file));
    }

    private void Field(XElement element, object context, string file, string? around)
    {
        foreach (var attribute in element.Attributes().Where(a => ValueAttributes.Contains(a.Name.LocalName)))
        {
            if (element.Name.LocalName is "TextBlock" or "Run" or "DataGrid" or "ListBox" or "ListView" or "TreeView" || element.Name.LocalName.EndsWith("Column", StringComparison.Ordinal)
                || !XamlInspector.TryParseBindingPath(attribute.Value, out var path) || path.Length == 0 || Owner(context, path) is not var (owner, property) || property.SetMethod is not { IsPublic: true })
            {
                continue;
            }

            var label = LabelOf(element, context) is { Length: > 0 } own ? own : around ?? string.Empty;
            var before = Get(owner, property);
            Change(label, UnitOf(element), path, Candidates(element, context, property, before).Select(v => (Action)(() => Set(owner, property, v))), () => property.SetValue(owner, before), PlaceOf(file, element), attribute.Name.LocalName == "IsChecked");
            ReadValues(element, context, PlaceOf(file, element));
        }
    }

    /// <summary>Textes d'une liste déroulante dont le champ vient d'être relié : un oui ou non, un numéro, un mot du preset.</summary>
    private void ReadValues(XElement element, object context, string place)
    {
        if (element.Attribute("Text") is not null || Labels.LastOrDefault() is not { } linked || linked.Place != place || element.Attribute("ItemsSource") is not { } source
            || !XamlInspector.TryParseBindingPath(source.Value, out var path) || Resolve(context, path) is not IEnumerable items)
        {
            return;
        }

        foreach (var item in items.Cast<object?>().OfType<object>())
        {
            var type = item.GetType();
            var value = type.GetProperty("Value") is { } known ? known.GetValue(item) : type.GetProperty("Id")?.GetValue(item);
            if (value is bool or int or string && (type.GetProperty("Label") ?? type.GetProperty("Name"))?.GetValue(item) is string label)
            {
                Values.Add(new PageValue(linked.Path, value is bool flag ? (flag ? "true" : "false") : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!, label, place));
            }
        }
    }

    /// <summary>Essaie des valeurs jusqu'à ce qu'un réglage change, puis remet la première.</summary>
    private void Change(string label, string? unit, string binding, IEnumerable<Action> changes, Action restore, string place, bool isBox = false)
    {
        var before = PresetTree.ToJson(_host.Session.Preset);
        var paths = new List<string>();
        foreach (var change in changes)
        {
            Try(change);
            Differences(before, PresetTree.ToJson(_host.Session.Preset), string.Empty, paths);
            if (paths.Count > 0)
            {
                break;
            }
        }

        Try(restore);
        if (paths.Count == 1)
        {
            Labels.Add(new PageLabel(paths[0], label, unit, place, _page, isBox));
        }
        else
        {
            Unlinked.Add(new UnlinkedField(label, binding, paths.Count == 0 ? "aucun réglage" : string.Join(", ", paths), place, _page));
        }
    }

    /// <summary>Chemins qui diffèrent, élément par élément ; une liste qui change de longueur compte pour un.</summary>
    private static void Differences(JsonNode? before, JsonNode? after, string path, List<string> paths)
    {
        switch (before, after)
        {
            case (JsonObject left, JsonObject right) when !left.ContainsKey("storage") && !right.ContainsKey("storage"):
                foreach (var name in left.Select(p => p.Key).Union(right.Select(p => p.Key)))
                {
                    Differences(left[name], right[name], path.Length == 0 ? name : path + "." + name, paths);
                }

                break;
            case (JsonArray left, JsonArray right) when left.Count == right.Count && left.All(e => e is JsonObject):
                for (var i = 0; i < left.Count; i++)
                {
                    Differences(left[i], right[i], path + "[]", paths);
                }

                break;
            default:
                if (!JsonNode.DeepEquals(before, after) && !paths.Contains(path))
                {
                    paths.Add(path);
                }

                break;
        }
    }

    private static IEnumerable<object?> Candidates(XElement element, object context, PropertyInfo property, object? before)
    {
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (element.Attribute("ItemsSource") is { } source && XamlInspector.TryParseBindingPath(source.Value, out var path) && Resolve(context, path) is IEnumerable items && element.Attribute("Text") is null)
        {
            foreach (var item in items.Cast<object?>().OfType<object>())
            {
                var value = property.PropertyType.IsInstanceOfType(item) && element.Attribute("SelectedItem") is not null ? item : item.GetType().GetProperty("Value")?.GetValue(item);
                if (!Equals(value, before))
                {
                    yield return value;
                }
            }

            yield break;
        }

        if (type == typeof(bool))
        {
            yield return before is not true;
            yield return before is true;
        }
        else if (type == typeof(string))
        {
            foreach (var text in Texts.Where(t => t != (string?)before))
            {
                yield return text;
            }
        }
        else if (type == typeof(int))
        {
            yield return ((int?)before ?? 0) + 1;
        }
        else if (type.IsEnum)
        {
            foreach (var value in Enum.GetValues(type).Cast<object>().Where(v => !v.Equals(before)))
            {
                yield return value;
            }
        }
    }

    /// <summary>Texte lu à côté d'un champ : son contenu, son nom d'accessibilité, ou le texte qui le précède.</summary>
    private static string LabelOf(XElement element, object context)
    {
        if (Value(element.Attribute("Content"), context) is { Length: > 0 } content)
        {
            return content;
        }

        if (Value(element.Attributes().FirstOrDefault(a => a.Name.LocalName == "AutomationProperties.Name"), context) is { Length: > 0 } name)
        {
            return name;
        }

        return element.ElementsBeforeSelf().Reverse().Where(e => e.Name.LocalName == "TextBlock" && !IsUnit(e)).Select(e => Value(e.Attribute("Text"), context)).FirstOrDefault(t => t is { Length: > 0 }) ?? string.Empty;
    }

    private static bool IsUnit(XElement element) => (string?)element.Attribute("Style") == "{StaticResource UnitText}";

    private static string? UnitOf(XElement element) => element.Parent?.Elements().Where(IsUnit).Select(e => (string?)e.Attribute("Text")).FirstOrDefault(t => t?.StartsWith('{') == false);

    private static string PlaceOf(string file, XElement element) => $"{Path.GetFileName(file)}:{((System.Xml.IXmlLineInfo)element).LineNumber}";

    private static ICommand? Command(object context, string name) => context.GetType().GetProperty(name)?.GetValue(context) as ICommand;

    private static string? Value(XAttribute? attribute, object context) =>
        attribute is null ? null
        : !attribute.Value.StartsWith('{') ? attribute.Value
        : XamlInspector.TryParseBindingPath(attribute.Value, out var path) ? Resolve(context, path) as string
        : null;

    private static object? Resolve(object? context, string path)
    {
        if (path.Length == 0 || path == ".")
        {
            return context;
        }

        return Owner(context, path) is var (owner, property) ? Get(owner, property) : null;
    }

    private static (object Owner, PropertyInfo Property)? Owner(object? context, string path)
    {
        var names = path.Split('.');
        for (var i = 0; context is not null; i++)
        {
            var property = context.GetType().GetProperties().FirstOrDefault(p => p.Name == names[i] && p.GetIndexParameters().Length == 0);
            if (property is null || i == names.Length - 1)
            {
                return property is null ? null : (context, property);
            }

            context = Get(context, property);
        }

        return null;
    }

    /// <summary>Écrit une valeur ; un champ de saisie d'une liste n'agit qu'avec son bouton « Ajouter ».</summary>
    private static void Set(object owner, PropertyInfo property, object? value)
    {
        property.SetValue(owner, value);
        if (value is string && Command(owner, "AddCommand") is { } add && add.CanExecute(null))
        {
            add.Execute(null);
        }
    }

    private static object? Get(object owner, PropertyInfo property)
    {
        object? value = null;
        Try(() => value = property.GetValue(owner));
        return value;
    }

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is TargetInvocationException or ArgumentException or InvalidOperationException)
        {
            // Valeur refusée par le champ : la suivante est essayée.
        }
    }
}
