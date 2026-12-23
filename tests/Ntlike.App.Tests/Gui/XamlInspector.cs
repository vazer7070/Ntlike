using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Ntlike.App.Tests.Gui;

/// <summary>Utilisation d'une ressource ou d'une liaison relevée dans un fichier XAML.</summary>
public sealed record XamlUse(string File, int Line, string Element, string Attribute, string Value)
{
    public override string ToString() => $"{Path.GetFileName(File)}:{Line} <{Element} {Attribute}=\"{Value}\">";
}

/// <summary>
/// Analyse statique des fichiers XAML de Ntlike.Gui (le projet WPF ne s'exécute pas sous Linux) :
/// clés de ressources et chemins de liaison vérifiés par réflexion sur les ViewModels.
/// </summary>
public static partial class XamlInspector
{
    public static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>Éléments dont le contenu n'est pas évalué dans le DataContext de la vue.</summary>
    private static readonly HashSet<string> TemplateElements = new(StringComparer.Ordinal)
    {
        "DataTemplate", "ControlTemplate", "ItemsPanelTemplate", "HierarchicalDataTemplate", "Style", "ResourceDictionary", "GroupStyle",
        "ContextMenu", "ToolTip",
    };

    public static IEnumerable<string> XamlFiles(string projectDirectory) =>
        Directory.EnumerateFiles(projectDirectory, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .OrderBy(f => f, StringComparer.Ordinal);

    public static XDocument Load(string file) => XDocument.Load(file, LoadOptions.SetLineInfo);

    public static IEnumerable<string> DefinedKeys(XDocument document) =>
        document.Descendants()
            .Select(e => (string?)e.Attribute(XamlNs + "Key"))
            .OfType<string>();

    /// <summary>Dictionnaires fusionnés dans un fichier, et ceux que ces dictionnaires fusionnent à leur tour.</summary>
    public static IReadOnlyCollection<string> AllMergedFiles(string file)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var next = new Stack<string>([file]);
        while (next.TryPop(out var current))
        {
            foreach (var merged in MergedFiles(current, Load(current)).Where(found.Add))
            {
                next.Push(merged);
            }
        }

        return found;
    }

    /// <summary>Dictionnaires de ressources du projet fusionnés dans un fichier (<c>&lt;ResourceDictionary Source="Autre.xaml" /&gt;</c>).</summary>
    public static IEnumerable<string> MergedFiles(string file, XDocument document) =>
        document.Descendants()
            .Where(e => e.Name.LocalName == "ResourceDictionary")
            .Select(e => (string?)e.Attribute("Source"))
            .OfType<string>()
            .Where(s => !s.StartsWith('/') && !s.Contains(':', StringComparison.Ordinal))
            .Select(s => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, s.Replace('/', Path.DirectorySeparatorChar))))
            .Where(File.Exists);

    /// <summary>Références <c>{StaticResource X}</c> / <c>{DynamicResource X}</c> (clés simples uniquement).</summary>
    public static IEnumerable<(XamlUse Use, string Key)> ResourceReferences(string file, XDocument document)
    {
        foreach (var element in document.Descendants())
        {
            foreach (var attribute in element.Attributes())
            {
                foreach (Match match in ResourceReferenceRegex().Matches(attribute.Value))
                {
                    var key = match.Groups["key"].Value;
                    if (key.StartsWith('{'))
                    {
                        continue;
                    }

                    yield return (Use(file, element, attribute), key);
                }
            }
        }
    }

    /// <summary>
    /// Liaisons évaluées dans le DataContext racine de la vue : hors modèles, styles, ressources et colonnes de grille,
    /// et hors liaisons à RelativeSource/ElementName/Source.
    /// </summary>
    public static IEnumerable<(XamlUse Use, string Path)> RootBindings(string file, XDocument document)
    {
        var results = new List<(XamlUse, string)>();
        if (document.Root is { } root)
        {
            Walk(root);
        }

        return results;

        void Walk(XElement element)
        {
            var name = element.Name.LocalName;
            if (TemplateElements.Contains(name) || name.EndsWith(".Resources", StringComparison.Ordinal) || IsGridColumn(name))
            {
                return;
            }

            var dataContext = element.Attribute("DataContext");
            if (dataContext is not null)
            {
                AddBinding(element, dataContext);
                return;
            }

            foreach (var attribute in element.Attributes())
            {
                AddBinding(element, attribute);
            }

            foreach (var child in element.Elements())
            {
                Walk(child);
            }
        }

        void AddBinding(XElement element, XAttribute attribute)
        {
            if (TryParseBindingPath(attribute.Value, out var path) && path.Length > 0)
            {
                results.Add((Use(file, element, attribute), path));
            }
        }
    }

    /// <summary>
    /// Extrait le chemin d'une liaison <c>{Binding …}</c> évaluée dans le DataContext.
    /// Faux si ce n'est pas une liaison ou si elle utilise une autre source.
    /// </summary>
    public static bool TryParseBindingPath(string value, out string path)
    {
        path = string.Empty;
        var trimmed = value.Trim();
        if (!trimmed.StartsWith("{Binding", StringComparison.Ordinal) || !trimmed.EndsWith('}'))
        {
            return false;
        }

        var body = trimmed["{Binding".Length..^1];
        if (body.Length > 0 && !char.IsWhiteSpace(body[0]))
        {
            return false; // {BindingXyz} : autre extension.
        }

        var parts = SplitTopLevel(body.Trim());
        foreach (var part in parts)
        {
            var p = part.Trim();
            if (p.StartsWith("RelativeSource", StringComparison.Ordinal) || p.StartsWith("ElementName", StringComparison.Ordinal)
                || p.StartsWith("Source", StringComparison.Ordinal))
            {
                return false;
            }
        }

        foreach (var part in parts)
        {
            var p = part.Trim();
            if (p.Length == 0)
            {
                continue;
            }

            if (!p.Contains('='))
            {
                path = p;
                return true;
            }

            if (p.StartsWith("Path=", StringComparison.Ordinal))
            {
                path = p["Path=".Length..].Trim();
                return true;
            }
        }

        return true; // {Binding} ou {Binding Mode=OneWay} : le DataContext lui-même.
    }

    /// <summary>
    /// Vérifie un chemin de liaison sur un type. Retourne null si valide (ou invérifiable au-delà d'un point),
    /// sinon le segment introuvable.
    /// </summary>
    public static string? FindMissingSegment(Type type, string path)
    {
        var current = type;
        foreach (var rawSegment in path.Split('.'))
        {
            var segment = rawSegment.Trim();
            if (segment.Length == 0 || segment.StartsWith('(') || segment.StartsWith('['))
            {
                return null; // propriété jointe ou indexeur : non vérifié.
            }

            var bracket = segment.IndexOf('[');
            var name = bracket >= 0 ? segment[..bracket] : segment;
            var property = FindProperty(current, name);
            if (property is null)
            {
                return name;
            }

            if (bracket >= 0 || property.PropertyType == typeof(object))
            {
                return null;
            }

            current = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        }

        return null;
    }

    public static string CodeBehindPath(string xamlFile) => xamlFile + ".cs";

    private static PropertyInfo? FindProperty(Type type, string name)
    {
        var flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy;
        var property = type.GetProperties(flags).FirstOrDefault(p => p.Name == name && p.GetIndexParameters().Length == 0);
        if (property is not null || !type.IsInterface)
        {
            return property;
        }

        return type.GetInterfaces().Select(i => i.GetProperty(name, flags)).FirstOrDefault(p => p is not null);
    }

    /// <summary>Colonnes de DataGrid/GridView : leurs liaisons portent sur les lignes, pas sur la vue.</summary>
    private static bool IsGridColumn(string name) => name.EndsWith("Column", StringComparison.Ordinal);

    private static List<string> SplitTopLevel(string text)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '{':
                    depth++;
                    break;
                case '}':
                    depth--;
                    break;
                case ',' when depth == 0:
                    parts.Add(text[start..i]);
                    start = i + 1;
                    break;
            }
        }

        parts.Add(text[start..]);
        return parts;
    }

    private static XamlUse Use(string file, XElement element, XAttribute attribute)
    {
        var line = ((IXmlLineInfo)attribute).HasLineInfo() ? ((IXmlLineInfo)attribute).LineNumber : ((IXmlLineInfo)element).LineNumber;
        return new XamlUse(file, line, element.Name.LocalName, attribute.Name.LocalName, attribute.Value);
    }

    [GeneratedRegex(@"\{(?:StaticResource|DynamicResource)\s+(?:ResourceKey=)?(?<key>\{[^}]*\}|[^\s},]+)\s*\}")]
    private static partial Regex ResourceReferenceRegex();
}
