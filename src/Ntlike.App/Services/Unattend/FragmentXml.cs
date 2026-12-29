using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services.Unattend;

/// <summary>
/// Lecture d'un fragment XML pendant la saisie : des éléments <c>component</c>, avec ou sans espace de noms, éventuellement dans
/// un élément <c>settings</c> ou <c>unattend</c>.
/// </summary>
public static class FragmentXml
{
    public const string Namespace = "urn:schemas-microsoft-com:unattend";

    public const string WcmNamespace = "http://schemas.microsoft.com/WMIConfig/2002/State";

    /// <summary>Noms des passes dans un fichier de réponses, dans l'ordre de <see cref="UnattendPass"/>.</summary>
    private static readonly string[] PassNames = ["windowsPE", "offlineServicing", "generalize", "specialize", "auditSystem", "auditUser", "oobeSystem"];

    public static string PassName(UnattendPass pass) => (int)pass is >= 0 and var index && index < PassNames.Length ? PassNames[index] : pass.ToString();

    /// <summary>Contenu du fragment sous un élément qui déclare les espaces de noms.</summary>
    /// <exception cref="XmlException">XML mal formé ; les numéros de ligne sont ceux du fragment.</exception>
    /// <param name="keepFormatting">Garde les commentaires et les blancs, pour réécrire le fragment.</param>
    public static XElement Load(string xml, bool keepFormatting = false)
    {
        ArgumentNullException.ThrowIfNull(xml);
        var text = $"<fragment xmlns=\"{Namespace}\" xmlns:wcm=\"{WcmNamespace}\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">{WithoutDeclaration(xml)}</fragment>";
        using var reader = XmlReader.Create(
            new StringReader(text),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = !keepFormatting, IgnoreProcessingInstructions = true });
        return XElement.Load(reader, keepFormatting ? LoadOptions.PreserveWhitespace : LoadOptions.None);
    }

    /// <summary>Première erreur du fragment, en une phrase, ou null. Un fragment vide est une erreur.</summary>
    /// <param name="detail">Message de l'analyseur XML, en complément.</param>
    public static string? Check(string? xml, out string? detail)
    {
        detail = null;
        if (string.IsNullOrWhiteSpace(xml))
        {
            return "Aucun élément <component>.";
        }

        try
        {
            var count = 0;
            return Check(Load(xml), ref count) ?? (count == 0 ? "Aucun élément <component>." : null);
        }
        catch (XmlException ex)
        {
            detail = ex.Message;
            return $"XML invalide, ligne {ex.LineNumber.ToString(CultureInfo.InvariantCulture)}.";
        }
    }

    /// <summary>Noms des composants, sans doublon ; vide si le XML est invalide.</summary>
    public static IReadOnlyList<string> Components(string? xml)
    {
        try
        {
            return string.IsNullOrWhiteSpace(xml)
                ? []
                : Load(xml).Descendants().Where(e => e.Name.LocalName == "component").Select(e => (string?)e.Attribute("name")).OfType<string>().Distinct().ToList();
        }
        catch (XmlException)
        {
            return [];
        }
    }

    private static string? Check(XElement parent, ref int count)
    {
        if (parent.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
        {
            return "Texte hors d'un élément <component>.";
        }

        foreach (var element in parent.Elements())
        {
            // Bloc d'un autre outil ou « servicing », gardé tel quel.
            if (parent.Name.LocalName == "unattend" && (element.Name.LocalName == "servicing" || element.Name.NamespaceName is not (Namespace or "")))
            {
                count++;
                continue;
            }

            switch (element.Name.LocalName)
            {
                case "component" when string.IsNullOrWhiteSpace((string?)element.Attribute("name")):
                    return "Élément <component> sans attribut name.";

                case "component":
                    count++;
                    break;

                case "settings" when !PassNames.Contains((string?)element.Attribute("pass"), StringComparer.OrdinalIgnoreCase):
                    return "Élément <settings> : passe inconnue.";

                case "settings" or "unattend":
                    if (Check(element, ref count) is { } nested)
                    {
                        return nested;
                    }

                    break;

                default:
                    return $"Élément <{Shorten(element.Name.LocalName)}> inattendu, <component> attendu.";
            }
        }

        return null;
    }

    private static string Shorten(string name) => name.Length <= 30 ? name : name[..29] + "…";

    /// <summary>Retire la déclaration <c>&lt;?xml … ?&gt;</c>, interdite à l'intérieur d'un document.</summary>
    private static string WithoutDeclaration(string xml)
    {
        var start = 0;
        while (start < xml.Length && (char.IsWhiteSpace(xml[start]) || xml[start] == '\uFEFF'))
        {
            start++;
        }

        var end = xml.AsSpan(start).StartsWith("<?xml ", StringComparison.OrdinalIgnoreCase) ? xml.IndexOf("?>", start, StringComparison.Ordinal) : -1;
        return end < 0
            ? xml.TrimStart('\uFEFF')
            : new string('\n', xml.AsSpan(0, end).Count('\n')) + xml[(end + 2)..];
    }
}
