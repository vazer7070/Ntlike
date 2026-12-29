using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Import;

/// <summary>Composant d'une passe d'un fichier de réponses.</summary>
/// <param name="Architecture">Valeur de <c>processorArchitecture</c>, en minuscules ; vide si elle manque.</param>
internal sealed record AnswerFileComponent(string Pass, string Name, string Architecture, XElement Element);

/// <summary>
/// Fichier de réponses lu sans rien en perdre : composants par passe et par architecture, éléments placés directement sous
/// <c>unattend</c> et parties que Windows ne lit pas.
/// </summary>
internal sealed class AnswerFileModel
{
    private AnswerFileModel(XElement root) => Root = root;

    /// <summary>Copie du fichier, dans l'espace de noms des fichiers de réponses, sans commentaire.</summary>
    public XElement Root { get; }

    /// <summary>Architecture des réglages : <c>amd64</c> si le fichier en a, sinon <c>arm64</c> ou <c>x86</c>.</summary>
    public string Architecture { get; private set; } = "amd64";

    public List<AnswerFileComponent> Components { get; } = [];

    /// <summary><c>servicing</c> et blocs d'un autre espace de noms.</summary>
    public List<XElement> RootElements { get; } = [];

    /// <summary>Emplacement des parties que Windows ne lit pas (composant hors d'une passe, passe inconnue).</summary>
    public List<string> Unread { get; } = [];

    public bool HasComments { get; private set; }

    /// <summary>Lit le texte d'un fichier de réponses.</summary>
    /// <exception cref="XmlException">XML mal formé.</exception>
    /// <exception cref="ImportException">Le document n'est pas un fichier de réponses.</exception>
    public static AnswerFileModel Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        using var reader = XmlReader.Create(
            new StringReader(text.TrimStart('\uFEFF')),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreProcessingInstructions = true, IgnoreWhitespace = true });
        return Read(XDocument.Load(reader));
    }

    public static AnswerFileModel Read(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Root is not { } source || source.Name.LocalName != "unattend" || (source.Name.Namespace != UnattendXml.Ns && source.Name.Namespace != XNamespace.None))
        {
            throw new ImportException("Ce n'est pas un fichier de réponses : élément <unattend> attendu.");
        }

        var root = new XElement(source);
        var comments = document.DescendantNodes().OfType<XComment>().Any();
        root.DescendantNodes().OfType<XComment>().Remove();
        var model = new AnswerFileModel(root) { HasComments = comments };
        foreach (var element in root.DescendantsAndSelf().Where(e => e.Name.Namespace == XNamespace.None).ToList())
        {
            element.Name = UnattendXml.Ns + element.Name.LocalName;
        }

        foreach (var element in root.Elements().ToList())
        {
            if (element.Name == UnattendXml.Ns + "settings")
            {
                model.ReadPass(element);
            }
            else if (element.Name == UnattendXml.Ns + "servicing" || element.Name.Namespace != UnattendXml.Ns)
            {
                model.RootElements.Add(element);
            }
            else
            {
                model.Unread.Add(element.Name.LocalName == "component" ? (string?)element.Attribute("name") ?? "component" : element.Name.LocalName);
            }
        }

        var architectures = model.Components.Select(c => c.Architecture).Distinct().ToList();
        model.Architecture = new[] { "amd64", "arm64", "x86" }.FirstOrDefault(architectures.Contains) ?? architectures.FirstOrDefault(a => a.Length > 0) ?? "amd64";
        return model;
    }

    /// <summary>Composant de l'architecture du fichier, ou null.</summary>
    public XElement? Component(string pass, string name) => Find(pass, name, Architecture)?.Element;

    public AnswerFileComponent? Find(string pass, string name, string architecture) => Components.FirstOrDefault(c =>
        c.Pass == pass && c.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && (c.Architecture == architecture || c.Architecture.Length == 0 || architecture.Length == 0));

    /// <summary>Le fichier règle quelque chose dans cette passe.</summary>
    public bool HasPass(string pass) => Components.Any(c => c.Pass == pass && c.Element.HasElements);

    /// <summary>Copie indépendante.</summary>
    public AnswerFileModel Clone() => Read(new XDocument(Root));

    private void ReadPass(XElement settings)
    {
        var name = ((string?)settings.Attribute("pass"))?.Trim();
        if (UnattendXml.PassOrder.FirstOrDefault(p => p.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } pass)
        {
            Unread.Add($"settings pass=\"{name}\"");
            return;
        }

        foreach (var element in settings.Elements())
        {
            if (element.Name != UnattendXml.Ns + "component" || string.IsNullOrWhiteSpace((string?)element.Attribute("name")))
            {
                Unread.Add($"{pass}/{element.Name.LocalName}");
                continue;
            }

            var component = new AnswerFileComponent(pass, ((string)element.Attribute("name")!).Trim(), ((string?)element.Attribute("processorArchitecture"))?.Trim().ToLowerInvariant() ?? string.Empty, element);
            if (Components.FirstOrDefault(c => c.Pass == pass && c.Name.Equals(component.Name, StringComparison.OrdinalIgnoreCase) && c.Architecture == component.Architecture) is { } existing)
            {
                UnattendFragments.Merge(existing.Element, element);
            }
            else
            {
                Components.Add(component);
            }
        }
    }
}
